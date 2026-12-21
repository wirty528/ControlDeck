using System.Text.Json;
using System.Text.Json.Serialization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;
using Microsoft.Win32;

namespace ControlDeck.Core.Services;

public sealed class SettingsService : ISettingsService
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ControlDeck";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly AppLogger _logger;
    private readonly Lock _sync = new();
    private AppSettings _current;

    public string SettingsFilePath { get; }
    public AppSettings Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    public event EventHandler<AppSettings>? SettingsChanged;

    public SettingsService(AppLogger logger, string? customSettingsFilePath = null)
    {
        _logger = logger;
        SettingsFilePath = customSettingsFilePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "ControlDeck",
            "settings.json");

        _current = Load();
    }

    public AppSettings Load()
    {
        lock (_sync)
        {
            try
            {
                if (!File.Exists(SettingsFilePath))
                {
                    var defaults = CreateDefaultSettings();
                    _current = defaults;
                    TryPersistUnlocked(defaults);
                    return defaults;
                }

                var json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is null)
                {
                    _logger.Warning(nameof(SettingsService), "Файл настроек пуст, используются значения по умолчанию.");
                    _current = CreateDefaultSettings();
                    return _current;
                }

                SanitizeSettings(loaded);
                _current = loaded;
                return loaded;
            }
            catch (Exception ex)
            {
                _logger.Error(nameof(SettingsService), "Ошибка чтения settings.json, восстановлены значения по умолчанию.", ex);
                _current = CreateDefaultSettings();
                return _current;
            }
        }
    }

    public OperationResult Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        AppSettings snapshot;
        lock (_sync)
        {
            SanitizeSettings(settings);
            var persistResult = TryPersistUnlocked(settings);
            if (!persistResult.Success)
                return persistResult;

            _current = settings;
            snapshot = settings;
        }

        SettingsChanged?.Invoke(this, snapshot);
        return OperationResult.Ok("Настройки сохранены.");
    }

    public OperationResult AddToWhitelist(string processName)
    {
        var normalized = AppSettings.NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized))
            return OperationResult.Fail("Укажите корректное имя процесса (например, chrome или code.exe).");

        lock (_sync)
        {
            if (_current.WhitelistProcesses.Any(p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase)))
                return OperationResult.Ok($"Процесс «{normalized}» уже есть в списке исключений.");

            _current.WhitelistProcesses.Add(normalized);
            _current.WhitelistProcesses.Sort(StringComparer.OrdinalIgnoreCase);
            var res = TryPersistUnlocked(_current);
            if (!res.Success)
                return res;
        }

        SettingsChanged?.Invoke(this, Current);
        return OperationResult.Ok($"Добавлено в исключения: {normalized}");
    }

    public OperationResult RemoveFromWhitelist(string processName)
    {
        var normalized = AppSettings.NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized))
            return OperationResult.Fail("Имя процесса не указано.");

        lock (_sync)
        {
            int removed = _current.WhitelistProcesses.RemoveAll(
                p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase));

            if (removed == 0)
                return OperationResult.Ok("Процесс не найден в списке исключений.");

            var res = TryPersistUnlocked(_current);
            if (!res.Success)
                return res;
        }

        SettingsChanged?.Invoke(this, Current);
        return OperationResult.Ok($"Удалено из исключений: {normalized}");
    }

    public bool IsWhitelisted(string processName)
    {
        var normalized = AppSettings.NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized))
            return false;

        lock (_sync)
        {
            return _current.WhitelistProcesses.Any(
                p => string.Equals(p, normalized, StringComparison.OrdinalIgnoreCase));
        }
    }

    public OperationResult SetStartWithWindows(bool enabled, string executablePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true);
            if (key is null)
                return OperationResult.Fail("Не удалось открыть ветку автозагрузки реестра.");

            if (enabled)
            {
                if (string.IsNullOrWhiteSpace(executablePath))
                    return OperationResult.Fail("Не определён путь к исполняемому файлу.");

                key.SetValue(RunValueName, $"\"{executablePath}\" --tray");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }

            lock (_sync)
            {
                _current.StartWithWindows = enabled;
                TryPersistUnlocked(_current);
            }

            SettingsChanged?.Invoke(this, Current);
            return OperationResult.Ok(enabled ? "Автозагрузка включена." : "Автозагрузка отключена.");
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(SettingsService), "Ошибка настройки автозагрузки.", ex);
            return OperationResult.Fail($"Не удалось изменить автозагрузку: {ex.Message}", ex);
        }
    }

    private OperationResult TryPersistUnlocked(AppSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(settings, JsonOptions);
            var tempPath = SettingsFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, SettingsFilePath, overwrite: true);
            return OperationResult.Ok();
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(SettingsService), "Не удалось сохранить settings.json.", ex);
            return OperationResult.Fail($"Не удалось сохранить настройки: {ex.Message}", ex);
        }
    }

    private static AppSettings CreateDefaultSettings()
    {
        var defaults = new AppSettings();
        SanitizeSettings(defaults);
        return defaults;
    }

    private static void SanitizeSettings(AppSettings settings)
    {
        settings.Hotkey ??= new HotkeyConfig();
        if (string.IsNullOrWhiteSpace(settings.Hotkey.Key))
            settings.Hotkey.Key = "Q";

        settings.SoftCloseTimeoutSeconds = Math.Clamp(settings.SoftCloseTimeoutSeconds, 2, 15);
        settings.LateNightStartHour = Math.Clamp(settings.LateNightStartHour, 0, 23);
        settings.WhitelistProcesses ??= [];
        settings.WhitelistProcesses = settings.WhitelistProcesses
            .Select(AppSettings.NormalizeProcessName)
            .Where(static s => !string.IsNullOrEmpty(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static s => s, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
