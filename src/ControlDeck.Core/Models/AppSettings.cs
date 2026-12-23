namespace ControlDeck.Core.Models;

public enum AppThemePreference
{
    System = 0,
    Light = 1,
    Dark = 2
}

public enum BackdropPreference
{
    MicaBase = 0,
    MicaAlt = 1
}

public enum AppLanguagePreference
{
    System = 0,
    Russian = 1,
    English = 2
}

public sealed class HotkeyConfig
{
    public bool Win { get; set; } = true;
    public bool Alt { get; set; } = true;
    public bool Ctrl { get; set; }
    public bool Shift { get; set; }
    public string Key { get; set; } = "Q";

    public uint GetModifierFlags()
    {
        uint flags = 0;
        if (Alt) flags |= 0x0001;     // MOD_ALT
        if (Ctrl) flags |= 0x0002;    // MOD_CONTROL
        if (Shift) flags |= 0x0004;   // MOD_SHIFT
        if (Win) flags |= 0x0008;     // MOD_WIN
        return flags;
    }

    public uint GetVirtualKeyCode()
    {
        if (string.IsNullOrWhiteSpace(Key))
            return 0x51; // 'Q'

        var normalized = Key.Trim().ToUpperInvariant();
        if (normalized.Length == 1)
        {
            char c = normalized[0];
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                return c;
        }

        if (normalized.StartsWith('F') && int.TryParse(normalized[1..], out int fn) && fn is >= 1 and <= 12)
        {
            return (uint)(0x70 + fn - 1); // VK_F1..VK_F12
        }

        return normalized switch
        {
            "SPACE" => 0x20,
            "OEM3" or "`" or "~" => 0xC0,
            _ => 0x51
        };
    }

    public string FormatDisplay()
    {
        var parts = new List<string>(5);
        if (Win) parts.Add("Win");
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        parts.Add(string.IsNullOrWhiteSpace(Key) ? "Q" : Key.Trim().ToUpperInvariant());
        return string.Join(" + ", parts);
    }

    public HotkeyConfig Clone() => new()
    {
        Win = Win,
        Alt = Alt,
        Ctrl = Ctrl,
        Shift = Shift,
        Key = Key
    };
}

public sealed class AppSettings
{
    public const int CurrentOnboardingVersion = 2;

    public HotkeyConfig Hotkey { get; set; } = new();
    public bool HideOnEsc { get; set; } = true;
    public bool HideOnFocusLoss { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = true;
    public AppThemePreference Theme { get; set; } = AppThemePreference.System;
    public BackdropPreference Backdrop { get; set; } = BackdropPreference.MicaAlt;
    public AppLanguagePreference Language { get; set; } = AppLanguagePreference.System;
    public int SoftCloseTimeoutSeconds { get; set; } = 4;
    public PowerAction DefaultTimerAction { get; set; } = PowerAction.Shutdown;
    public bool StartWithWindows { get; set; } = true;
    public bool AutostartInitialized { get; set; }
    public bool OnboardingCompleted { get; set; }
    public int OnboardingVersion { get; set; }
    public bool LateNightSuggestionsEnabled { get; set; } = true;
    public int LateNightStartHour { get; set; } = 23;
    public bool GameOptimizationEnabled { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public string? SkippedUpdateVersion { get; set; }
    public DateTimeOffset? UpdateSnoozedUntilUtc { get; set; }
    public bool VpnSetupCompleted { get; set; }
    public string? SelectedVpnId { get; set; }
    public bool ShowMonitorMapOnSingleDisplay { get; set; }
    public uint? SavedLidAcAction { get; set; }
    public uint? SavedLidDcAction { get; set; }
    public List<string> WhitelistProcesses { get; set; } =
    [
        "chrome",
        "msedge",
        "firefox",
        "code",
        "devenv",
        "telegram",
        "discord"
    ];

    public static string NormalizeProcessName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return string.Empty;

        var trimmed = name.Trim();
        var fileName = Path.GetFileName(trimmed);
        if (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            fileName = fileName[..^4];
        }

        return fileName.Trim().ToLowerInvariant();
    }
}
