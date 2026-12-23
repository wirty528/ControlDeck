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

        try
        {
            enumerator = CreateEnumerator();
            if (enumerator is null)
                return Unavailable("Подсистема Core Audio недоступна.");

            ReadFlowState(
                enumerator,
                CoreAudioConstants.DataFlowRender,
                CoreAudioConstants.RoleMultimedia,
                isCapture: false,
                out int volumePercent,
                out bool isMuted,
                out _,
                out var outputDevices);

            ReadFlowState(
                enumerator,
                CoreAudioConstants.DataFlowCapture,
                CoreAudioConstants.RoleCommunications,
                isCapture: true,
                out int micVolumePercent,
                out bool isMicMuted,
                out int micMaxPercent,
                out var inputDevices);

            bool outputAvailable = outputDevices.Count > 0;
            bool micAvailable = inputDevices.Count > 0;
            string? statusMessage = outputAvailable
                ? null
                : Loc.Pick("Активные устройства вывода звука не найдены.", "No active audio output devices found.");

            return new AudioStateSnapshot(
                outputAvailable,
                volumePercent,
                isMuted,
                outputDevices,
                statusMessage,
                micAvailable,
                isMicMuted,
                micVolumePercent,
                inputDevices,
                micMaxPercent);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(AudioService), "Ошибка чтения состояния Core Audio.", ex);
            return Unavailable($"Аудио недоступно: {ex.Message}");
        }
        finally
        {
            ReleaseCom(enumerator);
        }
    }

    private static void ReadFlowState(
        IMMDeviceEnumerator enumerator,
        int dataFlow,
        int primaryRole,
        bool isCapture,
        out int volumePercent,
        out bool isMuted,
        out int maxPercent,
        out List<AudioDeviceInfo> devices)
    {
        IMMDevice? defaultDevice = null;
        IMMDeviceCollection? collection = null;
        IAudioEndpointVolume? endpointVolume = null;

        volumePercent = 0;
        isMuted = false;
        maxPercent = 100;
        devices = [];

        try
        {
            string? defaultId = null;

            bool gotDefault =
                enumerator.GetDefaultAudioEndpoint(dataFlow, primaryRole, out defaultDevice) == 0 &&
                defaultDevice is not null;

            if (!gotDefault && primaryRole != CoreAudioConstants.RoleMultimedia)
            {
                gotDefault =
                    enumerator.GetDefaultAudioEndpoint(dataFlow, CoreAudioConstants.RoleMultimedia, out defaultDevice) == 0 &&
                    defaultDevice is not null;
            }

            if (gotDefault && defaultDevice is not null)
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

                if (isCapture && TryReadMicBoost(defaultDevice, out float minDb, out float maxDb, out float currentDb))
                {
                    maxPercent = 200;
                    if (volumePercent >= 99 && currentDb > minDb + 0.05f)
                    {
                        float ratio = Math.Clamp((currentDb - minDb) / (maxDb - minDb), 0f, 1f);
                        volumePercent = 100 + (int)Math.Round(ratio * 100f);
                    }
                }
            }

            if (enumerator.EnumAudioEndpoints(
                    dataFlow,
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

                            var fallbackName = isCapture
                                ? Loc.Pick($"Микрофон #{i + 1}", $"Microphone #{i + 1}")
                                : Loc.Pick($"Устройство вывода #{i + 1}", $"Output device #{i + 1}");

                            var friendlyName = ReadDeviceFriendlyName(item) ?? fallbackName;
                            bool isDef = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);

                            devices.Add(new AudioDeviceInfo(
                                id,
                                friendlyName,
                                isDef,
                                isCapture ? AudioDeviceIconKind.Microphone : ClassifyDeviceIcon(friendlyName)));
                        }
                        finally
                        {
                            ReleaseCom(item);
                        }
                    }
                }
            }
        }
        finally
        {
            ReleaseCom(endpointVolume);
            ReleaseCom(collection);
            ReleaseCom(defaultDevice);
        }
    }

    public OperationResult SetVolume(int volumePercent)
    {
        volumePercent = Math.Clamp(volumePercent, 0, 100);
        return WithDefaultEndpointVolume(CoreAudioConstants.DataFlowRender, CoreAudioConstants.RoleMultimedia, vol =>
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
        return WithDefaultEndpointVolume(CoreAudioConstants.DataFlowRender, CoreAudioConstants.RoleMultimedia, vol =>
        {
            var ctx = Guid.Empty;
            int hr = vol.SetMute(muted, ref ctx);
            return hr == 0
                ? OperationResult.Ok(muted ? Loc.Pick("Звук выключен.", "Sound muted.") : Loc.Pick("Звук включён.", "Sound unmuted."))
                : OperationResult.Fail($"Не удалось переключить Mute (HRESULT 0x{hr:X8}).");
        });
    }

    public OperationResult ToggleMute()
    {
        return WithDefaultEndpointVolume(CoreAudioConstants.DataFlowRender, CoreAudioConstants.RoleMultimedia, vol =>
        {
            if (vol.GetMute(out bool currentlyMuted) != 0)
                return OperationResult.Fail("Не удалось прочитать статус Mute.");

            var ctx = Guid.Empty;
            bool next = !currentlyMuted;
            int hr = vol.SetMute(next, ref ctx);
            return hr == 0
                ? OperationResult.Ok(next ? Loc.Pick("Звук выключен.", "Sound muted.") : Loc.Pick("Звук включён.", "Sound unmuted."))
                : OperationResult.Fail($"Не удалось переключить Mute (HRESULT 0x{hr:X8}).");
        });
    }

    public OperationResult SetMicrophoneVolume(int volumePercent)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? defaultDevice = null;
        IAudioEndpointVolume? endpointVolume = null;
        IAudioVolumeLevel? boostControl = null;

        try
        {
            enumerator = CreateEnumerator();
            if (enumerator is null)
                return OperationResult.Fail("Подсистема Core Audio недоступна.");

            int hr = enumerator.GetDefaultAudioEndpoint(
                CoreAudioConstants.DataFlowCapture,
                CoreAudioConstants.RoleCommunications,
                out defaultDevice);

            if (hr != 0 || defaultDevice is null)
            {
                hr = enumerator.GetDefaultAudioEndpoint(
                    CoreAudioConstants.DataFlowCapture,
                    CoreAudioConstants.RoleMultimedia,
                    out defaultDevice);
            }

            if (hr != 0 || defaultDevice is null)
                return OperationResult.Fail(Loc.Pick("Микрофон по умолчанию не найден.", "Default microphone not found."));

            var iid = CoreAudioConstants.IidAudioEndpointVolume;
            hr = defaultDevice.Activate(ref iid, CoreAudioConstants.ClsCtxAll, 0, out var obj);
            if (hr != 0 || obj is not IAudioEndpointVolume vol)
                return OperationResult.Fail("Не удалось получить управление уровнем микрофона.");

            endpointVolume = vol;
            bool hasBoost = TryFindMicBoostControl(defaultDevice, out boostControl, out float minDb, out float maxDb, out float stepDb);
            int maxAllowed = hasBoost ? 200 : 100;
            volumePercent = Math.Clamp(volumePercent, 0, maxAllowed);

            var ctx = Guid.Empty;
            if (volumePercent <= 100)
            {
                hr = endpointVolume.SetMasterVolumeLevelScalar(volumePercent / 100f, ref ctx);
                if (hr != 0)
                    return OperationResult.Fail($"Не удалось установить уровень микрофона (HRESULT 0x{hr:X8}).");

                if (hasBoost && boostControl is not null)
                    _ = boostControl.SetLevelUniform(minDb, ref ctx);
            }
            else
            {
                hr = endpointVolume.SetMasterVolumeLevelScalar(1.0f, ref ctx);
                if (hr != 0)
                    return OperationResult.Fail($"Не удалось установить уровень микрофона (HRESULT 0x{hr:X8}).");

                if (hasBoost && boostControl is not null)
                {
                    float ratio = (volumePercent - 100) / 100f;
                    float targetDb = minDb + ratio * (maxDb - minDb);
                    if (stepDb > 0.01f)
                    {
                        targetDb = minDb + (float)Math.Round((targetDb - minDb) / stepDb) * stepDb;
                    }
                    targetDb = Math.Clamp(targetDb, minDb, maxDb);
                    _ = boostControl.SetLevelUniform(targetDb, ref ctx);
                }
            }

            // Automatically unmute microphone when user raises level above 0.
            if (volumePercent > 0 && endpointVolume.GetMute(out bool muted) == 0 && muted)
                endpointVolume.SetMute(false, ref ctx);

            return OperationResult.Ok($"{Loc.Pick("Микрофон", "Microphone")}: {volumePercent}%");
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(AudioService), "Ошибка управления уровнем микрофона.", ex);
            return OperationResult.Fail($"Ошибка управления микрофоном: {ex.Message}", ex);
        }
        finally
        {
            ReleaseCom(boostControl);
            ReleaseCom(endpointVolume);
            ReleaseCom(defaultDevice);
            ReleaseCom(enumerator);
        }
    }

    public OperationResult SetMicrophoneMute(bool muted)
    {
        return WithDefaultEndpointVolume(CoreAudioConstants.DataFlowCapture, CoreAudioConstants.RoleCommunications, vol =>
        {
            var ctx = Guid.Empty;
            int hr = vol.SetMute(muted, ref ctx);
            return hr == 0
                ? OperationResult.Ok(muted
                    ? Loc.Pick("Микрофон выключен.", "Microphone muted.")
                    : Loc.Pick("Микрофон включён.", "Microphone unmuted."))
                : OperationResult.Fail($"Не удалось переключить микрофон (HRESULT 0x{hr:X8}).");
        });
    }

    public OperationResult ToggleMicrophoneMute()
    {
        return WithDefaultEndpointVolume(CoreAudioConstants.DataFlowCapture, CoreAudioConstants.RoleCommunications, vol =>
        {
            if (vol.GetMute(out bool currentlyMuted) != 0)
                return OperationResult.Fail(Loc.Pick("Не удалось прочитать статус микрофона.", "Could not read microphone mute state."));

            var ctx = Guid.Empty;
            bool next = !currentlyMuted;
            int hr = vol.SetMute(next, ref ctx);
            return hr == 0
                ? OperationResult.Ok(next
                    ? Loc.Pick("Микрофон выключен.", "Microphone muted.")
                    : Loc.Pick("Микрофон включён.", "Microphone unmuted."))
                : OperationResult.Fail($"Не удалось переключить микрофон (HRESULT 0x{hr:X8}).");
        });
    }

    public OperationResult SetDefaultOutputDevice(string deviceId) =>
        SetDefaultEndpointInternal(
            deviceId,
            Loc.Pick("Устройство вывода звука переключено.", "Audio output device switched."),
            Loc.Pick("Windows отклонила смену устройства вывода.", "Windows rejected switching the output device."));

    public OperationResult SetDefaultInputDevice(string deviceId) =>
        SetDefaultEndpointInternal(
            deviceId,
            Loc.Pick("Микрофон переключён.", "Microphone switched."),
            Loc.Pick("Windows отклонила смену микрофона.", "Windows rejected switching the microphone."));

    private OperationResult SetDefaultEndpointInternal(string deviceId, string successMessage, string rejectedMessage)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return OperationResult.Fail(Loc.Pick("Не указан идентификатор аудиоустройства.", "Audio device ID is missing."));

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
                return OperationResult.Fail(rejectedMessage);
            }

            _logger.Info(nameof(AudioService), $"Аудиоустройство по умолчанию переключено: {deviceId}");
            return OperationResult.Ok(successMessage);
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(AudioService), "Ошибка переключения аудиоустройства.", ex);
            return OperationResult.Fail($"Не удалось переключить устройство: {ex.Message}", ex);
        }
        finally
        {
            ReleaseCom(policy);
        }
    }

    private OperationResult WithDefaultEndpointVolume(
        int dataFlow,
        int primaryRole,
        Func<IAudioEndpointVolume, OperationResult> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? defaultDevice = null;
        IAudioEndpointVolume? volume = null;

        try
        {
            enumerator = CreateEnumerator();
            if (enumerator is null)
                return OperationResult.Fail("Подсистема Core Audio недоступна.");

            int hr = enumerator.GetDefaultAudioEndpoint(dataFlow, primaryRole, out defaultDevice);
            if ((hr != 0 || defaultDevice is null) && primaryRole != CoreAudioConstants.RoleMultimedia)
            {
                hr = enumerator.GetDefaultAudioEndpoint(dataFlow, CoreAudioConstants.RoleMultimedia, out defaultDevice);
            }

            if (hr != 0 || defaultDevice is null)
            {
                return OperationResult.Fail(dataFlow == CoreAudioConstants.DataFlowCapture
                    ? Loc.Pick("Микрофон по умолчанию не найден.", "Default microphone not found.")
                    : Loc.Pick("Устройство вывода звука по умолчанию не найдено.", "Default audio output device not found."));
            }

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

    private static bool TryReadMicBoost(
        IMMDevice captureDevice,
        out float minDb,
        out float maxDb,
        out float currentDb)
    {
        minDb = 0f;
        maxDb = 0f;
        currentDb = 0f;

        if (!TryFindMicBoostControl(captureDevice, out var boostControl, out minDb, out maxDb, out _))
            return false;

        try
        {
            if (boostControl is not null && boostControl.GetLevel(0, out currentDb) == 0)
                return true;
        }
        finally
        {
            ReleaseCom(boostControl);
        }

        return false;
    }

    private static bool TryFindMicBoostControl(
        IMMDevice captureDevice,
        out IAudioVolumeLevel? boostControl,
        out float minDb,
        out float maxDb,
        out float stepDb)
    {
        boostControl = null;
        minDb = 0f;
        maxDb = 0f;
        stepDb = 0f;

        IDeviceTopology? topology = null;
        IConnector? connector = null;
        IConnector? connectedTo = null;

        try
        {
            var topoIid = CoreAudioConstants.IidDeviceTopology;
            if (captureDevice.Activate(ref topoIid, CoreAudioConstants.ClsCtxAll, 0, out var topoObj) != 0 ||
                topoObj is not IDeviceTopology topo)
                return false;

            topology = topo;
            if (topology.GetConnector(0, out connector) != 0 || connector is null)
                return false;

            if (connector.GetConnectedTo(out connectedTo) != 0 || connectedTo is null)
                return false;

            if (connectedTo is not IPart startPart)
                return false;

            var visited = new HashSet<uint>();
            var queue = new Queue<IPart>();
            queue.Enqueue(startPart);

            int inspected = 0;
            while (queue.Count > 0 && inspected < 24)
            {
                var part = queue.Dequeue();
                inspected++;

                bool shouldReleasePart = !ReferenceEquals(part, startPart);
                try
                {
                    if (part.GetLocalId(out uint localId) == 0 && !visited.Add(localId))
                        continue;

                    if (part.GetPartType(out int partType) == 0 && partType == 1) // Subunit
                    {
                        _ = part.GetName(out var name);
                        bool looksLikeBoost = !string.IsNullOrWhiteSpace(name) &&
                            (name.Contains("boost", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("усилен", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("gain", StringComparison.OrdinalIgnoreCase));

                        if (looksLikeBoost)
                        {
                            var volIid = CoreAudioConstants.IidAudioVolumeLevel;
                            if (part.Activate(CoreAudioConstants.ClsCtxAll, ref volIid, out var volObj) == 0 &&
                                volObj is IAudioVolumeLevel volLevel)
                            {
                                if (volLevel.GetLevelRange(0, out float min, out float max, out float step) == 0 &&
                                    max > min && max > 0.5f)
                                {
                                    boostControl = volLevel;
                                    minDb = min;
                                    maxDb = max;
                                    stepDb = step;
                                    return true;
                                }

                                ReleaseCom(volLevel);
                            }
                        }
                    }

                    if (part.EnumPartsIncoming(out var incoming) == 0 && incoming is not null)
                    {
                        try
                        {
                            if (incoming.GetCount(out uint count) == 0)
                            {
                                for (uint i = 0; i < count; i++)
                                {
                                    if (incoming.GetPart(i, out var nextPart) == 0 && nextPart is not null)
                                        queue.Enqueue(nextPart);
                                }
                            }
                        }
                        finally
                        {
                            ReleaseCom(incoming);
                        }
                    }
                }
                finally
                {
                    if (shouldReleasePart)
                        ReleaseCom(part);
                }
            }

            while (queue.Count > 0)
            {
                var leftover = queue.Dequeue();
                if (!ReferenceEquals(leftover, startPart))
                    ReleaseCom(leftover);
            }

            return false;
        }
        catch
        {
            ReleaseCom(boostControl);
            boostControl = null;
            return false;
        }
        finally
        {
            ReleaseCom(connectedTo);
            ReleaseCom(connector);
            ReleaseCom(topology);
        }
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
