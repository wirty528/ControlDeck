using System.Management;
using System.Runtime.InteropServices;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;
using Microsoft.Win32;

namespace ControlDeck.Core.Services;

public sealed class DisplayService : IDisplayService
{
    private const string NightLightRegistryPath =
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    private readonly AppLogger _logger;

    public DisplayService(AppLogger logger)
    {
        _logger = logger;
    }

    public DisplayBrightnessInfo GetBrightness()
    {
        // 1. Try WMI first (internal laptop panel).
        if (TryGetWmiBrightness(out int wmiLevel))
        {
            return new DisplayBrightnessInfo(
                IsSupported: true,
                Level: wmiLevel,
                SourceDescription: Loc.Pick("Встроенный экран (WMI / ACPI)", "Built-in display (WMI / ACPI)"),
                ControlledMonitorCount: 1,
                StatusMessage: null);
        }

        // 2. Fallback to DDC/CI physical monitors.
        if (TryGetDdcBrightness(out int ddcLevel, out int monitorCount))
        {
            string label = monitorCount == 1
                ? Loc.Pick("Внешний монитор (DDC/CI)", "External monitor (DDC/CI)")
                : Loc.Pick($"Внешние мониторы ({monitorCount}, DDC/CI)", $"External monitors ({monitorCount}, DDC/CI)");

            return new DisplayBrightnessInfo(
                IsSupported: true,
                Level: ddcLevel,
                SourceDescription: label,
                ControlledMonitorCount: monitorCount,
                StatusMessage: null);
        }

        return new DisplayBrightnessInfo(
            IsSupported: false,
            Level: 50,
            SourceDescription: Loc.Pick("Не поддерживается", "Not supported"),
            ControlledMonitorCount: 0,
            StatusMessage: Loc.Pick(
                "Регулировка яркости недоступна: дисплей не поддерживает WMI или DDC/CI.",
                "Brightness control unavailable: display does not support WMI or DDC/CI."));
    }

    public OperationResult SetBrightness(int level)
    {
        level = Math.Clamp(level, 0, 100);
        int updatedTargets = 0;

        if (TrySetWmiBrightness((byte)level))
            updatedTargets++;

        updatedTargets += TrySetDdcBrightness((uint)level);

        if (updatedTargets > 0)
            return OperationResult.Ok($"Яркость установлена: {level}%");

        return OperationResult.Fail("Монитор не поддерживает программную регулировку яркости (WMI/DDC-CI).");
    }

    public NightLightState GetNightLightState()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(NightLightRegistryPath, writable: false);
            if (key?.GetValue("Data") is byte[] data && data.Length >= 25)
            {
                return new NightLightState(true, NightLightPayload.IsEnabled(data), null);
            }

            return new NightLightState(true, false, "Состояние по умолчанию (ещё не активировался в Windows).");
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(DisplayService), "Не удалось прочитать состояние «Ночного света».", ex);
            return new NightLightState(false, false, $"Ночной свет недоступен: {ex.Message}");
        }
    }

    public OperationResult SetNightLight(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(NightLightRegistryPath, writable: true);
            if (key is null)
                return OperationResult.Fail("Не удалось открыть параметры «Ночного света» в реестре.");

            byte[] updated = key.GetValue("Data") is byte[] existing && existing.Length >= 25
                ? NightLightPayload.SetEnabled(existing, enabled)
                : NightLightPayload.CreateDefaultPayload(enabled);

            key.SetValue("Data", updated, RegistryValueKind.Binary);
            _logger.Info(nameof(DisplayService), $"Ночной свет переключён: {(enabled ? "Вкл" : "Выкл")}.");
            return OperationResult.Ok(enabled
                ? Loc.Pick("Ночной свет включён.", "Night light enabled.")
                : Loc.Pick("Ночной свет выключен.", "Night light disabled."));
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(DisplayService), "Ошибка переключения «Ночного света».", ex);
            return OperationResult.Fail($"Не удалось переключить Ночной свет: {ex.Message}", ex);
        }
    }

    private bool TryGetWmiBrightness(out int level)
    {
        level = 0;
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"\\.\root\WMI"),
                new ObjectQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness"));
            using var results = searcher.Get();

            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    if (obj["CurrentBrightness"] is byte b)
                    {
                        level = Math.Clamp((int)b, 0, 100);
                        return true;
                    }

                    if (obj["CurrentBrightness"] is not null &&
                        int.TryParse(obj["CurrentBrightness"].ToString(), out int parsed))
                    {
                        level = Math.Clamp(parsed, 0, 100);
                        return true;
                    }
                }
            }
        }
        catch (ManagementException)
        {
            // Expected on desktop PCs without an ACPI/WMI backlight driver.
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(DisplayService), "WMI WmiMonitorBrightness недоступен.", ex);
        }

        return false;
    }

    private bool TrySetWmiBrightness(byte level)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                new ManagementScope(@"\\.\root\WMI"),
                new ObjectQuery("SELECT * FROM WmiMonitorBrightnessMethods"));
            using var results = searcher.Get();

            bool applied = false;
            foreach (ManagementObject obj in results)
            {
                using (obj)
                {
                    obj.InvokeMethod("WmiSetBrightness", [1u, level]);
                    applied = true;
                }
            }

            return applied;
        }
        catch (ManagementException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(DisplayService), "Ошибка WmiSetBrightness.", ex);
            return false;
        }
    }

    private bool TryGetDdcBrightness(out int averageLevel, out int supportedCount)
    {
        int sum = 0;
        int count = 0;

        ForEachPhysicalMonitor(handle =>
        {
            if (NativeDisplayMethods.GetMonitorBrightness(handle, out uint min, out uint current, out uint max) &&
                max > min)
            {
                double normalized = (current - min) * 100.0 / (max - min);
                sum += Math.Clamp((int)Math.Round(normalized), 0, 100);
                count++;
            }
        });

        supportedCount = count;
        averageLevel = count > 0 ? sum / count : 50;
        return count > 0;
    }

    private int TrySetDdcBrightness(uint percent)
    {
        int updated = 0;

        ForEachPhysicalMonitor(handle =>
        {
            if (NativeDisplayMethods.GetMonitorBrightness(handle, out uint min, out _, out uint max) && max > min)
            {
                uint target = min + (uint)Math.Round((max - min) * (percent / 100.0));
                if (NativeDisplayMethods.SetMonitorBrightness(handle, target))
                    updated++;
            }
        });

        return updated;
    }

    private void ForEachPhysicalMonitor(Action<nint> action)
    {
        var monitors = new List<nint>();

        NativeDisplayMethods.EnumDisplayMonitors(
            0,
            0,
            (nint hMonitor, nint _, ref NativeWindowMethods.RECT _, nint _) =>
            {
                monitors.Add(hMonitor);
                return true;
            },
            0);

        foreach (var hMonitor in monitors)
        {
            if (!NativeDisplayMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
                continue;

            var physical = new NativeDisplayMethods.PHYSICAL_MONITOR[count];
            if (!NativeDisplayMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physical))
                continue;

            try
            {
                foreach (var pm in physical)
                {
                    if (pm.hPhysicalMonitor == 0)
                        continue;

                    try
                    {
                        action(pm.hPhysicalMonitor);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning(nameof(DisplayService), $"DDC/CI ошибка монитора «{pm.szPhysicalMonitorDescription}».", ex);
                    }
                }
            }
            finally
            {
                NativeDisplayMethods.DestroyPhysicalMonitors(count, physical);
            }
        }
    }
}
