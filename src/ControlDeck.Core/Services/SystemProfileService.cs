using System.Management;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;
using Microsoft.Win32;

namespace ControlDeck.Core.Services;

public sealed partial class SystemProfileService : ISystemProfileService
{
    private static readonly string[] VirtualGpuMarkers =
    [
        "microsoft basic display",
        "virtual",
        "parsec",
        "teamviewer",
        "citrix",
        "oculus",
        "meta",
        "iddsample",
        "remote"
    ];

    private static readonly string[] DiscreteGpuMarkers =
    [
        "nvidia",
        "rtx",
        "gtx",
        "radeon rx",
        "amd radeon",
        "intel arc"
    ];

    private readonly IPowerService _powerService;
    private readonly AppLogger _logger;

    public SystemProfileService(IPowerService powerService, AppLogger logger)
    {
        _powerService = powerService;
        _logger = logger;
    }

    public Task<SystemProfileInfo> DetectProfileAsync(CancellationToken cancellationToken = default)
        => Task.Run(() => DetectProfileCore(cancellationToken), cancellationToken);

    private SystemProfileInfo DetectProfileCore(CancellationToken ct)
    {
        var formFactor = _powerService.GetDeviceFormFactor();
        int role = 1;
        try
        {
            role = NativePowerMethods.PowerDeterminePlatformRoleEx(NativePowerMethods.POWER_PLATFORM_ROLE_V2);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(SystemProfileService), "Не удалось определить PowerDeterminePlatformRoleEx.", ex);
        }

        DeviceCategory category;
        string deviceTypeName;
        string deviceSubtitle;
        if (formFactor.HasLid || role == (int)NativePowerMethods.PowerPlatformRole.Mobile)
        {
            category = DeviceCategory.Laptop;
            deviceTypeName = Loc.Pick("Ноутбук", "Laptop");
            deviceSubtitle = Loc.Pick("Доступны функции батареи и крышки", "Battery and lid controls enabled");
        }
        else if (role == (int)NativePowerMethods.PowerPlatformRole.Slate)
        {
            category = DeviceCategory.Tablet;
            deviceTypeName = Loc.Pick("Планшет Windows", "Windows Tablet");
            deviceSubtitle = Loc.Pick("Доступен контроль батареи", "Battery controls enabled");
        }
        else
        {
            category = DeviceCategory.Desktop;
            deviceTypeName = Loc.Pick("Настольный ПК", "Desktop PC");
            deviceSubtitle = Loc.Pick("Ноутбучные параметры скрыты", "Laptop-only controls hidden");
        }

        ct.ThrowIfCancellationRequested();
        string cpu = ReadCpuName();
        ct.ThrowIfCancellationRequested();
        string gpu = ReadGpuName();
        string ram = ReadRamSummary();
        string storage = ReadStorageSummary();
        string monitors = WorkspaceMapService.FormatMonitorsSummary(WorkspaceMapService.EnumerateMonitors());
        string windowsVersion = ReadWindowsVersion();
        string systemLanguage = Loc.GetSystemLanguageDisplay();

        return new SystemProfileInfo(
            category,
            deviceTypeName,
            deviceSubtitle,
            cpu,
            gpu,
            ram,
            storage,
            monitors,
            windowsVersion,
            systemLanguage,
            formFactor);
    }

    private string ReadCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            if (key?.GetValue("ProcessorNameString") is string raw && !string.IsNullOrWhiteSpace(raw))
            {
                return CleanCpuName(raw);
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(SystemProfileService), "Не удалось прочитать имя CPU из реестра.", ex);
        }

        return $"Процессор x64 ({Environment.ProcessorCount} пот.)";
    }

    private string ReadGpuName()
    {
        try
        {
            var names = new List<string>();
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"\\.\root\CIMV2"),
                new ObjectQuery("SELECT Name FROM Win32_VideoController"));
            using var results = searcher.Get();

            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    if (obj["Name"] is string name && !string.IsNullOrWhiteSpace(name))
                    {
                        names.Add(name.Trim());
                    }
                }
            }

            return SelectPreferredGpu(names);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(SystemProfileService), "Не удалось прочитать список GPU через WMI.", ex);
            return "Видеоадаптер Windows";
        }
    }

    private string ReadRamSummary()
    {
        try
        {
            var status = new NativeSystemInfoMethods.MEMORYSTATUSEX
            {
                dwLength = (uint)Marshal.SizeOf<NativeSystemInfoMethods.MEMORYSTATUSEX>()
            };

            if (NativeSystemInfoMethods.GlobalMemoryStatusEx(ref status) && status.ullTotalPhys > 0)
            {
                return FormatRamSummary(status.ullTotalPhys);
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(SystemProfileService), "Не удалось прочитать объём RAM.", ex);
        }

        return "Не определено";
    }

    private string ReadStorageSummary()
    {
        try
        {
            var drives = DriveInfo.GetDrives()
                .Where(static d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0)
                .ToList();

            if (drives.Count == 0)
                return Loc.Pick("Не определено", "Unknown");

            const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
            double totalGb = drives.Sum(static d => d.TotalSize / bytesPerGb);

            string countWord = Loc.IsRussian ? GetDiskWord(drives.Count) : (drives.Count == 1 ? "drive" : "drives");
            string tbUnit = Loc.Pick("ТБ", "TB");
            string gbUnit = Loc.Pick("ГБ", "GB");
            string totalText = totalGb >= 1000.0
                ? $"{totalGb / 1024.0:F1} {tbUnit}"
                : $"{Math.Round(totalGb):0} {gbUnit}";

            var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var sysDrive = drives.FirstOrDefault(d => string.Equals(d.Name, sysRoot, StringComparison.OrdinalIgnoreCase))
                           ?? drives[0];

            string sysLabel = sysDrive.Name.TrimEnd('\\');
            double sysFreeGb = sysDrive.AvailableFreeSpace / bytesPerGb;
            string freeText = sysFreeGb >= 1000.0
                ? $"{sysFreeGb / 1024.0:F1} {tbUnit}"
                : $"{Math.Round(sysFreeGb):0} {gbUnit}";

            string freeWord = Loc.Pick("свободно", "free");
            return $"{drives.Count} {countWord} • {totalText} ({sysLabel} {freeWord} {freeText})";
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(SystemProfileService), "Не удалось прочитать информацию о накопителях.", ex);
            return "Не определено";
        }
    }

    private string ReadWindowsVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key is not null)
            {
                var productName = key.GetValue("ProductName") as string;
                var displayVersion = key.GetValue("DisplayVersion") as string;
                var buildNumber = key.GetValue("CurrentBuildNumber") as string;
                return FormatWindowsVersion(productName, displayVersion, buildNumber);
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(SystemProfileService), "Не удалось прочитать версию Windows.", ex);
        }

        return $"Windows ({Environment.OSVersion.Version.Build})";
    }

    public static string CleanCpuName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "Процессор x64";

        return WhitespaceRegex().Replace(raw.Trim(), " ");
    }

    public static string SelectPreferredGpu(IEnumerable<string> names)
    {
        var list = names
            .Where(static n => !string.IsNullOrWhiteSpace(n))
            .Select(static n => n.Trim())
            .ToList();

        if (list.Count == 0)
            return "Видеоадаптер Windows";

        var physical = list
            .Where(static n => !VirtualGpuMarkers.Any(m => n.Contains(m, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var candidates = physical.Count > 0 ? physical : list;
        var discrete = candidates.FirstOrDefault(
            static n => DiscreteGpuMarkers.Any(m => n.Contains(m, StringComparison.OrdinalIgnoreCase)));

        return discrete ?? candidates[0];
    }

    public static string FormatRamSummary(ulong totalBytes)
    {
        const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
        double gb = totalBytes / bytesPerGb;
        double rounded = Math.Round(gb);
        string unit = Loc.Pick("ГБ", "GB");

        if (Math.Abs(gb - rounded) <= 0.4)
            return $"{rounded:0} {unit}";

        return $"{gb:F1} {unit}";
    }

    public static string FormatWindowsVersion(string? productName, string? displayVersion, string? buildNumber)
    {
        string name = string.IsNullOrWhiteSpace(productName) ? "Windows" : productName.Trim();
        int build = 0;
        bool hasBuild = !string.IsNullOrWhiteSpace(buildNumber) && int.TryParse(buildNumber.Trim(), out build);

        if (hasBuild && build >= 22000 && name.Contains("Windows 10", StringComparison.OrdinalIgnoreCase))
        {
            name = name.Replace("Windows 10", "Windows 11", StringComparison.OrdinalIgnoreCase);
        }

        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(displayVersion))
            parts.Add(displayVersion.Trim());
        if (hasBuild)
            parts.Add($"{Loc.Pick("сборка", "build")} {build}");

        return parts.Count > 0 ? $"{name} ({string.Join(" • ", parts)})" : name;
    }

    private static string GetDiskWord(int count)
    {
        int mod100 = count % 100;
        if (mod100 is >= 11 and <= 14) return "дисков";
        return (count % 10) switch
        {
            1 => "диск",
            2 or 3 or 4 => "диска",
            _ => "дисков"
        };
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
