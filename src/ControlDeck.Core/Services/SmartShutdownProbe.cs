using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Logging;
using Microsoft.Win32;

namespace ControlDeck.Core.Services;

public sealed record ProcessActivitySample(
    int ProcessId,
    string ProcessName,
    string? WindowTitle,
    TimeSpan TotalCpuTime,
    ulong WriteTransferBytes,
    ulong ReadTransferBytes,
    DateTime SampledAtUtc,
    string? ExecutablePath = null,
    long WorkingSetBytes = 0);

public sealed record DownloadFileSnapshot(
    string FullPath,
    string FileName,
    long LengthBytes,
    DateTime LastWriteUtc);

public sealed record SteamActiveDownload(
    string AppId,
    string Name,
    int StateFlags,
    long BytesDownloaded,
    long BytesToDownload,
    long BytesStaged,
    long BytesToStage)
{
    public bool IsStagingOrPatching => (StateFlags & 65536) != 0 || (StateFlags & 131072) != 0;
    public int ProgressPercent =>
        BytesToDownload > 0
            ? Math.Clamp((int)Math.Round((BytesDownloaded * 100.0) / BytesToDownload), 0, 100)
            : (BytesToStage > 0 ? Math.Clamp((int)Math.Round((BytesStaged * 100.0) / BytesToStage), 0, 100) : 0);
}

public sealed record ExplorerTransferInfo(
    nint WindowHandle,
    string Title,
    double? ProgressPercent);

public interface ISmartShutdownProbe
{
    IReadOnlyDictionary<int, ProcessActivitySample> CaptureProcessSamples(bool includeExecutableInfo = false);
    ulong GetSystemNetworkBytesReceived();
    IReadOnlyList<DownloadFileSnapshot> ScanActiveDownloadFiles();
    IReadOnlyList<SteamActiveDownload> ScanSteamDownloads() => [];
    IReadOnlyList<ExplorerTransferInfo> ScanExplorerTransfers() => [];
    TimeSpan GetUserIdleTime() => TimeSpan.FromMinutes(10);
    bool IsProcessRunning(int processId);
    void SetSystemKeepAwake(bool keepAwake);
}

public sealed partial class WindowsSmartShutdownProbe : ISmartShutdownProbe, IDisposable
{
    private static readonly string[] PartialDownloadExtensions =
    [
        ".crdownload",
        ".part",
        ".!qb",
        ".!ut",
        ".opdownload",
        ".aria2",
        ".download",
        ".bc!",
        ".fdmdownload"
    ];

    private static readonly string[] VirtualAdapterMarkers =
    [
        "wintun", "wireguard", "tap-windows", "openvpn", "happ", "radmin",
        "hyper-v", "vethernet", "wsl", "zerotier", "tailscale", "cloudflare",
        "warp", "nordlynx", "amnezia", "proton", "surfshark", "vmware", "virtualbox"
    ];

    private readonly AppLogger _logger;
    private readonly Lock _powerReqSync = new();
    private SafeNativeHandle? _powerRequestHandle;
    private bool _powerRequestActive;

    public WindowsSmartShutdownProbe(AppLogger logger)
    {
        _logger = logger;
    }

    public IReadOnlyDictionary<int, ProcessActivitySample> CaptureProcessSamples(bool includeExecutableInfo = false)
    {
        var result = new Dictionary<int, ProcessActivitySample>(256);
        var nowUtc = DateTime.UtcNow;
        int currentPid = Environment.ProcessId;

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(WindowsSmartShutdownProbe), "Не удалось перечислить процессы.", ex);
            return result;
        }

        foreach (var proc in processes)
        {
            try
            {
                int pid = proc.Id;
                if (pid <= 4 || pid == currentPid)
                    continue;

                string name = proc.ProcessName;
                TimeSpan cpuTime = TimeSpan.Zero;
                try { cpuTime = proc.TotalProcessorTime; } catch { }

                string? windowTitle = null;
                try
                {
                    if (!string.IsNullOrWhiteSpace(proc.MainWindowTitle))
                        windowTitle = proc.MainWindowTitle.Trim();
                }
                catch { }

                string? exePath = null;
                long workingSet = 0;
                if (includeExecutableInfo)
                {
                    try { exePath = proc.MainModule?.FileName; } catch { }
                    try { workingSet = proc.WorkingSet64; } catch { }
                }

                ulong writeBytes = 0;
                ulong readBytes = 0;
                using var handle = NativeSystemInfoMethods.OpenProcess(
                    NativeSystemInfoMethods.PROCESS_QUERY_LIMITED_INFORMATION,
                    false,
                    pid);

                if (!handle.IsInvalid && NativeSystemInfoMethods.GetProcessIoCounters(handle, out var io))
                {
                    writeBytes = io.WriteTransferCount;
                    readBytes = io.ReadTransferCount;
                }

                result[pid] = new ProcessActivitySample(
                    pid,
                    name,
                    windowTitle,
                    cpuTime,
                    writeBytes,
                    readBytes,
                    nowUtc,
                    exePath,
                    workingSet);
            }
            catch
            {
                // Process exited or denied access during sampling.
            }
            finally
            {
                proc.Dispose();
            }
        }

        return result;
    }

    public ulong GetSystemNetworkBytesReceived()
    {
        ulong total = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                {
                    continue;
                }

                // Skip VPN / virtual adapters so traffic isn't double-counted when VPN is active.
                if (IsVirtualOrVpnAdapter(nic.Name, nic.Description))
                    continue;

                try
                {
                    var stats = nic.GetIPStatistics();
                    if (stats.BytesReceived > 0)
                        total += unchecked((ulong)stats.BytesReceived);
                }
                catch
                {
                    // Skip adapters that don't expose IP stats.
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(WindowsSmartShutdownProbe), "Не удалось прочитать сетевую статистику.", ex);
        }

        return total;
    }

    public IReadOnlyList<DownloadFileSnapshot> ScanActiveDownloadFiles()
    {
        var files = new List<DownloadFileSnapshot>();
        var dirs = CollectDownloadDirectories();
        var cutoffUtc = DateTime.UtcNow.AddMinutes(-3);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string dir in dirs)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
                continue;

            try
            {
                foreach (var path in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
                {
                    if (!seen.Add(path))
                        continue;

                    var fileName = Path.GetFileName(path);
                    if (!IsPartialDownloadFile(fileName))
                        continue;

                    try
                    {
                        var info = new FileInfo(path);
                        if (info.Exists && info.LastWriteTimeUtc >= cutoffUtc)
                        {
                            files.Add(new DownloadFileSnapshot(path, fileName, info.Length, info.LastWriteTimeUtc));
                        }
                    }
                    catch
                    {
                        // File might be locked transiently or removed.
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Warning(nameof(WindowsSmartShutdownProbe), $"Ошибка сканирования папки загрузок {dir}.", ex);
            }
        }

        return files;
    }

    public IReadOnlyList<SteamActiveDownload> ScanSteamDownloads()
    {
        var results = new List<SteamActiveDownload>();
        try
        {
            string? steamPath = ReadSteamInstallPath();
            if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
                return results;

            var libraryPaths = CollectSteamLibraryFolders(steamPath);
            foreach (string lib in libraryPaths)
            {
                string steamApps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(steamApps))
                    continue;

                foreach (string acfPath in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var parsed = ParseSteamAppManifest(File.ReadAllText(acfPath));
                        if (parsed is not null)
                            results.Add(parsed);
                    }
                    catch
                    {
                        // Ignore transient manifest write locks.
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(WindowsSmartShutdownProbe), "Ошибка чтения манифестов Steam.", ex);
        }

        return results;
    }

    public IReadOnlyList<ExplorerTransferInfo> ScanExplorerTransfers()
    {
        var results = new List<ExplorerTransferInfo>();
        var classBuf = new char[128];
        var titleBuf = new char[256];

        NativeWindowMethods.EnumWindows((hWnd, _) =>
        {
            if (!NativeWindowMethods.IsWindowVisible(hWnd))
                return true;

            int cLen = NativeWindowMethods.GetClassName(hWnd, classBuf, classBuf.Length);
            if (cLen <= 0)
                return true;

            string className = new string(classBuf, 0, cLen);
            if (!string.Equals(className, "OperationStatusWindow", StringComparison.OrdinalIgnoreCase))
                return true;

            int tLen = NativeWindowMethods.GetWindowText(hWnd, titleBuf, titleBuf.Length);
            string title = tLen > 0 ? new string(titleBuf, 0, tLen).Trim() : "Копирование файлов";
            results.Add(new ExplorerTransferInfo(hWnd, title, TryParseProgressPercent(title)));
            return true;
        }, nint.Zero);

        return results;
    }

    public TimeSpan GetUserIdleTime()
    {
        try
        {
            var info = new NativeSystemInfoMethods.LASTINPUTINFO
            {
                cbSize = (uint)Marshal.SizeOf<NativeSystemInfoMethods.LASTINPUTINFO>()
            };

            if (NativeSystemInfoMethods.GetLastInputInfo(ref info))
            {
                uint elapsedMs = unchecked(NativeSystemInfoMethods.GetTickCount() - info.dwTime);
                return TimeSpan.FromMilliseconds(elapsedMs);
            }
        }
        catch
        {
            // Fall back to assuming idle so automated shutdown is not broken.
        }

        return TimeSpan.FromMinutes(10);
    }

    public bool IsProcessRunning(int processId)
    {
        if (processId <= 0)
            return false;

        try
        {
            using var proc = Process.GetProcessById(processId);
            return !proc.HasExited;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Thread-independent system keep-awake via PowerCreateRequest/PowerSetRequest so calling
    /// from UI thread and releasing from ThreadPool timer never leaks a wake lock.
    /// </summary>
    public void SetSystemKeepAwake(bool keepAwake)
    {
        lock (_powerReqSync)
        {
            try
            {
                if (keepAwake)
                {
                    if (_powerRequestHandle is null || _powerRequestHandle.IsInvalid)
                    {
                        var ctx = new NativePowerMethods.REASON_CONTEXT
                        {
                            Version = NativePowerMethods.POWER_REQUEST_CONTEXT_VERSION,
                            Flags = NativePowerMethods.POWER_REQUEST_CONTEXT_SIMPLE_STRING,
                            SimpleReasonString = "Control Deck: waiting for downloads or rendering to finish"
                        };
                        _powerRequestHandle = NativePowerMethods.PowerCreateRequest(ref ctx);
                    }

                    if (!_powerRequestActive && _powerRequestHandle is not null && !_powerRequestHandle.IsInvalid)
                    {
                        _powerRequestActive = NativePowerMethods.PowerSetRequest(
                            _powerRequestHandle,
                            NativePowerMethods.POWER_REQUEST_TYPE.PowerRequestSystemRequired);
                    }
                }
                else
                {
                    if (_powerRequestActive && _powerRequestHandle is not null && !_powerRequestHandle.IsInvalid)
                    {
                        NativePowerMethods.PowerClearRequest(
                            _powerRequestHandle,
                            NativePowerMethods.POWER_REQUEST_TYPE.PowerRequestSystemRequired);
                    }
                    _powerRequestActive = false;
                    _powerRequestHandle?.Dispose();
                    _powerRequestHandle = null;
                }
            }
            catch (Exception ex)
            {
                _logger.Warning(nameof(WindowsSmartShutdownProbe), "Ошибка PowerSetRequest для умного выключения.", ex);
            }
        }
    }

    public static bool IsVirtualOrVpnAdapter(string name, string description)
    {
        foreach (string marker in VirtualAdapterMarkers)
        {
            if (name.Contains(marker, StringComparison.OrdinalIgnoreCase) ||
                description.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static double? TryParseProgressPercent(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;

        var m = ProgressPercentRegex().Match(title);
        if (!m.Success)
            return null;

        string num = m.Groups[1].Value.Replace(',', '.');
        return double.TryParse(num, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double val)
            ? Math.Clamp(val, 0.0, 100.0)
            : null;
    }

    /// <summary>
    /// Parses a Steam appmanifest_*.acf file and returns a SteamActiveDownload ONLY when the game is
    /// actively downloading, staging (unpacking), or committing (patching), and NOT paused or fully installed.
    /// </summary>
    public static SteamActiveDownload? ParseSteamAppManifest(string acfContent)
    {
        if (string.IsNullOrWhiteSpace(acfContent))
            return null;

        string? stateStr = ExtractAcfValue(acfContent, "StateFlags");
        if (!int.TryParse(stateStr, out int flags))
            return null;

        // StateFlags: 4 = FullyInstalled, 2048 = UpdatePaused, 1024 = UpdateRunning, 65536 = Staging, 131072 = Committing
        // Note: 512 (UpdateStarted) is intentionally excluded because Steam leaves it on scheduled/queued updates.
        const int FlagFullyInstalled = 4;
        const int FlagUpdatePaused = 2048;
        const int ActiveMask = 1024 | 65536 | 131072;

        if (flags == FlagFullyInstalled || (flags & FlagUpdatePaused) != 0 || (flags & ActiveMask) == 0)
            return null;

        string appId = ExtractAcfValue(acfContent, "appid") ?? "0";
        string name = ExtractAcfValue(acfContent, "name") ?? $"Steam App {appId}";
        long.TryParse(ExtractAcfValue(acfContent, "BytesDownloaded"), out long bytesDl);
        long.TryParse(ExtractAcfValue(acfContent, "BytesToDownload"), out long bytesToDl);
        long.TryParse(ExtractAcfValue(acfContent, "BytesStaged"), out long bytesStaged);
        long.TryParse(ExtractAcfValue(acfContent, "BytesToStage"), out long bytesToStage);

        return new SteamActiveDownload(appId, name, flags, bytesDl, bytesToDl, bytesStaged, bytesToStage);
    }

    private static string? ExtractAcfValue(string content, string key)
    {
        var m = Regex.Match(content, $"\"{Regex.Escape(key)}\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string? ReadSteamInstallPath()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            return key?.GetValue("SteamPath") as string;
        }
        catch
        {
            return null;
        }
    }

    private static List<string> CollectSteamLibraryFolders(string steamPath)
    {
        var dirs = new List<string> { steamPath.Replace('/', '\\') };
        string vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdfPath))
            return dirs;

        try
        {
            string text = File.ReadAllText(vdfPath);
            foreach (Match m in SteamPathRegex().Matches(text))
            {
                string p = m.Groups[1].Value.Replace(@"\\", @"\").Replace('/', '\\');
                if (Directory.Exists(p) && !dirs.Contains(p, StringComparer.OrdinalIgnoreCase))
                    dirs.Add(p);
            }
        }
        catch
        {
            // Fallback to main Steam folder only.
        }
        return dirs;
    }

    private static List<string> CollectDownloadDirectories()
    {
        var dirs = new List<string>();
        string primary = ResolveDownloadsDirectory();
        if (!string.IsNullOrEmpty(primary))
            dirs.Add(primary);

        // Also inspect Chromium browsers' custom download.default_directory (e.g., D:\Downloads).
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] prefFiles =
        [
            Path.Combine(localAppData, @"Google\Chrome\User Data\Default\Preferences"),
            Path.Combine(localAppData, @"Microsoft\Edge\User Data\Default\Preferences"),
            Path.Combine(localAppData, @"BraveSoftware\Brave-Browser\User Data\Default\Preferences"),
            Path.Combine(localAppData, @"Yandex\YandexBrowser\User Data\Default\Preferences")
        ];

        foreach (string pref in prefFiles)
        {
            try
            {
                if (!File.Exists(pref)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(pref));
                if (doc.RootElement.TryGetProperty("download", out var dl) &&
                    dl.TryGetProperty("default_directory", out var dirProp))
                {
                    string? customDir = dirProp.GetString();
                    if (!string.IsNullOrWhiteSpace(customDir) &&
                        Directory.Exists(customDir) &&
                        !dirs.Contains(customDir, StringComparer.OrdinalIgnoreCase))
                    {
                        dirs.Add(customDir);
                    }
                }
            }
            catch
            {
                // Ignore locked or malformed browser Preferences.
            }
        }

        return dirs;
    }

    private static bool IsPartialDownloadFile(string fileName)
    {
        foreach (var ext in PartialDownloadExtensions)
        {
            if (fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static string ResolveDownloadsDirectory()
    {
        nint ptr = 0;
        try
        {
            var folderId = NativeSystemInfoMethods.FolderIdDownloads;
            if (NativeSystemInfoMethods.SHGetKnownFolderPath(ref folderId, 0, 0, out ptr) == 0 && ptr != 0)
            {
                var known = Marshal.PtrToStringUni(ptr);
                if (!string.IsNullOrWhiteSpace(known))
                    return known;
            }
        }
        catch
        {
            // Fallback below.
        }
        finally
        {
            if (ptr != 0)
                Marshal.FreeCoTaskMem(ptr);
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    public void Dispose()
    {
        SetSystemKeepAwake(false);
    }

    [GeneratedRegex(@"(\d{1,3}(?:[.,]\d)?)\s*%")]
    private static partial Regex ProgressPercentRegex();

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex SteamPathRegex();
}
