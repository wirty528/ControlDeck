using ControlDeck.Core.Logging;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace ControlDeck.App.Helpers;

/// <summary>
/// Event-driven (no polling) Wi-Fi / Ethernet / Bluetooth status for the header indicators.
/// </summary>
public sealed class ConnectivityMonitor : IDisposable
{
    private readonly AppLogger _logger;
    private readonly List<Radio> _radios = [];
    private bool _started;
    private bool _disposed;

    public bool HasWifiAdapter { get; private set; }
    public bool IsWifiRadioOn { get; private set; }
    public bool IsWifiConnected { get; private set; }
    public bool IsEthernetConnected { get; private set; }
    public string? Ssid { get; private set; }
    public int SignalBars { get; private set; }
    public bool HasBluetooth { get; private set; }
    public bool IsBluetoothOn { get; private set; }

    public event EventHandler? Changed;

    public ConnectivityMonitor(AppLogger logger) => _logger = logger;

    public async Task StartAsync()
    {
        if (_started) return;
        _started = true;

        try
        {
            var radios = await Radio.GetRadiosAsync();
            foreach (var radio in radios)
            {
                if (radio.Kind is RadioKind.WiFi or RadioKind.Bluetooth)
                {
                    radio.StateChanged += OnRadioStateChanged;
                    _radios.Add(radio);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(ConnectivityMonitor), "Не удалось получить список радиомодулей.", ex);
        }

        try
        {
            NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(ConnectivityMonitor), "Не удалось подписаться на изменения сети.", ex);
        }

        Refresh();
    }

    public void Refresh()
    {
        if (_disposed) return;

        try
        {
            var wifi = _radios.FirstOrDefault(static r => r.Kind == RadioKind.WiFi);
            var bt = _radios.FirstOrDefault(static r => r.Kind == RadioKind.Bluetooth);

            HasWifiAdapter = wifi is not null;
            IsWifiRadioOn = wifi?.State == RadioState.On;
            HasBluetooth = bt is not null;
            IsBluetoothOn = bt?.State == RadioState.On;

            IsWifiConnected = false;
            IsEthernetConnected = false;
            Ssid = null;
            SignalBars = 0;

            var profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile is not null && profile.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None)
            {
                if (profile.IsWlanConnectionProfile)
                {
                    IsWifiConnected = true;
                    HasWifiAdapter = true;
                    Ssid = profile.WlanConnectionProfileDetails?.GetConnectedSsid();
                    SignalBars = profile.GetSignalBars() ?? 0;
                }
                else
                {
                    IsEthernetConnected = true;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(ConnectivityMonitor), "Ошибка чтения состояния сети.", ex);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnRadioStateChanged(Radio sender, object args) => Refresh();

    private void OnNetworkStatusChanged(object sender) => Refresh();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var radio in _radios)
        {
            try { radio.StateChanged -= OnRadioStateChanged; } catch { }
        }
        _radios.Clear();

        try { NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged; } catch { }
    }
}
