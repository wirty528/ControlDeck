namespace ControlDeck.Core.Models;

public enum VpnProviderKind
{
    WindowsBuiltIn,
    CloudflareWarp,
    Tailscale,
    Mullvad,
    NordVpn,
    Windscribe,
    ExpressVpn,
    ProtonVpn,
    Surfshark,
    AmneziaVpn,
    WireGuard,
    OpenVpn,
    AdGuardVpn,
    Hiddify,
    V2RayN,
    Nekoray,
    Clash,
    Outline,
    Happ,
    RadminVpn,
    GenericInstalled
}

public sealed record VpnEntry(
    string Id,
    string Name,
    VpnProviderKind Kind,
    string? CliPath,
    string? AppPath,
    bool SupportsDirectToggle,
    bool IsConnected)
{
    public override string ToString() => Name;
}

public sealed record VpnStateSnapshot(
    IReadOnlyList<VpnEntry> Providers,
    bool IsAnyVpnConnected,
    string? ActiveAdapterName);
