namespace ControlDeck.Core.Models;

public sealed record UpdateReleaseInfo(
    string TagName,
    string VersionString,
    string ReleaseTitle,
    string ReleaseNotes,
    string DownloadUrl,
    string HtmlUrl,
    long AssetSizeBytes,
    bool IsPrerelease);

public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    UpdateReleaseInfo? LatestRelease,
    string StatusMessage,
    bool IsError = false);
