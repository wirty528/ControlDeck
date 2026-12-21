using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.Core.Services;

public sealed class UpdateService : IUpdateService
{
    public const string GitHubOwner = "wirty528";
    public const string GitHubRepo = "ControlDeck";
    private const string ReleasesApiUrl = $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/releases?per_page=8";

    private readonly ISettingsService _settingsService;
    private readonly IResourceOptimizationService _resourceOptimization;
    private readonly AppLogger _logger;
    private readonly HttpClient _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _sync = new();

    private ITimer? _backgroundTimer;
    private UpdateReleaseInfo? _availableUpdate;
    private DateTimeOffset _lastBackgroundCheckUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    public string CurrentVersion { get; }

    public UpdateReleaseInfo? AvailableUpdate
    {
        get
        {
            lock (_sync) { return _availableUpdate; }
        }
    }

    public event EventHandler<UpdateReleaseInfo>? UpdateAvailable;

    public UpdateService(
        ISettingsService settingsService,
        IResourceOptimizationService resourceOptimization,
        AppLogger logger,
        HttpClient? httpClient = null,
        TimeProvider? timeProvider = null,
        string? currentVersionOverride = null)
    {
        _settingsService = settingsService;
        _resourceOptimization = resourceOptimization;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        CurrentVersion = currentVersionOverride ?? ReadAssemblyVersion();

        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        if (_httpClient.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            _httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ControlDeck", "1.0"));
        }
        if (!_httpClient.DefaultRequestHeaders.Accept.Any(static a => a.MediaType == "application/vnd.github+json"))
        {
            _httpClient.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        }
    }

    public void StartBackgroundChecks()
    {
        lock (_sync)
        {
            if (_disposed || _backgroundTimer is not null)
                return;

            // Quiet initial check 18s after startup, then every 12 hours.
            _backgroundTimer = _timeProvider.CreateTimer(
                _ => _ = RunBackgroundCheckAsync(),
                null,
                TimeSpan.FromSeconds(18),
                TimeSpan.FromHours(12));
        }
    }

    private async Task RunBackgroundCheckAsync()
    {
        try
        {
            var settings = _settingsService.Current;
            if (!settings.AutoCheckUpdates || _resourceOptimization.IsEcoModeActive)
                return;

            var now = _timeProvider.GetUtcNow();
            if (settings.UpdateSnoozedUntilUtc is not null && now < settings.UpdateSnoozedUntilUtc.Value)
                return;

            if ((now - _lastBackgroundCheckUtc) < TimeSpan.FromHours(6))
                return;

            _lastBackgroundCheckUtc = now;
            await CheckForUpdatesAsync(manualCheck: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(UpdateService), "Фоновая проверка обновлений завершилась с ошибкой.", ex);
        }
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(
        bool manualCheck = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync(ReleasesApiUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string msg = Loc.Pick(
                    $"Не удалось проверить обновления (HTTP {(int)response.StatusCode}).",
                    $"Could not check for updates (HTTP {(int)response.StatusCode}).");
                return new UpdateCheckResult(false, CurrentVersion, null, msg, IsError: true);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            var latest = ParseLatestRelease(doc.RootElement);
            if (latest is null)
            {
                return new UpdateCheckResult(
                    false,
                    CurrentVersion,
                    null,
                    Loc.Pick("Опубликованных релизов на GitHub пока нет.", "No published releases found on GitHub yet."));
            }

            bool isNewer = CompareVersions(latest.VersionString, CurrentVersion) > 0;
            if (!isNewer)
            {
                lock (_sync) { _availableUpdate = null; }
                return new UpdateCheckResult(
                    false,
                    CurrentVersion,
                    latest,
                    Loc.Pick($"У вас последняя версия ({CurrentVersion}).", $"You're up to date ({CurrentVersion})."));
            }

            if (!manualCheck)
            {
                var settings = _settingsService.Current;
                if (string.Equals(settings.SkippedUpdateVersion, latest.TagName, StringComparison.OrdinalIgnoreCase))
                {
                    return new UpdateCheckResult(false, CurrentVersion, latest, string.Empty);
                }

                if (settings.UpdateSnoozedUntilUtc is not null && _timeProvider.GetUtcNow() < settings.UpdateSnoozedUntilUtc.Value)
                {
                    return new UpdateCheckResult(false, CurrentVersion, latest, string.Empty);
                }
            }

            lock (_sync)
            {
                _availableUpdate = latest;
            }

            _logger.Info(nameof(UpdateService), $"Найдено обновление: {latest.TagName} (текущая: {CurrentVersion}).");
            UpdateAvailable?.Invoke(this, latest);

            return new UpdateCheckResult(
                true,
                CurrentVersion,
                latest,
                Loc.Pick($"Доступно обновление {latest.TagName}!", $"Update {latest.TagName} is available!"));
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(false, CurrentVersion, null, Loc.Pick("Проверка отменена.", "Update check cancelled."));
        }
        catch (Exception ex)
        {
            _logger.Warning(nameof(UpdateService), "Ошибка проверки обновлений GitHub.", ex);
            return new UpdateCheckResult(
                false,
                CurrentVersion,
                null,
                Loc.Pick("Нет доступа к GitHub для проверки обновлений.", "Could not reach GitHub to check for updates."),
                IsError: true);
        }
    }

    public async Task<OperationResult> DownloadAndApplyUpdateAsync(
        UpdateReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(release.DownloadUrl))
        {
            return OperationResult.Fail(Loc.Pick(
                "В релизе не найден архив обновления (.zip).",
                "No downloadable .zip archive found in this release."));
        }

        try
        {
            string stagingRoot = Path.Combine(Path.GetTempPath(), "ControlDeck_OTA");
            string safeTag = string.Concat(release.TagName.Where(static c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_'));
            string zipPath = Path.Combine(stagingRoot, $"ControlDeck-{safeTag}.zip");
            string extractDir = Path.Combine(stagingRoot, $"extracted_{safeTag}");

            Directory.CreateDirectory(stagingRoot);
            if (Directory.Exists(extractDir))
                Directory.Delete(extractDir, recursive: true);

            _logger.Info(nameof(UpdateService), $"Скачивание обновления {release.TagName} из {release.DownloadUrl}");

            using (var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
            {
                dlClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ControlDeck", "1.0"));
                using var resp = await dlClient.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                resp.EnsureSuccessStatusCode();

                long totalBytes = resp.Content.Headers.ContentLength ?? release.AssetSizeBytes;
                await using var netStream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var fileStream = File.Create(zipPath);

                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    readTotal += read;
                    if (totalBytes > 0)
                    {
                        progress?.Report(Math.Clamp((readTotal * 100.0) / totalBytes, 0.0, 99.0));
                    }
                }
            }

            ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);
            progress?.Report(100.0);

            string expectedExe = Path.Combine(extractDir, "ControlDeck.App.exe");
            if (!File.Exists(expectedExe))
            {
                // Handle zip archives that contain a single nested folder.
                var nestedExe = Directory.EnumerateFiles(extractDir, "ControlDeck.App.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (nestedExe is null)
                {
                    return OperationResult.Fail(Loc.Pick(
                        "Архив обновления повреждён (не найден ControlDeck.App.exe).",
                        "Update archive is invalid (ControlDeck.App.exe not found)."));
                }
                extractDir = Path.GetDirectoryName(nestedExe)!;
            }

            string targetDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
            string targetExe = Path.Combine(targetDir, "ControlDeck.App.exe");
            string scriptPath = Path.Combine(stagingRoot, "apply_update.ps1");
            int currentPid = Environment.ProcessId;

            string psScript = $$"""
                $ErrorActionPreference = 'SilentlyContinue'
                $pidToWait = {{currentPid}}
                for ($i = 0; $i -lt 30; $i++) {
                    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }
                    Start-Sleep -Milliseconds 500
                }
                robocopy "{{extractDir}}" "{{targetDir}}" /E /IS /IT /R:4 /W:1 /NFL /NDL /NJH /NJS | Out-Null
                if (Test-Path "{{targetExe}}") {
                    Start-Process -FilePath "{{targetExe}}"
                }
                Start-Sleep -Seconds 2
                Remove-Item -Recurse -Force "{{stagingRoot}}"
                """;

            await File.WriteAllTextAsync(scriptPath, psScript, cancellationToken).ConfigureAwait(false);

            Process.Start(new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            });

            _logger.Info(nameof(UpdateService), $"Запущен скрипт установки обновления {release.TagName}, выполняется перезапуск.");
            return OperationResult.Ok(Loc.Pick(
                $"Обновление {release.TagName} загружено — приложение перезапускается…",
                $"Update {release.TagName} downloaded — restarting app…"));
        }
        catch (OperationCanceledException)
        {
            return OperationResult.Fail(Loc.Pick("Загрузка обновления отменена.", "Update download cancelled."));
        }
        catch (Exception ex)
        {
            _logger.Error(nameof(UpdateService), "Ошибка загрузки или установки обновления.", ex);
            return OperationResult.Fail(Loc.Pick(
                $"Не удалось установить обновление: {ex.Message}",
                $"Failed to install update: {ex.Message}"), ex);
        }
    }

    public void SnoozeUntilTomorrow()
    {
        var updated = _settingsService.Current;
        updated.UpdateSnoozedUntilUtc = _timeProvider.GetUtcNow().AddHours(24);
        _settingsService.Save(updated);
        lock (_sync) { _availableUpdate = null; }
        _logger.Info(nameof(UpdateService), "Напоминание об обновлении отложено на 24 часа.");
    }

    public void SkipVersion(string tagName)
    {
        var updated = _settingsService.Current;
        updated.SkippedUpdateVersion = tagName;
        updated.UpdateSnoozedUntilUtc = null;
        _settingsService.Save(updated);
        lock (_sync) { _availableUpdate = null; }
        _logger.Info(nameof(UpdateService), $"Версия {tagName} пропущена пользователем.");
    }

    public static UpdateReleaseInfo? ParseLatestRelease(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array)
            return null;

        UpdateReleaseInfo? best = null;
        foreach (var rel in root.EnumerateArray())
        {
            if (rel.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
                continue;

            string tag = rel.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(tag))
                continue;

            string name = rel.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? tag : tag;
            string body = rel.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? string.Empty : string.Empty;
            string htmlUrl = rel.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() ?? string.Empty : string.Empty;
            bool prerelease = rel.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean();

            string downloadUrl = string.Empty;
            long assetSize = 0;

            if (rel.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string assetName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? string.Empty : string.Empty;
                    if (!assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        continue;

                    downloadUrl = asset.TryGetProperty("browser_download_url", out var urlProp) ? urlProp.GetString() ?? string.Empty : string.Empty;
                    assetSize = asset.TryGetProperty("size", out var sizeProp) ? sizeProp.GetInt64() : 0;
                    if (assetName.Contains("win-x64", StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }

            var candidate = new UpdateReleaseInfo(
                tag,
                NormalizeVersionString(tag),
                name,
                body,
                downloadUrl,
                htmlUrl,
                assetSize,
                prerelease);

            if (best is null || CompareVersions(candidate.VersionString, best.VersionString) > 0)
            {
                best = candidate;
            }
        }

        return best;
    }

    public static string NormalizeVersionString(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "0.0.0";

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];

        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0)
            s = s[..plusIdx];

        return s.Trim();
    }

    /// <summary>
    /// SemVer comparison: returns > 0 if left > right, 0 if equal, < 0 if left < right.
    /// Stable releases rank higher than pre-releases of the same base version (e.g. 0.2.0 > 0.2.0-beta).
    /// </summary>
    public static int CompareVersions(string leftRaw, string rightRaw)
    {
        var (lCore, lPre) = SplitVersion(NormalizeVersionString(leftRaw));
        var (rCore, rPre) = SplitVersion(NormalizeVersionString(rightRaw));

        int coreCmp = lCore.CompareTo(rCore);
        if (coreCmp != 0)
            return coreCmp;

        bool lHasPre = !string.IsNullOrEmpty(lPre);
        bool rHasPre = !string.IsNullOrEmpty(rPre);

        if (!lHasPre && !rHasPre) return 0;
        if (!lHasPre && rHasPre) return 1;  // 1.0.0 > 1.0.0-beta
        if (lHasPre && !rHasPre) return -1; // 1.0.0-beta < 1.0.0

        return string.Compare(lPre, rPre, StringComparison.OrdinalIgnoreCase);
    }

    private static (Version Core, string Pre) SplitVersion(string normalized)
    {
        int dashIdx = normalized.IndexOf('-');
        string corePart = dashIdx >= 0 ? normalized[..dashIdx] : normalized;
        string prePart = dashIdx >= 0 ? normalized[(dashIdx + 1)..] : string.Empty;

        var nums = corePart.Split('.', StringSplitOptions.RemoveEmptyEntries);
        int major = nums.Length > 0 && int.TryParse(nums[0], out int m) ? m : 0;
        int minor = nums.Length > 1 && int.TryParse(nums[1], out int n) ? n : 0;
        int patch = nums.Length > 2 && int.TryParse(nums[2], out int p) ? p : 0;
        return (new Version(major, minor, patch), prePart);
    }

    private static string ReadAssemblyVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVer))
            return NormalizeVersionString(infoVer);

        var ver = asm.GetName().Version;
        return ver is not null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "0.2.0-beta";
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _backgroundTimer?.Dispose();
            _backgroundTimer = null;
        }
        _httpClient.Dispose();
    }
}
