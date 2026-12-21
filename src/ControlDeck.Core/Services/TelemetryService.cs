using System.Runtime.InteropServices;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class TelemetryService : ITelemetryService
{
    private readonly AppLogger _logger;
    private readonly Lock _sync = new();
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;
    private bool _hasCpuBaseline;

    public TelemetryService(AppLogger logger)
    {
        _logger = logger;
        InitializeCpuBaseline();
    }

    public TelemetrySnapshot GetSnapshot()
    {
        double cpuPercent = SampleCpuPercent();
        var (usedRamGb, totalRamGb, ramPercent) = SampleMemory();
        var (driveName, freeGb, totalGb, usedPercent) = SampleSystemDrive();

        return new TelemetrySnapshot(
            Math.Round(cpuPercent, 0),
            Math.Round(usedRamGb, 1),
            Math.Round(totalRamGb, 1),
            Math.Round(ramPercent, 0),
            Math.Round(freeGb, 1),
            Math.Round(totalGb, 1),
            Math.Round(usedPercent, 0),
            driveName);
    }

    private void InitializeCpuBaseline()
    {
        if (NativeSystemInfoMethods.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            lock (_sync)
            {
                _prevIdle = idle.ToUInt64();
                _prevKernel = kernel.ToUInt64();
                _prevUser = user.ToUInt64();
                _hasCpuBaseline = true;
            }
        }
    }

    private double SampleCpuPercent()
    {
        if (!NativeSystemInfoMethods.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            return 0;

        ulong idle = idleFt.ToUInt64();
        ulong kernel = kernelFt.ToUInt64();
        ulong user = userFt.ToUInt64();

        lock (_sync)
        {
            if (!_hasCpuBaseline)
            {
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
                _hasCpuBaseline = true;
                return 0;
            }

            ulong idleDiff = idle >= _prevIdle ? idle - _prevIdle : 0;
            ulong kernelDiff = kernel >= _prevKernel ? kernel - _prevKernel : 0;
            ulong userDiff = user >= _prevUser ? user - _prevUser : 0;

            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;

            ulong total = kernelDiff + userDiff;
            if (total == 0)
                return 0;

            // Note: kernelTime includes idleTime in Windows GetSystemTimes.
            ulong busy = total > idleDiff ? total - idleDiff : 0;
            return Math.Clamp((busy * 100.0) / total, 0.0, 100.0);
        }
    }

    private (double UsedGb, double TotalGb, double Percent) SampleMemory()
    {
        try
        {
            var status = new NativeSystemInfoMethods.MEMORYSTATUSEX
            {
                dwLength = (uint)Marshal.SizeOf<NativeSystemInfoMethods.MEMORYSTATUSEX>()
            };

            if (!NativeSystemInfoMethods.GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
                return (0, 0, 0);

            const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
            double totalGb = status.ullTotalPhys / bytesPerGb;
            double usedGb = (status.ullTotalPhys - status.ullAvailPhys) / bytesPerGb;
            double percent = status.dwMemoryLoad;
            return (usedGb, totalGb, percent);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(TelemetryService), "Ошибка чтения GlobalMemoryStatusEx.", ex);
            return (0, 0, 0);
        }
    }

    private (string DriveName, double FreeGb, double TotalGb, double UsedPercent) SampleSystemDrive()
    {
        try
        {
            string root = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var drive = new DriveInfo(root);
            if (!drive.IsReady || drive.TotalSize <= 0)
                return (root.TrimEnd('\\'), 0, 0, 0);

            const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
            double totalGb = drive.TotalSize / bytesPerGb;
            double freeGb = drive.AvailableFreeSpace / bytesPerGb;
            double usedPercent = Math.Clamp(((totalGb - freeGb) / totalGb) * 100.0, 0.0, 100.0);
            return (root.TrimEnd('\\'), freeGb, totalGb, usedPercent);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(TelemetryService), "Ошибка чтения состояния системного диска.", ex);
            return ("C:", 0, 0, 0);
        }
    }
}
