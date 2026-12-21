using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Logging;

namespace ControlDeck.Core.Services;

public sealed record ProcessActivitySample(
    int ProcessId,
    string ProcessName,
    string? WindowTitle,
    TimeSpan TotalCpuTime,
    ulong WriteTransferBytes,
    ulong ReadTransferBytes,
    DateTime SampledAtUtc);

public sealed record DownloadFileSnapshot(
    string FullPath,
    string FileName,
    long LengthBytes,
    DateTime LastWriteUtc);

public interface ISmartShutdownProbe
{
    IReadOnlyDictionary<int, ProcessActivitySample> CaptureProcessSamples();
    ulong GetSystemNetworkBytesReceived();
    IReadOnlyList<DownloadFileSnapshot> ScanActiveDownloadFiles();
    bool IsProcessRunning(int processId);
    void SetSystemKeepAwake(bool keepAwake);
}

public sealed class WindowsSmartShutdownProbe : ISmartShutdownProbe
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
        ".bc!"
    ];

    private readonly AppLogger _logger;

    public WindowsSmartShutdownProbe(AppLogger logger)
    {
        _logger = logger;
    }

    public IReadOnlyDictionary<int, ProcessActivitySample> CaptureProcessSamples()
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
                    nowUtc);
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
                    nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                try
                {
                    var stats = nic.GetIPStatistics();
                    if (stats.BytesReceived > 0)
                        total += unchecked((ulong)stats.BytesReceived);
                }
                catch
                {
                    // Skip virtual adapters that don't expose IP stats.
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
        var downloadsDir = ResolveDownloadsDirectory();
        if (string.IsNullOrEmpty(downloadsDir) || !Directory.Exists(downloadsDir))
            return files;

        var cutoffUtc = DateTime.UtcNow.AddMinutes(-2);

        try
        {
            foreach (var path in Directory.EnumerateFiles(downloadsDir, "*", SearchOption.TopDirectoryOnly))
            {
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
            _logger.Warning(nameof(WindowsSmartShutdownProbe), "Ошибка сканирования папки Загрузки.", ex);
        }

        return files;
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

    public void SetSystemKeepAwake(bool keepAwake)
    {
        try
        {
            // Keep system awake without forcing the display on so the monitor can turn off while user sleeps.
            uint flags = keepAwake
                ? NativePowerMethods.ES_CONTINUOUS | NativePowerMethods.ES_SYSTEM_REQUIRED
                : NativePowerMethods.ES_CONTINUOUS;

            NativePowerMethods.SetThreadExecutionState(flags);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(WindowsSmartShutdownProbe), "Ошибка SetThreadExecutionState для умного выключения.", ex);
        }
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

    private static string ResolveDownloadsDirectory()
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
}
