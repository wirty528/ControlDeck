using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;
using Microsoft.Win32;

namespace ControlDeck.Core.Services;

public sealed class NetworkRepairService : INetworkRepairService
{
    private const int InternetOptionSettingsChanged = 39;
    private const int InternetOptionRefresh = 37;

    private readonly AppLogger _logger;

    public NetworkRepairService(AppLogger logger)
    {
        _logger = logger;
    }

    public async Task<OperationResult> RepairNetworkAsync(CancellationToken cancellationToken = default)
    {
        var actionsDone = new List<string>();

        // 1. Check for stale local proxy (common after VPN/proxy apps close unexpectedly)
        bool proxyCleared = TryClearStaleLocalProxy();
        if (proxyCleared)
        {
            actionsDone.Add(Loc.Pick("сброшен зависший прокси", "stale proxy cleared"));
        }

        // 2. Flush Windows DNS cache
        bool dnsFlushed = await RunCommandAsync("ipconfig.exe", "/flushdns", 5000, cancellationToken).ConfigureAwait(false);
        if (dnsFlushed)
        {
            actionsDone.Add(Loc.Pick("очищен DNS-кэш", "DNS cache flushed"));
        }

        // 3. Quick connectivity check
        var (online, pingMs) = await CheckInternetConnectivityAsync(cancellationToken).ConfigureAwait(false);

        // 4. If still offline, try ipconfig /renew (non-destructive, works without admin on most setups)
        if (!online)
        {
            bool renewed = await RunCommandAsync("ipconfig.exe", "/renew", 8000, cancellationToken).ConfigureAwait(false);
            if (renewed)
            {
                actionsDone.Add(Loc.Pick("обновлён IP (DHCP)", "DHCP lease renewed"));
                (online, pingMs) = await CheckInternetConnectivityAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        string summary = actionsDone.Count > 0
            ? string.Join(", ", actionsDone)
            : Loc.Pick("диагностика выполнена", "diagnostics complete");

        if (online)
        {
            string pingPart = pingMs > 0 ? $" ({pingMs} {Loc.Pick("мс", "ms")})" : string.Empty;
            string msg = Loc.Pick(
                $"Интернет работает{pingPart} • {summary}.",
                $"You're online{pingPart} • {summary}.");
            _logger.Info(nameof(NetworkRepairService), msg);
            return OperationResult.Ok(msg);
        }

        string failMsg = Loc.Pick(
            $"Выполнено: {summary}, но доступа в интернет нет. Проверьте Wi-Fi или роутер.",
            $"Done: {summary}, but there's no internet access. Check your Wi-Fi or router.");
        _logger.Warning(nameof(NetworkRepairService), failMsg);
        return OperationResult.Fail(failMsg);
    }

    public static bool TryParseLocalProxyEndpoint(string? proxyServer, out string host, out int port)
    {
        host = string.Empty;
        port = 0;

        if (string.IsNullOrWhiteSpace(proxyServer))
            return false;

        // Handle formats like "127.0.0.1:10809" or "http=127.0.0.1:10809;https=127.0.0.1:10809"
        string candidate = proxyServer.Split(';', StringSplitOptions.RemoveEmptyEntries)[0].Trim();
        int eqIdx = candidate.IndexOf('=');
        if (eqIdx >= 0)
            candidate = candidate[(eqIdx + 1)..].Trim();

        int colonIdx = candidate.LastIndexOf(':');
        if (colonIdx <= 0)
            return false;

        string h = candidate[..colonIdx].Trim();
        if (!int.TryParse(candidate[(colonIdx + 1)..].Trim(), out int p) || p is < 1 or > 65535)
            return false;

        if (!string.Equals(h, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(h, "localhost", StringComparison.OrdinalIgnoreCase))
            return false;

        host = h;
        port = p;
        return true;
    }

    private bool TryClearStaleLocalProxy()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings",
                writable: true);
            if (key is null)
                return false;

            int enabled = Convert.ToInt32(key.GetValue("ProxyEnable", 0));
            if (enabled == 0)
                return false;

            string? proxyServer = key.GetValue("ProxyServer") as string;
            if (!TryParseLocalProxyEndpoint(proxyServer, out string host, out int port))
                return false;

            // Only clear if the local proxy port is actually DEAD (refused/timeout) so we never break an active VPN!
            if (IsLocalTcpPortListening(host, port))
                return false;

            key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
            InternetSetOption(nint.Zero, InternetOptionSettingsChanged, nint.Zero, 0);
            InternetSetOption(nint.Zero, InternetOptionRefresh, nint.Zero, 0);
            _logger.Info(nameof(NetworkRepairService), $"Сброшен зависший локальный прокси {host}:{port}.");
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(NetworkRepairService), "Не удалось проверить/сбросить системный прокси.", ex);
            return false;
        }
    }

    private static bool IsLocalTcpPortListening(string host, int port)
    {
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync(host, port);
            return task.Wait(350) && client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(bool Online, long PingMs)> CheckInternetConnectivityAsync(CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync("1.1.1.1", 2000).ConfigureAwait(false);
            if (reply.Status == IPStatus.Success)
                return (true, Math.Max(1, reply.RoundtripTime));
        }
        catch
        {
            // Fall through to TCP check in case ICMP is blocked.
        }

        try
        {
            var sw = Stopwatch.StartNew();
            using var tcp = new TcpClient();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(2500);
            await tcp.ConnectAsync("1.1.1.1", 443, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            return (true, Math.Max(1, sw.ElapsedMilliseconds));
        }
        catch
        {
            return (false, 0);
        }
    }

    private static async Task<bool> RunCommandAsync(string fileName, string args, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            if (!proc.Start())
                return false;

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeoutMs);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("wininet.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InternetSetOption(nint hInternet, int dwOption, nint lpBuffer, int dwBufferLength);
}
