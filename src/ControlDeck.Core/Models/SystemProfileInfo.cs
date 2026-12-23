namespace ControlDeck.Core.Models;

public enum DeviceCategory
{
    Desktop = 0,
    Laptop = 1,
    Tablet = 2
}

public sealed record SystemProfileInfo(
    DeviceCategory Category,
    string DeviceTypeName,
    string DeviceSubtitle,
    string CpuName,
    string GpuName,
    string RamSummary,
    string StorageSummary,
    string MonitorsSummary,
    string WindowsVersion,
    string SystemLanguage,
    DeviceFormFactorInfo FormFactor);
