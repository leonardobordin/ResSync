using ResolutionManager.Models;

namespace ResolutionManager.Services;

public interface IUpdateService
{
    string CurrentVersion { get; }
    Task<UpdateInfo> CheckForUpdatesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads the installer attached to a release into a temporary folder and verifies its
    /// SHA-256 checksum when the release publishes one. Returns the path of the installer.
    /// </summary>
    Task<string> DownloadInstallerAsync(
        UpdateInfo update,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts the downloaded installer in silent-update mode. The caller must exit the app right
    /// after a successful call so the installer can replace the files.
    /// </summary>
    bool LaunchInstaller(string installerPath);
}
