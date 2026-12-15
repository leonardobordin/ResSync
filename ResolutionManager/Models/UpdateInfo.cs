namespace ResolutionManager.Models;

public sealed record UpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    string TagName,
    string ReleaseUrl,
    string? InstallerUrl,
    string? InstallerSha256Url,
    bool IsUpdateAvailable);
