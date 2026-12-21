using System.Runtime.InteropServices;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class AudioService : IAudioService
{
    private readonly AppLogger _logger;

    public AudioService(AppLogger logger)
    {
        _logger = logger;
    }

    public AudioStateSnapshot GetSnapshot()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? defaultDevice = null;
        IMMDeviceCollection? collection = null;
        IAudioEndpointVolume? endpointVolume = null;

        try
        {
            enumerator = CreateEnumerator();
            if (enumerator is null)
                return Unavailable("Подсистема Core Audio недоступна.");

            string? defaultId = null;
            int volumePercent = 0;
            bool isMuted = false;

            if (enumerator.GetDefaultAudioEndpoint(
                    CoreAudioConstants.DataFlowRender,
                    CoreAudioConstants.RoleMultimedia,
                    out defaultDevice) == 0 && defaultDevice is not null)
            {
                defaultDevice.GetId(out defaultId);

                var volumeIid = CoreAudioConstants.IidAudioEndpointVolume;
                if (defaultDevice.Activate(ref volumeIid, CoreAudioConstants.ClsCtxAll, 0, out var volObj) == 0 &&
                    volObj is IAudioEndpointVolume vol)
                {
                    endpointVolume = vol;
                    if (endpointVolume.GetMasterVolumeLevelScalar(out float scalar) == 0)
                        volumePercent = Math.Clamp((int)Math.Round(scalar * 100f), 0, 100);

                    _ = endpointVolume.GetMute(out isMuted);
                }
            }

            var devices = new List<AudioDeviceInfo>();
            if (enumerator.EnumAudioEndpoints(
                    CoreAudioConstants.DataFlowRender,
                    CoreAudioConstants.DeviceStateActive,
                    out collection) == 0 && collection is not null)
            {
                if (collection.GetCount(out uint count) == 0)
                {
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice? item = null;
                        try
                        {
                            if (collection.Item(i, out item) != 0 || item is null)
                                continue;

                            if (item.GetId(out var id) != 0 || string.IsNullOrWhiteSpace(id))
                                continue;

                            var friendlyName = ReadDeviceFriendlyName(item) ?? $"Устройство вывода #{i + 1}";
                            bool isDef = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);

                            devices.Add(new AudioDeviceInfo(
                                id,
                                friendlyName,
                                isDef,
                                ClassifyDeviceIcon(friendlyName)));
                        }
                        finally
                        {
                            ReleaseCom(item);
                        }
                    }
                }
            }

            if (devices.Count == 0)
                return Unavailable("Активные устройства вывода звука не найдены.");

            return new AudioStateSnapshot(true, volumePercent, isMuted, devices, null);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(AudioService), "Ошибка чтения состояния Core Audio.", ex);
            return Unavailable($"Аудио недоступно: {ex.Message}");
        }
        finally
        {
            ReleaseCom(endpointVolume);
            ReleaseCom(collection);
            ReleaseCom(defaultDevice);
            ReleaseCom(enumerator);
        }
    }

    public OperationResult SetVolume(int volumePercent)
    {
        volumePercent = Math.Clamp(volumePercent, 0, 100);
        return WithDefaultEndpointVolume(vol =>
        {
            var ctx = Guid.Empty;
            int hr = vol.SetMasterVolumeLevelScalar(volumePercent / 100f, ref ctx);
            if (hr != 0)
                return OperationResult.Fail($"Не удалось установить громкость (HRESULT 0x{hr:X8}).");

            // Automatically unmute when user explicitly raises volume above 0.
            if (volumePercent > 0 && vol.GetMute(out bool muted) == 0 && muted)
                vol.SetMute(false, ref ctx);

            return OperationResult.Ok($"Громкость: {volumePercent}%");
        });
    }

    public OperationResult SetMute(bool muted)
    {
        return WithDefaultEndpointVolume(vol =>
        {
            var ctx = Guid.Empty;
            int hr = vol.SetMute(muted, ref ctx);
            return hr == 0
                ? OperationResult.Ok(muted ? "Звук выключен." : "Звук включён.")
                : OperationResult.Fail($"Не удалось переключить Mute (HRESULT 0x{hr:X8}).");
        });
    }

    public OperationResult ToggleMute()
    {
        return WithDefaultEndpointVolume(vol =>
        {
            if (vol.GetMute(out bool currentlyMuted) != 0)
                return OperationResult.Fail("Не удалось прочитать статус Mute.");

            var ctx = Guid.Empty;
            bool next = !currentlyMuted;
            int hr = vol.SetMute(next, ref ctx);
            return hr == 0
                ? OperationResult.Ok(next ? "Звук выключен." : "Звук включён.")
                : OperationResult.Fail($"Не удалось переключить Mute (HRESULT 0x{hr:X8}).");
        });
    }

    public OperationResult SetDefaultOutputDevice(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return OperationResult.Fail("Не указан идентификатор аудиоустройства.");

        IAudioPolicyConfig? policy = null;
        try
        {
            var policyType = Type.GetTypeFromCLSID(CoreAudioConstants.ClsidPolicyConfigClient);
            if (policyType is null)
                return OperationResult.Fail("COM-интерфейс смены аудиоустройства недоступен.");

            policy = Activator.CreateInstance(policyType) as IAudioPolicyConfig;
            if (policy is null)
                return OperationResult.Fail("Не удалось создать IPolicyConfig.");

            int hr1 = policy.SetDefaultEndpoint(deviceId, CoreAudioConstants.RoleConsole);
            int hr2 = policy.SetDefaultEndpoint(deviceId, CoreAudioConstants.RoleMultimedia);
            int hr3 = policy.SetDefaultEndpoint(deviceId, CoreAudioConstants.RoleCommunications);

            if (hr1 != 0 && hr2 != 0 && hr3 != 0)
            {
                _logger.Warning(nameof(AudioService), $"SetDefaultEndpoint вернул ошибки: 0x{hr1:X8}, 0x{hr2:X8}, 0x{hr3:X8}.");
                return OperationResult.Fail("Windows отклонила смену устройства вывода.");
            }

            _logger.Info(nameof(AudioService), $"Устройство вывода переключено: {deviceId}");
            return OperationResult.Ok(Loc.Pick("Устройство вывода звука переключено.", "Audio output device switched."));
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(AudioService), "Ошибка переключения устройства вывода звука.", ex);
            return OperationResult.Fail($"Не удалось переключить устройство: {ex.Message}", ex);
        }
        finally
        {
            ReleaseCom(policy);
        }
    }

    private OperationResult WithDefaultEndpointVolume(Func<IAudioEndpointVolume, OperationResult> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? defaultDevice = null;
        IAudioEndpointVolume? volume = null;

        try
        {
            enumerator = CreateEnumerator();
            if (enumerator is null)
                return OperationResult.Fail("Подсистема Core Audio недоступна.");

            int hr = enumerator.GetDefaultAudioEndpoint(
                CoreAudioConstants.DataFlowRender,
                CoreAudioConstants.RoleMultimedia,
                out defaultDevice);

            if (hr != 0 || defaultDevice is null)
                return OperationResult.Fail("Устройство вывода звука по умолчанию не найдено.");

            var iid = CoreAudioConstants.IidAudioEndpointVolume;
            hr = defaultDevice.Activate(ref iid, CoreAudioConstants.ClsCtxAll, 0, out var obj);
            if (hr != 0 || obj is not IAudioEndpointVolume endpointVolume)
                return OperationResult.Fail("Не удалось получить управление громкостью устройства.");

            volume = endpointVolume;
            return action(volume);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(AudioService), "Ошибка управления громкостью Core Audio.", ex);
            return OperationResult.Fail($"Ошибка управления звуком: {ex.Message}", ex);
        }
        finally
        {
            ReleaseCom(volume);
            ReleaseCom(defaultDevice);
            ReleaseCom(enumerator);
        }
    }

    private static IMMDeviceEnumerator? CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(CoreAudioConstants.ClsidMmDeviceEnumerator);
        return type is null ? null : Activator.CreateInstance(type) as IMMDeviceEnumerator;
    }

    private static string? ReadDeviceFriendlyName(IMMDevice device)
    {
        IPropertyStore? store = null;
        try
        {
            if (device.OpenPropertyStore(CoreAudioConstants.StgmRead, out store) != 0 || store is null)
                return null;

            var key = CoreAudioConstants.DeviceFriendlyNameKey;
            if (store.GetValue(ref key, out var prop) != 0)
                return null;

            try
            {
                return prop.GetStringValue();
            }
            finally
            {
                _ = CoreAudioConstants.PropVariantClear(ref prop);
            }
        }
        finally
        {
            ReleaseCom(store);
        }
    }

    private static AudioDeviceIconKind ClassifyDeviceIcon(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.Contains("headphone") || lower.Contains("headset") || lower.Contains("earphone") ||
            lower.Contains("airpods") || lower.Contains("buds") || lower.Contains("наушник") ||
            lower.Contains("гарнитур") || lower.Contains("hyperx") || lower.Contains("logitech g"))
        {
            return AudioDeviceIconKind.Headphones;
        }

        if (lower.Contains("hdmi") || lower.Contains("displayport") || lower.Contains("monitor") ||
            lower.Contains("монитор") || lower.Contains("nvidia high definition") ||
            lower.Contains("amd high definition") || lower.Contains("tv"))
        {
            return AudioDeviceIconKind.Monitor;
        }

        if (lower.Contains("speaker") || lower.Contains("динамик") || lower.Contains("колонк") ||
            lower.Contains("realtek") || lower.Contains("line out"))
        {
            return AudioDeviceIconKind.Speakers;
        }

        return AudioDeviceIconKind.Unknown;
    }

    private static AudioStateSnapshot Unavailable(string message) =>
        new(false, 0, false, [], message);

    private static void ReleaseCom(object? comObject)
    {
        if (comObject is not null && Marshal.IsComObject(comObject))
        {
            Marshal.ReleaseComObject(comObject);
        }
    }
}
