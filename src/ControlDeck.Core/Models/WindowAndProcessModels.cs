namespace ControlDeck.Core.Models;

public sealed record WindowEntry(
    nint Handle,
    string Title,
    int ProcessId,
    string ProcessName,
    string ExecutablePath,
    bool IsWhitelisted);

public sealed record SoftCloseResult(
    int SentCount,
    int ClosedCount,
    int SkippedWhitelistedCount,
    IReadOnlyList<WindowEntry> HungWindows,
    IReadOnlyList<string> Errors);

public enum ProcessSortMode
{
    Cpu = 0,
    Memory = 1
}

public sealed record ProcessInfoEntry(
    int ProcessId,
    string Name,
    double CpuPercent,
    double MemoryMb,
    bool IsProtected,
    string? ProtectionReason,
    string? WindowTitle);
