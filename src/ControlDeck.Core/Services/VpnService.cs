using System.Diagnostics;
using System.Net.NetworkInformation;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;
using Microsoft.Win32;

namespace ControlDeck.Core.Services;

public sealed class VpnService : IVpnService
{
    private readonly AppLogger _logger;

    private sealed record KnownVpnDef(
        string Id,
        string Name,
        VpnProviderKind Kind,
        string[] ProcessNames,
        string[] CliCandidates,
        string[] AppCandidates,
        string[] AdapterKeywords,
        bool SupportsDirectToggle);

    private static readonly KnownVpnDef[] KnownProviders =
    [
        new("warp", "Cloudflare WARP", VpnProviderKind.CloudflareWarp,
            ["Cloudflare WARP"],
            [@"%ProgramFiles%\Cloudflare\Cloudflare WARP\warp-cli.exe"],
            [@"%ProgramFiles%\Cloudflare\Cloudflare WARP\Cloudflare WARP.exe"],
            ["cloudflare", "warp"], true),

        new("tailscale", "Tailscale", VpnProviderKind.Tailscale,
            ["tailscale-ipn"],
            [@"%ProgramFiles%\Tailscale\tailscale.exe", @"%ProgramFiles(x86)%\Tailscale\tailscale.exe"],
            [@"%ProgramFiles%\Tailscale\tailscale-ipn.exe", @"%ProgramFiles(x86)%\Tailscale\tailscale-ipn.exe"],
            ["tailscale"], true),

        new("mullvad", "Mullvad VPN", VpnProviderKind.Mullvad,
            ["Mullvad VPN"],
            [@"%ProgramFiles%\Mullvad VPN\resources\mullvad.exe", @"%ProgramFiles%\Mullvad VPN\mullvad.exe"],
            [@"%ProgramFiles%\Mullvad VPN\Mullvad VPN.exe"],
            ["mullvad"], true),

        new("nordvpn", "NordVPN", VpnProviderKind.NordVpn,
            ["NordVPN"],
            [@"%ProgramFiles%\NordVPN\nordvpn.exe"],
            [@"%ProgramFiles%\NordVPN\NordVPN.exe"],
            ["nordlynx", "nordvpn"], true),

        new("windscribe", "Windscribe", VpnProviderKind.Windscribe,
            ["Windscribe"],
            [@"%ProgramFiles%\Windscribe\windscribe-cli.exe", @"%ProgramFiles(x86)%\Windscribe\windscribe-cli.exe"],
            [@"%ProgramFiles%\Windscribe\Windscribe.exe", @"%ProgramFiles(x86)%\Windscribe\Windscribe.exe"],
            ["windscribe"], true),

        new("expressvpn", "ExpressVPN", VpnProviderKind.ExpressVpn,
            ["ExpressVPN"],
            [@"%ProgramFiles(x86)%\ExpressVPN\services\ExpressVPN.CLI.exe", @"%ProgramFiles%\ExpressVPN\expressvpn.exe"],
            [@"%ProgramFiles(x86)%\ExpressVPN\expressvpn-ui\ExpressVPN.exe", @"%ProgramFiles%\ExpressVPN\ExpressVPN.exe"],
            ["expressvpn", "lightway"], true),

        new("happ", "Happ", VpnProviderKind.Happ,
            ["Happ"],
            [],
            [
                @"%ProgramFiles%\FlyFrogLLC\Happ\Happ.exe",
                @"%LocalAppData%\Programs\FlyFrogLLC\Happ\Happ.exe",
                @"%LocalAppData%\Programs\Happ\Happ.exe",
                @"%ProgramFiles%\Happ\Happ.exe"
            ],
            ["happ-xray", "happ"], false),

        new("amnezia", "AmneziaVPN", VpnProviderKind.AmneziaVpn,
            ["AmneziaVPN"],
            [],
            [@"%ProgramFiles%\AmneziaVPN\AmneziaVPN.exe", @"%LocalAppData%\Programs\AmneziaVPN\AmneziaVPN.exe"],
            ["amnezia", "amneziawg"], false),

        new("proton", "Proton VPN", VpnProviderKind.ProtonVpn,
            ["ProtonVPN", "Proton.VPN.Client"],
            [],
            [
                @"%ProgramFiles%\Proton\VPN\ProtonVPN.Launcher.exe",
                @"%ProgramFiles(x86)%\Proton Technologies\ProtonVPN\ProtonVPN.exe",
                @"%ProgramFiles%\Proton Technologies\ProtonVPN\ProtonVPN.exe"
            ],
            ["proton"], false),

        new("surfshark", "Surfshark", VpnProviderKind.Surfshark,
            ["Surfshark"],
            [],
            [@"%ProgramFiles%\Surfshark\Surfshark.exe", @"%ProgramFiles(x86)%\Surfshark\Surfshark.exe"],
            ["surfshark"], false),

        new("wireguard", "WireGuard", VpnProviderKind.WireGuard,
            ["wireguard"],
            [],
            [@"%ProgramFiles%\WireGuard\wireguard.exe"],
            ["wireguard"], false),

        new("openvpn", "OpenVPN", VpnProviderKind.OpenVpn,
            ["OpenVPNConnect", "openvpn-gui"],
            [],
            [
                @"%ProgramFiles%\OpenVPN Connect\OpenVPNConnect.exe",
                @"%ProgramFiles%\OpenVPN\bin\openvpn-gui.exe",
                @"%ProgramFiles(x86)%\OpenVPN\bin\openvpn-gui.exe"
            ],
            ["openvpn", "tap-windows"], false),

        new("adguard", "AdGuard VPN", VpnProviderKind.AdGuardVpn,
            ["AdGuardVpn"],
            [],
            [@"%ProgramFiles%\AdGuardVpn\AdGuardVpn.exe", @"%ProgramFiles(x86)%\AdGuardVpn\AdGuardVpn.exe"],
            ["adguard"], false),

        new("hiddify", "Hiddify", VpnProviderKind.Hiddify,
            ["Hiddify"],
            [],
            [@"%ProgramFiles%\Hiddify\Hiddify.exe", @"%LocalAppData%\Programs\Hiddify\Hiddify.exe"],
            ["hiddify"], false),

        new("v2rayn", "v2rayN", VpnProviderKind.V2RayN,
            ["v2rayN"],
            [],
            [@"%LocalAppData%\Programs\v2rayN\v2rayN.exe", @"%ProgramFiles%\v2rayN\v2rayN.exe"],
            ["v2ray", "sing-box"], false),

        new("nekoray", "Nekoray / NekoBox", VpnProviderKind.Nekoray,
            ["nekoray", "nekobox"],
            [],
            [@"%LocalAppData%\Programs\nekoray\nekoray.exe", @"%ProgramFiles%\nekoray\nekoray.exe", @"%LocalAppData%\Programs\nekobox\nekobox.exe"],
            ["nekoray", "nekobox"], false),

        new("clash", "Clash Verge", VpnProviderKind.Clash,
            ["clash-verge"],
            [],
            [@"%ProgramFiles%\Clash Verge\clash-verge.exe", @"%LocalAppData%\Programs\Clash Verge\clash-verge.exe"],
            ["clash", "mihomo"], false),

        new("outline", "Outline", VpnProviderKind.Outline,
            ["Outline"],
            [],
            [@"%LocalAppData%\Programs\Outline\Outline.exe", @"%ProgramFiles(x86)%\Outline\Outline.exe"],
            ["outline"], false),

        new("radmin", "Radmin VPN", VpnProviderKind.RadminVpn,
            ["RvRvpnGui"],
            [],
            [@"%ProgramFiles(x86)%\Radmin VPN\RvRvpnGui.exe", @"%ProgramFiles%\Radmin VPN\RvRvpnGui.exe"],
            ["radmin"], false)
    ];

    private static readonly string[] GenericVpnAdapterTokens =
    [
        "vpn", "wireguard", "wintun", "tap-windows", "openvpn", "cloudflare", "warp",
        "tailscale", "mullvad", "nordlynx", "proton", "amnezia", "surfshark",
        "windscribe", "adguard", "hiddify", "sing-box", "clash", "mihomo",
        "outline", "radmin", "zerotier", "expressvpn", "lightway", "happ"
    ];

    public VpnService(AppLogger logger)
    {
        _logger = logger;
    }

    public VpnStateSnapshot GetSnapshot()
    {
        var activeAdapters = GetActiveVpnAdapters();
        var runningProcesses = GetRunningProcessPaths();
        var list = new List<VpnEntry>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Built-in Windows VPN connections from rasphone.pbk
        foreach (string connName in GetWindowsVpnConnectionNames())
        {
            bool connected = activeAdapters.Any(a =>
                a.Name.Contains(connName, StringComparison.OrdinalIgnoreCase) ||
                a.Description.Contains(connName, StringComparison.OrdinalIgnoreCase));

            list.Add(new VpnEntry(
                Id: $"win:{connName}",
                Name: $"{connName} (Windows)",
                Kind: VpnProviderKind.WindowsBuiltIn,
                CliPath: "rasdial.exe",
                AppPath: "ms-settings:network-vpn",
                SupportsDirectToggle: true,
                IsConnected: connected));
            seenNames.Add(connName);
        }

        // 2. Known popular VPN apps (disk paths OR currently running process)
        foreach (var def in KnownProviders)
        {
            string? cli = FindFirstExisting(def.CliCandidates);
            string? app = FindFirstExisting(def.AppCandidates)
                          ?? FindRunningProcessPath(runningProcesses, def.ProcessNames);

            if (cli is null && app is null)
                continue;

            bool connected = activeAdapters.Any(a =>
                def.AdapterKeywords.Any(k =>
                    a.Name.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                    a.Description.Contains(k, StringComparison.OrdinalIgnoreCase)));

            list.Add(new VpnEntry(
                Id: def.Id,
                Name: def.Name,
                Kind: def.Kind,
                CliPath: cli,
                AppPath: app ?? cli,
                SupportsDirectToggle: def.SupportsDirectToggle && cli is not null,
                IsConnected: connected));
            seenNames.Add(def.Name);
        }

        // 3. Auto-discover any other installed VPN applications from Windows Uninstall registry
        foreach (var (name, exePath) in DiscoverInstalledVpnAppsFromRegistry())
        {
            if (IsAlreadySeen(seenNames, name))
                continue;

            bool connected = activeAdapters.Any(a =>
                a.Name.Contains(name, StringComparison.OrdinalIgnoreCase) ||
                a.Description.Contains(name, StringComparison.OrdinalIgnoreCase));

            list.Add(new VpnEntry(
                Id: $"reg:{name.ToLowerInvariant()}",
                Name: name,
                Kind: name.Contains("Radmin", StringComparison.OrdinalIgnoreCase)
                    ? VpnProviderKind.RadminVpn
                    : VpnProviderKind.GenericInstalled,
                CliPath: null,
                AppPath: exePath,
                SupportsDirectToggle: false,
                IsConnected: connected));
            seenNames.Add(name);
        }

        // 4. Start Menu shortcuts for VPN/proxy apps (catches non-standard install locations)
        foreach (var (name, shortcutPath) in DiscoverVpnStartMenuShortcuts())
        {
            if (IsAlreadySeen(seenNames, name))
                continue;

            bool connected = activeAdapters.Any(a =>
                a.Name.Contains(name, StringComparison.OrdinalIgnoreCase) ||
                a.Description.Contains(name, StringComparison.OrdinalIgnoreCase));

            list.Add(new VpnEntry(
                Id: $"lnk:{name.ToLowerInvariant()}",
                Name: name,
                Kind: name.Contains("Radmin", StringComparison.OrdinalIgnoreCase)
                    ? VpnProviderKind.RadminVpn
                    : VpnProviderKind.GenericInstalled,
                CliPath: null,
                AppPath: shortcutPath,
                SupportsDirectToggle: false,
                IsConnected: connected));
            seenNames.Add(name);
        }

        var sorted = SortProviders(list);
        string? primaryAdapter = activeAdapters.FirstOrDefault().Name;
        return new VpnStateSnapshot(sorted, activeAdapters.Count > 0, primaryAdapter);
    }

    public static IReadOnlyList<VpnEntry> SortProviders(IEnumerable<VpnEntry> entries)
    {
        return entries
            .OrderBy(static e => IsRadmin(e) ? 1 : 0) // Radmin VPN is ALWAYS last
            .ThenByDescending(static e => e.IsConnected)
            .ThenByDescending(static e => e.SupportsDirectToggle)
            .ThenBy(static e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsRadmin(VpnEntry entry)
        => entry.Kind == VpnProviderKind.RadminVpn ||
           entry.Name.Contains("Radmin", StringComparison.OrdinalIgnoreCase);

    public async Task<OperationResult> SetVpnEnabledAsync(
        VpnEntry entry,
        bool enable,
        CancellationToken cancellationToken = default)
    {
        if (entry.SupportsDirectToggle && !string.IsNullOrWhiteSpace(entry.CliPath))
        {
            try
            {
                bool ok = await TryRunDirectToggleAsync(entry, enable, cancellationToken).ConfigureAwait(false);
                if (ok)
                {
                    _logger.Info(nameof(VpnService), $"VPN {entry.Name}: {(enable ? "подключён" : "отключён")}.");
                    return OperationResult.Ok(enable
                        ? Loc.Pick($"{entry.Name}: подключено.", $"{entry.Name}: connected.")
                        : Loc.Pick($"{entry.Name}: отключено.", $"{entry.Name}: disconnected."));
                }
            }
            catch (Exception ex)
            {
                _logger.Warning(nameof(VpnService), $"Сбой прямого переключения VPN {entry.Name}.", ex);
            }
        }

        // Level 2: Open/restore the VPN client and try to trigger its Connect/Disconnect button automatically.
        var launchResult = OpenVpnApp(entry);
        if (launchResult.Success && !string.IsNullOrWhiteSpace(entry.AppPath))
        {
            bool toggled = await TryToggleViaGuiAutomationAsync(entry, enable, cancellationToken).ConfigureAwait(false);
            if (toggled)
            {
                _logger.Info(nameof(VpnService), $"VPN {entry.Name}: переключён через GUI ({(enable ? "вкл" : "выкл")}).");
                return OperationResult.Ok(enable
                    ? Loc.Pick($"{entry.Name}: подключено.", $"{entry.Name}: connected.")
                    : Loc.Pick($"{entry.Name}: отключено.", $"{entry.Name}: disconnected."));
            }

            return OperationResult.Fail(Loc.Pick(
                $"Произошла неизвестная ошибка — открыто приложение {entry.Name}.",
                $"Something went wrong — opened {entry.Name}."));
        }

        return OperationResult.Fail(Loc.Pick(
            $"Произошла неизвестная ошибка — не удалось открыть {entry.Name}.",
            $"Something went wrong — couldn't open {entry.Name}."));
    }

    public OperationResult OpenVpnApp(VpnEntry? entry)
    {
        try
        {
            string target = entry?.AppPath ?? "ms-settings:network-vpn";

            // If target is an .exe and already has a visible window, bring it to front first.
            if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                string procName = Path.GetFileNameWithoutExtension(target);
                if (TryBringProcessWindowToFront(procName))
                    return OperationResult.Ok();
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = target,
                UseShellExecute = true
            });
            return OperationResult.Ok();
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(VpnService), $"Не удалось открыть приложение VPN ({entry?.Name ?? "Windows VPN"}).", ex);
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:network-vpn") { UseShellExecute = true });
                return OperationResult.Ok();
            }
            catch
            {
                return OperationResult.Fail(ex.Message, ex);
            }
        }
    }

    private static bool TryBringProcessWindowToFront(string processName)
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (p.MainWindowHandle != nint.Zero)
                    {
                        NativeWindowMethods.ShowWindowAsync(p.MainWindowHandle, 9); // SW_RESTORE
                        NativeWindowMethods.SetForegroundWindow(p.MainWindowHandle);
                        return true;
                    }
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Fall through to launching executable.
        }
        return false;
    }

    private async Task<bool> TryToggleViaGuiAutomationAsync(VpnEntry entry, bool enable, CancellationToken ct)
    {
        try
        {
            string? procName = ResolveTargetProcessName(entry);
            if (string.IsNullOrWhiteSpace(procName))
                return false;

            // Wait up to 3s for the VPN window to appear after launch/restore.
            nint hwnd = nint.Zero;
            int pid = 0;
            for (int i = 0; i < 12; i++)
            {
                ct.ThrowIfCancellationRequested();
                (pid, hwnd) = FindVisibleWindowForProcess(procName);
                if (hwnd != nint.Zero)
                    break;
                await Task.Delay(250, ct).ConfigureAwait(false);
            }

            if (hwnd == nint.Zero || pid == 0)
                return false;

            NativeWindowMethods.ShowWindowAsync(hwnd, 9); // SW_RESTORE
            NativeWindowMethods.SetForegroundWindow(hwnd);
            await Task.Delay(350, ct).ConfigureAwait(false);

            bool clicked = await RunUiAutomationClickScriptAsync(
                hwnd,
                enable,
                isHapp: entry.Kind == VpnProviderKind.Happ,
                ct).ConfigureAwait(false);

            if (!clicked)
                return false;

            // Verify up to 4.5s whether the VPN adapter actually changed to the requested state.
            for (int i = 0; i < 11; i++)
            {
                await Task.Delay(400, ct).ConfigureAwait(false);
                var fresh = GetSnapshot().Providers.FirstOrDefault(p =>
                    string.Equals(p.Id, entry.Id, StringComparison.OrdinalIgnoreCase));

                if (fresh is not null && fresh.IsConnected == enable)
                {
                    // Success! Minimize the VPN window back so it stays out of the user's way.
                    NativeWindowMethods.ShowWindowAsync(hwnd, NativeWindowMethods.SW_MINIMIZE);
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(VpnService), $"GUI-автоматизация для {entry.Name} не сработала.", ex);
        }

        return false;
    }

    private static string? ResolveTargetProcessName(VpnEntry entry)
    {
        if (entry.AppPath is not null && entry.AppPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Path.GetFileNameWithoutExtension(entry.AppPath);

        var known = KnownProviders.FirstOrDefault(k => k.Kind == entry.Kind);
        return known?.ProcessNames.FirstOrDefault();
    }

    private static (int Pid, nint Hwnd) FindVisibleWindowForProcess(string processName)
    {
        try
        {
            foreach (var p in Process.GetProcessesByName(processName))
            {
                try
                {
                    if (p.MainWindowHandle != nint.Zero)
                        return (p.Id, p.MainWindowHandle);
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore.
        }
        return (0, nint.Zero);
    }

    private static async Task<bool> RunUiAutomationClickScriptAsync(
        nint hwnd,
        bool enable,
        bool isHapp,
        CancellationToken ct)
    {
        string mode = enable ? "connect" : "disconnect";
        string happFlag = isHapp ? "$true" : "$false";

        string script = $$"""
            $ErrorActionPreference = 'SilentlyContinue'
            Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
            Add-Type -TypeDefinition @"
            using System;
            using System.Runtime.InteropServices;
            public static class WinClick {
                [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
                [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);
                [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }
                public static void ClickClient(IntPtr hWnd, int screenX, int screenY) {
                    POINT pt = new POINT { X = screenX, Y = screenY };
                    if (ScreenToClient(hWnd, ref pt)) {
                        IntPtr lp = (IntPtr)((pt.Y << 16) | (pt.X & 0xFFFF));
                        PostMessage(hWnd, 0x0201, (IntPtr)1, lp);
                        System.Threading.Thread.Sleep(45);
                        PostMessage(hWnd, 0x0202, IntPtr.Zero, lp);
                    }
                }
            }
            "@
            $hwnd = [IntPtr]{{hwnd.ToInt64()}}
            $mode = '{{mode}}'
            $isHapp = {{happFlag}}
            $root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
            if (-not $root) { exit 2 }
            $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)

            $wantConnect = ($mode -eq 'connect')
            $target = $null
            foreach ($el in $all) {
                $ct = $el.Current.ControlType
                if ($ct -ne [System.Windows.Automation.ControlType]::Button -and $ct -ne [System.Windows.Automation.ControlType]::CheckBox) { continue }
                $name = ($el.Current.Name + ' ' + $el.Current.AutomationId)
                if ($wantConnect) {
                    if ($name -match '(?i)(подключ|включ|connect|quick\s*connect|start\s*vpn|enable|power|toggle)' -and $name -notmatch '(?i)(отключ|выключ|disconnect|stop|disable)') {
                        $target = $el; break
                    }
                } else {
                    if ($name -match '(?i)(отключ|выключ|disconnect|stop|disable|power|toggle)') {
                        $target = $el; break
                    }
                }
            }

            if ($target) {
                $p = $null
                if ($target.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$p)) {
                    $p.Invoke(); Write-Output 'CLICKED'; exit 0
                }
                if ($target.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$p)) {
                    $p.Toggle(); Write-Output 'CLICKED'; exit 0
                }
                $r = $target.Current.BoundingRectangle
                if ($r.Width -gt 0 -and $r.Height -gt 0) {
                    [WinClick]::ClickClient($hwnd, [int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
                    Write-Output 'CLICKED'; exit 0
                }
            }

            if ($isHapp) {
                $winRect = $root.Current.BoundingRectangle
                $pingBtn = $all | Where-Object { $_.Current.Name -match '(?i)(тест\s*пинга|ping\s*test)' } | Select-Object -First 1
                if ($pingBtn -and $winRect.Width -ge 500 -and $winRect.Height -ge 350) {
                    $pr = $pingBtn.Current.BoundingRectangle
                    $cx = [int]($pr.X + $pr.Width / 2)
                    $cy = [int]($winRect.Y + $winRect.Height * 0.42)
                    [WinClick]::ClickClient($hwnd, $cx, $cy)
                    Write-Output 'CLICKED'; exit 0
                }
            }

            exit 1
            """;

        string encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };

        if (!proc.Start())
            return false;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));

        try
        {
            string stdout = await proc.StandardOutput.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false);
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0 && stdout.Contains("CLICKED", StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return false;
        }
    }

    private async Task<bool> TryRunDirectToggleAsync(VpnEntry entry, bool enable, CancellationToken ct)
    {
        string fileName = entry.CliPath!;
        string args = entry.Kind switch
        {
            VpnProviderKind.WindowsBuiltIn => enable
                ? $"\"{StripWindowsSuffix(entry.Name)}\""
                : $"\"{StripWindowsSuffix(entry.Name)}\" /DISCONNECT",
            VpnProviderKind.CloudflareWarp => enable ? "connect" : "disconnect",
            VpnProviderKind.Tailscale => enable ? "up" : "down",
            VpnProviderKind.Mullvad => enable ? "connect" : "disconnect",
            VpnProviderKind.NordVpn => enable ? "-c" : "-d",
            VpnProviderKind.Windscribe => enable ? "connect" : "disconnect",
            VpnProviderKind.ExpressVpn => enable ? "connect" : "disconnect",
            _ => string.Empty
        };

        if (string.IsNullOrWhiteSpace(args))
            return false;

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
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(10));

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return false;
        }
    }

    public static IReadOnlyList<string> ParseRasphonePbkNames(string content)
    {
        var names = new List<string>();
        foreach (string rawLine in content.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length > 2 && line[0] == '[' && line[^1] == ']')
            {
                string section = line[1..^1].Trim();
                if (!string.IsNullOrWhiteSpace(section) &&
                    !names.Contains(section, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(section);
                }
            }
        }
        return names;
    }

    public static bool IsVpnNetworkInterface(NetworkInterfaceType type, string name, string description)
    {
        if (type is NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel)
        {
            if (description.Contains("Teredo", StringComparison.OrdinalIgnoreCase) ||
                description.Contains("ISATAP", StringComparison.OrdinalIgnoreCase) ||
                description.Contains("6to4", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return true;
        }

        foreach (string token in GenericVpnAdapterTokens)
        {
            if (name.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                description.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, string> GetRunningProcessPaths()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    if (!map.ContainsKey(p.ProcessName))
                    {
                        string? path = p.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                            map[p.ProcessName] = path;
                    }
                }
                catch
                {
                    // System/elevated processes throw AccessDenied — ignore.
                }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            // Ignore enumeration failure.
        }
        return map;
    }

    private static string? FindRunningProcessPath(Dictionary<string, string> running, string[] names)
    {
        foreach (string n in names)
        {
            if (running.TryGetValue(n, out string? path))
                return path;
        }
        return null;
    }

    private static List<(string Name, string Description)> GetActiveVpnAdapters()
    {
        var active = new List<(string, string)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (IsVpnNetworkInterface(nic.NetworkInterfaceType, nic.Name, nic.Description))
                {
                    active.Add((nic.Name, nic.Description));
                }
            }
        }
        catch
        {
            // Ignore network enumeration errors.
        }
        return active;
    }

    private static IReadOnlyList<string> GetWindowsVpnConnectionNames()
    {
        var results = new List<string>();
        string[] pbkPaths =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Network\Connections\Pbk\rasphone.pbk"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Microsoft\Network\Connections\Pbk\rasphone.pbk")
        ];

        foreach (string path in pbkPaths)
        {
            try
            {
                if (!File.Exists(path)) continue;
                foreach (string name in ParseRasphonePbkNames(File.ReadAllText(path)))
                {
                    if (!results.Contains(name, StringComparer.OrdinalIgnoreCase))
                        results.Add(name);
                }
            }
            catch
            {
                // Ignore inaccessible pbk files.
            }
        }

        return results;
    }

    private static List<(string Name, string ExePath)> DiscoverInstalledVpnAppsFromRegistry()
    {
        var found = new List<(string, string)>();
        (RegistryKey Root, string SubKey)[] roots =
        [
            (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")
        ];

        foreach (var (root, subKeyPath) in roots)
        {
            try
            {
                using var baseKey = root.OpenSubKey(subKeyPath);
                if (baseKey is null) continue;

                foreach (string childName in baseKey.GetSubKeyNames())
                {
                    try
                    {
                        using var appKey = baseKey.OpenSubKey(childName);
                        if (appKey is null) continue;

                        string? displayName = appKey.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(displayName)) continue;

                        if (!displayName.Contains("VPN", StringComparison.OrdinalIgnoreCase) &&
                            !displayName.Contains("Happ", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (displayName.Contains("Driver", StringComparison.OrdinalIgnoreCase) ||
                            displayName.Contains("TAP-", StringComparison.OrdinalIgnoreCase) ||
                            displayName.Contains("Wintun", StringComparison.OrdinalIgnoreCase) ||
                            displayName.Contains("Viewer", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string? exe = ResolveExecutableFromUninstallKey(appKey);
                        if (exe is not null)
                        {
                            found.Add((displayName.Trim(), exe));
                        }
                    }
                    catch
                    {
                        // Ignore individual key read failures.
                    }
                }
            }
            catch
            {
                // Ignore inaccessible registry hives.
            }
        }

        return found;
    }

    private static List<(string Name, string ShortcutPath)> DiscoverVpnStartMenuShortcuts()
    {
        var found = new List<(string, string)>();
        string[] dirs =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Start Menu\Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\Start Menu\Programs")
        ];

        foreach (string dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (string lnk in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                {
                    string name = Path.GetFileNameWithoutExtension(lnk);
                    if (name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Viewer", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (name.Contains("VPN", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("Happ", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Amnezia", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Hiddify", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Outline", StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add((name.Trim(), lnk));
                    }
                }
            }
            catch
            {
                // Ignore folder access errors.
            }
        }

        return found;
    }

    private static bool IsAlreadySeen(HashSet<string> seenNames, string candidate)
        => seenNames.Any(s =>
            candidate.Contains(s, StringComparison.OrdinalIgnoreCase) ||
            s.Contains(candidate, StringComparison.OrdinalIgnoreCase));

    private static string? ResolveExecutableFromUninstallKey(RegistryKey appKey)
    {
        string? displayIcon = appKey.GetValue("DisplayIcon") as string;
        if (!string.IsNullOrWhiteSpace(displayIcon))
        {
            string cleaned = displayIcon.Trim().Trim('"');
            int commaIdx = cleaned.IndexOf(',');
            if (commaIdx > 0) cleaned = cleaned[..commaIdx].Trim().Trim('"');

            if (cleaned.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                !cleaned.Contains("unins", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(cleaned))
            {
                return cleaned;
            }
        }

        string? installLoc = appKey.GetValue("InstallLocation") as string;
        if (!string.IsNullOrWhiteSpace(installLoc))
        {
            string dir = installLoc.Trim().Trim('"');
            if (Directory.Exists(dir))
            {
                try
                {
                    var exe = Directory.EnumerateFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)
                        .FirstOrDefault(static f =>
                            !Path.GetFileName(f).Contains("unins", StringComparison.OrdinalIgnoreCase) &&
                            !Path.GetFileName(f).Contains("update", StringComparison.OrdinalIgnoreCase));
                    if (exe is not null)
                        return exe;
                }
                catch
                {
                    // Ignore directory access errors.
                }
            }
        }

        return null;
    }

    private static string? FindFirstExisting(string[] candidates)
    {
        foreach (string raw in candidates)
        {
            string expanded = Environment.ExpandEnvironmentVariables(raw);
            if (File.Exists(expanded))
                return expanded;
        }
        return null;
    }

    private static string StripWindowsSuffix(string displayName)
        => displayName.EndsWith(" (Windows)", StringComparison.Ordinal)
            ? displayName[..^" (Windows)".Length]
            : displayName;
}
