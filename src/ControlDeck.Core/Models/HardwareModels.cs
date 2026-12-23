namespace ControlDeck.Core.Models;

public enum AudioDeviceIconKind
{
    Speakers = 0,
    Headphones = 1,
    Monitor = 2,
    Unknown = 3,
    Microphone = 4
}

public sealed record AudioDeviceInfo(
    string Id,
    string Name,
    bool IsDefault,
    AudioDeviceIconKind IconKind);

public sealed record AudioStateSnapshot(
    bool IsAvailable,
    int VolumePercent,
    bool IsMuted,
    IReadOnlyList<AudioDeviceInfo> OutputDevices,
    string? StatusMessage,
    bool IsMicrophoneAvailable = false,
    bool IsMicrophoneMuted = false,
    int MicrophoneVolumePercent = 0,
    IReadOnlyList<AudioDeviceInfo>? InputDevices = null,
    int MicrophoneMaxPercent = 100);

public sealed record DisplayBrightnessInfo(
    bool IsSupported,
    int Level,
    string SourceDescription,
    int ControlledMonitorCount,
    string? StatusMessage);

public sealed record NightLightState(
    bool IsSupported,
    bool IsEnabled,
    string? StatusMessage);

public sealed record TelemetrySnapshot(
    double CpuPercent,
    double UsedRamGb,
    double TotalRamGb,
    double RamPercent,
    double DiskFreeGb,
    double DiskTotalGb,
    double DiskUsedPercent,
    string SystemDriveName);
