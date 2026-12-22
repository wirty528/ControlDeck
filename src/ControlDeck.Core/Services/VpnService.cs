using System.Diagnostics;
using System.Net.NetworkInformation;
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
        string[] CliCandidates,
        string[] AppCandidates,
        string[] AdapterKeywords,
        bool SupportsDirectToggle);

    private static readonly KnownVpnDef[] KnownProviders =
    [
        new("warp", "Cloudflare WARP", VpnProviderKind.CloudflareWarp,
            [@"%ProgramFiles%\Cloudflare\Cloudflare WARP\warp-cli.exe"],
            [@"%ProgramFiles%\Cloudflare\Cloudflare WARP\Cloudflare WARP.exe"],
            ["cloudflare", "warp"], true),

        new("tailscale", "Tailscale", VpnProviderKind.Tailscale,
            [@"%ProgramFiles%\Tailscale\tailscale.exe", @"%ProgramFiles(x86)%\Tailscale\tailscale.exe"],
            [@"%ProgramFiles%\Tailscale\tailscale-ipn.exe", @"%ProgramFiles(x86)%\Tailscale\tailscale-ipn.exe"],
            ["tailscale"], true),

        new("mullvad", "Mullvad VPN", VpnProviderKind.Mullvad,
            [@"%ProgramFiles%\Mullvad VPN\resources\mullvad.exe", @"%ProgramFiles%\Mullvad VPN\mullvad.exe"],
            [@"%ProgramFiles%\Mullvad VPN\Mullvad VPN.exe"],
            ["mullvad"], true),

        new("nordvpn", "NordVPN", VpnProviderKind.NordVpn,
            [@"%ProgramFiles%\NordVPN\nordvpn.exe"],
            [@"%ProgramFiles%\NordVPN\NordVPN.exe"],
            ["nordlynx", "nordvpn"], true),

        new("windscribe", "Windscribe", VpnProviderKind.Windscribe,
            [@"%ProgramFiles%\Windscribe\windscribe-cli.exe", @"%ProgramFiles(x86)%\Windscribe\windscribe-cli.exe"],
            [@"%ProgramFiles%\Windscribe\Windscribe.exe", @"%ProgramFiles(x86)%\Windscribe\Windscribe.exe"],
            ["windscribe"], true),

        new("expressvpn", "ExpressVPN", VpnProviderKind.ExpressVpn,
            [@"%ProgramFiles(x86)%\ExpressVPN\services\ExpressVPN.CLI.exe", @"%ProgramFiles%\ExpressVPN\expressvpn.exe"],
            [@"%ProgramFiles(x86)%\ExpressVPN\expressvpn-ui\ExpressVPN.exe", @"%ProgramFiles%\ExpressVPN\ExpressVPN.exe"],
            ["expressvpn", "lightway"], true),

        new("amnezia", "AmneziaVPN", VpnProviderKind.AmneziaVpn,
            [],
            [@"%ProgramFiles%\AmneziaVPN\AmneziaVPN.exe", @"%LocalAppData%\Programs\AmneziaVPN\AmneziaVPN.exe"],
            ["amnezia", "amneziawg"], false),

        new("proton", "Proton VPN", VpnProviderKind.ProtonVpn,
            [],
            [
                @"%ProgramFiles%\Proton\VPN\ProtonVPN.Launcher.exe",
                @"%ProgramFiles(x86)%\Proton Technologies\ProtonVPN\ProtonVPN.exe",
                @"%ProgramFiles%\Proton Technologies\ProtonVPN\ProtonVPN.exe"
            ],
            ["proton"], false),

        new("surfshark", "Surfshark", VpnProviderKind.Surfshark,
            [],
            [@"%ProgramFiles%\Surfshark\Surfshark.exe", @"%ProgramFiles(x86)%\Surfshark\Surfshark.exe"],
            ["surfshark"], false),

        new("wireguard", "WireGuard", VpnProviderKind.WireGuard,
            [],
            [@"%ProgramFiles%\WireGuard\wireguard.exe"],
            ["wireguard"], false),

        new("openvpn", "OpenVPN", VpnProviderKind.OpenVpn,
            [],
            [
                @"%ProgramFiles%\OpenVPN Connect\OpenVPNConnect.exe",
                @"%ProgramFiles%\OpenVPN\bin\openvpn-gui.exe",
                @"%ProgramFiles(x86)%\OpenVPN\bin\openvpn-gui.exe"
            ],
            ["openvpn", "tap-windows", "wintun"], false),

        new("adguard", "AdGuard VPN", VpnProviderKind.AdGuardVpn,
            [],
            [@"%ProgramFiles%\AdGuardVpn\AdGuardVpn.exe", @"%ProgramFiles(x86)%\AdGuardVpn\AdGuardVpn.exe"],
            ["adguard"], false),

        new("hiddify", "Hiddify", VpnProviderKind.Hiddify,
            [],
            [@"%ProgramFiles%\Hiddify\Hiddify.exe", @"%LocalAppData%\Programs\Hiddify\Hiddify.exe"],
            ["hiddify", "sing-box"], false),

        new("v2rayn", "v2rayN", VpnProviderKind.V2RayN,
            [],
            [@"%LocalAppData%\Programs\v2rayN\v2rayN.exe", @"%ProgramFiles%\v2rayN\v2rayN.exe"],
            ["sing-box", "wintun", "v2ray"], false),

        new("nekoray", "Nekoray / NekoBox", VpnProviderKind.Nekoray,
            [],
            [@"%LocalAppData%\Programs\nekoray\nekoray.exe", @"%ProgramFiles%\nekoray\nekoray.exe", @"%LocalAppData%\Programs\nekobox\nekobox.exe"],
            ["nekoray", "nekobox", "sing-box"], false),

        new("clash", "Clash Verge", VpnProviderKind.Clash,
            [],
            [@"%ProgramFiles%\Clash Verge\clash-verge.exe", @"%LocalAppData%\Programs\Clash Verge\clash-verge.exe"],
            ["clash", "mihomo"], false),

        new("happ", "Happ", VpnProviderKind.Happ,
            [],
            [@"%LocalAppData%\Programs\Happ\Happ.exe", @"%ProgramFiles%\Happ\Happ.exe"],
            ["happ", "sing-box"], false),

        new("outline", "Outline", VpnProviderKind.Outline,
            [],
            [@"%LocalAppData%\Programs\Outline\Outline.exe", @"%ProgramFiles(x86)%\Outline\Outline.exe"],
            ["outline"], false),

        new("radmin", "Radmin VPN", VpnProviderKind.RadminVpn,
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

        // 2. Known popular VPN apps
        foreach (var def in KnownProviders)
        {
            string? cli = FindFirstExisting(def.CliCandidates);
            string? app = FindFirstExisting(def.AppCandidates);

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
            if (seenNames.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase) || s.Contains(name, StringComparison.OrdinalIgnoreCase)))
                continue;

            bool connected = activeAdapters.Any(a =>
                a.Name.Contains(name, StringComparison.OrdinalIgnoreCase) ||
                a.Description.Contains(name, StringComparison.OrdinalIgnoreCase));

            list.Add(new VpnEntry(
                Id: $"reg:{name.ToLowerInvariant()}",
                Name: name,
                Kind: VpnProviderKind.GenericInstalled,
                CliPath: null,
                AppPath: exePath,
                SupportsDirectToggle: false,
                IsConnected: connected));
            seenNames.Add(name);
        }

        string? primaryAdapter = activeAdapters.FirstOrDefault().Name;
        return new VpnStateSnapshot(list, activeAdapters.Count > 0, primaryAdapter);
    }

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
                        ? Loc.Pick($"{entry.Name}: подключение выполнено.", $"{entry.Name}: connected.")
                        : Loc.Pick($"{entry.Name}: отключено.", $"{entry.Name}: disconnected."));
                }
            }
            catch (Exception ex)
            {
                _logger.Warning(nameof(VpnService), $"Сбой прямого переключения VPN {entry.Name}.", ex);
            }
        }

        // Fallback: report unknown error and open the VPN application so the user can toggle it directly.
        var launchResult = OpenVpnApp(entry);
        if (launchResult.Success)
        {
            return OperationResult.Fail(Loc.Pick(
                $"Произошла неизвестная ошибка — открыто приложение {entry.Name}.",
                $"An unknown error occurred — opened {entry.Name}."));
        }

        return OperationResult.Fail(Loc.Pick(
            $"Произошла неизвестная ошибка — не удалось открыть {entry.Name}.",
            $"An unknown error occurred — could not open {entry.Name}."));
    }

    public OperationResult OpenVpnApp(VpnEntry? entry)
    {
        try
        {
            string target = entry?.AppPath ?? "ms-settings:network-vpn";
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
            // Ignore Windows built-in Teredo/ISATAP/6to4 pseudo-tunnels.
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
            // Ignore WMI/network enumeration errors.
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

                        if (!displayName.Contains("VPN", StringComparison.OrdinalIgnoreCase))
                            continue;

                        // Skip Microsoft/driver helper packages.
                        if (displayName.Contains("Driver", StringComparison.OrdinalIgnoreCase) ||
                            displayName.Contains("TAP-", StringComparison.OrdinalIgnoreCase) ||
                            displayName.Contains("Wintun", StringComparison.OrdinalIgnoreCase))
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
