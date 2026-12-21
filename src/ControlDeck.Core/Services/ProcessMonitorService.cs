using System.Diagnostics;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class ProcessMonitorService : IProcessMonitorService
{
    private static readonly HashSet<string> CriticalSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "system",
        "idle",
        "registry",
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "lsaiso",
        "svchost",
        "dwm",
        "fontdrvhost",
        "sihost",
        "ctfmon",
        "taskhostw",
        "conhost",
        "wudfhost",
        "audiodg",
        "memory compression",
        "secure system",
        "msmpeng",
        "nissrv",
        "securityhealthservice",
        "spoolsv",
        "ntoskrnl",
        "controldeck.app"
    };

    private readonly AppLogger _logger;
    private readonly Lock _sampleLock = new();
    private Dictionary<int, (TimeSpan CpuTime, DateTime TimestampUtc)> _previousSamples = new();

    public ProcessMonitorService(AppLogger logger)
    {
        _logger = logger;
    }

    public bool IsProtectedProcess(int processId, string processName, out string? reason)
    {
        if (processId <= 4)
        {
            reason = "Системный процесс ядра Windows.";
            return true;
        }

        if (processId == Environment.ProcessId)
        {
            reason = "Текущий процесс Пульта управления.";
            return true;
        }

        var normalized = AppSettings.NormalizeProcessName(processName);
        if (CriticalSystemProcesses.Contains(normalized))
        {
            reason = "Критически важный системный процесс Windows.";
            return true;
        }

        reason = null;
        return false;
    }

    public async Task<IReadOnlyList<ProcessInfoEntry>> GetTopProcessesAsync(
        ProcessSortMode sortMode,
        int count = 10,
        CancellationToken cancellationToken = default)
    {
        count = Math.Clamp(count, 3, 40);

        bool needsWarmup;
        lock (_sampleLock)
        {
            needsWarmup = _previousSamples.Count == 0;
        }

        if (needsWarmup)
        {
            CaptureSnapshot(computeDeltas: false);
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        }

        var items = CaptureSnapshot(computeDeltas: true);

        return sortMode switch
        {
            ProcessSortMode.Cpu => items
                .OrderByDescending(static p => p.CpuPercent)
                .ThenByDescending(static p => p.MemoryMb)
                .Take(count)
                .ToList(),
            _ => items
                .OrderByDescending(static p => p.MemoryMb)
                .ThenByDescending(static p => p.CpuPercent)
                .Take(count)
                .ToList()
        };
    }

    public OperationResult TerminateProcess(int processId, string processName)
    {
        if (IsProtectedProcess(processId, processName, out var reason))
        {
            return OperationResult.Fail($"Завершение «{processName}» заблокировано: {reason}");
        }

        try
        {
            using var proc = Process.GetProcessById(processId);
            if (IsProtectedProcess(proc.Id, proc.ProcessName, out reason))
            {
                return OperationResult.Fail($"Завершение «{proc.ProcessName}» заблокировано: {reason}");
            }

            if (proc.SessionId == 0 && CriticalSystemProcesses.Contains(AppSettings.NormalizeProcessName(proc.ProcessName)))
            {
                return OperationResult.Fail($"Процесс «{proc.ProcessName}» относится к системной сессии 0.");
            }

            var actualName = proc.ProcessName;
            proc.Kill(entireProcessTree: true);
            _logger.Info(nameof(ProcessMonitorService), $"Завершён процесс {actualName} (PID {processId}).");
            return OperationResult.Ok($"Процесс «{actualName}» (PID {processId}) завершён.");
        }
        catch (ArgumentException)
        {
            return OperationResult.Ok($"Процесс «{processName}» уже завершён.");
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(ProcessMonitorService), $"Не удалось завершить процесс {processName} (PID {processId}).", ex);
            return OperationResult.Fail($"Не удалось завершить «{processName}»: {ex.Message}", ex);
        }
    }

    private List<ProcessInfoEntry> CaptureSnapshot(bool computeDeltas)
    {
        var nowUtc = DateTime.UtcNow;
        var cpuCount = Math.Max(1, Environment.ProcessorCount);
        var nextSamples = new Dictionary<int, (TimeSpan CpuTime, DateTime TimestampUtc)>(256);
        var entries = new List<ProcessInfoEntry>(256);

        Dictionary<int, (TimeSpan CpuTime, DateTime TimestampUtc)> prevSamples;
        lock (_sampleLock)
        {
            prevSamples = _previousSamples;
        }

        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(ProcessMonitorService), "Не удалось получить список процессов.", ex);
            return entries;
        }

        foreach (var proc in processes)
        {
            try
            {
                int pid = proc.Id;
                if (pid == 0)
                    continue;

                string name = proc.ProcessName;
                double memoryMb = proc.WorkingSet64 / (1024.0 * 1024.0);
                double cpuPercent = 0;

                try
                {
                    var totalCpu = proc.TotalProcessorTime;
                    nextSamples[pid] = (totalCpu, nowUtc);

                    if (computeDeltas && prevSamples.TryGetValue(pid, out var prev))
                    {
                        var elapsedMs = (nowUtc - prev.TimestampUtc).TotalMilliseconds;
                        if (elapsedMs > 50)
                        {
                            var cpuDeltaMs = (totalCpu - prev.CpuTime).TotalMilliseconds;
                            if (cpuDeltaMs > 0)
                            {
                                cpuPercent = Math.Clamp((cpuDeltaMs / (elapsedMs * cpuCount)) * 100.0, 0.0, 100.0);
                            }
                        }
                    }
                }
                catch
                {
                    // Protected/elevated processes deny TotalProcessorTime — keep memory info safely.
                }

                string? windowTitle = null;
                try
                {
                    if (!string.IsNullOrWhiteSpace(proc.MainWindowTitle))
                        windowTitle = proc.MainWindowTitle;
                }
                catch
                {
                    // Ignore inaccessible MainWindowTitle.
                }

                bool isProtected = IsProtectedProcess(pid, name, out var reason);
                if (!isProtected)
                {
                    try
                    {
                        if (proc.SessionId == 0)
                        {
                            isProtected = true;
                            reason = "Служба системной сессии Windows.";
                        }
                    }
                    catch
                    {
                        // Ignore SessionId access errors.
                    }
                }

                entries.Add(new ProcessInfoEntry(
                    pid,
                    name,
                    Math.Round(cpuPercent, 1),
                    Math.Round(memoryMb, 1),
                    isProtected,
                    reason,
                    windowTitle));
            }
            catch
            {
                // Process exited or denied access during enumeration.
            }
            finally
            {
                proc.Dispose();
            }
        }

        lock (_sampleLock)
        {
            _previousSamples = nextSamples;
        }

        return entries;
    }
}
