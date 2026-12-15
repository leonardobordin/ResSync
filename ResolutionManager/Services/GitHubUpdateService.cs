using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using ResolutionManager.Models;

namespace ResolutionManager.Services;

/// <summary>
/// Looks for new ResSync releases on GitHub and updates the app by downloading and running
/// the release's installer (<c>ResSync-Setup.exe</c>) — the same installer used for a first install.
/// </summary>
public sealed class GitHubUpdateService : IUpdateService
{
    private const string LatestReleaseUrl = "https://api.github.com/repos/leonardobordin/ResSync/releases/latest";
    private const string FallbackReleaseUrl = "https://github.com/leonardobordin/ResSync/releases/latest";
    private const string InstallerAssetName = "ResSync-Setup.exe";

    // Arguments of the silent update: progress window only, no questions, no reboot.
    // The installer closes a running ResSync (forcing it only if it will not exit) and starts the
    // new version when it finishes.
    private const string InstallerArguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /FORCECLOSEAPPLICATIONS";

    private static readonly HttpClient Http = CreateHttpClient(TimeSpan.FromSeconds(15), githubApi: true);
    private static readonly HttpClient DownloadHttp = CreateHttpClient(TimeSpan.FromMinutes(15), githubApi: false);

    public string CurrentVersion { get; } = ResolveCurrentVersion();

    public async Task<UpdateInfo> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        using var response = await Http.GetAsync(LatestReleaseUrl, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        JsonElement root = document.RootElement;
        string tagName = root.TryGetProperty("tag_name", out JsonElement tagElement)
            ? tagElement.GetString() ?? string.Empty
            : string.Empty;
        string releaseUrl = root.TryGetProperty("html_url", out JsonElement htmlElement)
            ? htmlElement.GetString() ?? FallbackReleaseUrl
            : FallbackReleaseUrl;

        string? installerUrl = ResolveAssetUrl(root, InstallerAssetName);
        string? installerShaUrl = ResolveAssetUrl(root, InstallerAssetName + ".sha256");
        string latestVersion = NormalizeVersionText(tagName);
        bool isUpdateAvailable = CompareVersions(latestVersion, CurrentVersion) > 0;

        return new UpdateInfo(
            CurrentVersion,
            latestVersion,
            tagName,
            releaseUrl,
            installerUrl,
            installerShaUrl,
            isUpdateAvailable);
    }

    public async Task<string> DownloadInstallerAsync(
        UpdateInfo update,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(update.InstallerUrl))
            throw new InvalidOperationException("A versão publicada não contém o instalador do ResSync.");

        string folder = Path.Combine(Path.GetTempPath(), "ResSync-Update");
        Directory.CreateDirectory(folder);

        string safeVersion = string.Concat(update.LatestVersion.Where(c => char.IsLetterOrDigit(c) || c == '.'));
        string installerPath = Path.Combine(folder, $"ResSync-Setup-{safeVersion}.exe");

        using (var response = await DownloadHttp
                   .GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                   .ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();

            long? total = response.Content.Headers.ContentLength;
            await using Stream source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var target = new FileStream(
                installerPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long received = 0;
            int lastPercent = -1;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;

                if (total is > 0)
                {
                    int percent = (int)(received * 100 / total.Value);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(percent);
                    }
                }
            }
        }

        await VerifyChecksumAsync(update, installerPath, cancellationToken).ConfigureAwait(false);
        return installerPath;
    }

    public bool LaunchInstaller(string installerPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = installerPath,
                Arguments = InstallerArguments,
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(installerPath) ?? string.Empty
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Exception("Could not start the ResSync installer", ex);
            return false;
        }
    }

    public static bool OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not open update URL: {ex.Message}");
            return false;
        }
    }

    private static async Task VerifyChecksumAsync(UpdateInfo update, string installerPath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(update.InstallerSha256Url))
        {
            AppLogger.Warn("The release has no installer checksum; skipping verification.");
            return;
        }

        string checksumFile = await DownloadHttp
            .GetStringAsync(update.InstallerSha256Url, cancellationToken)
            .ConfigureAwait(false);

        // Format: "<hash>  <file name>"
        string expected = checksumFile
            .Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? string.Empty;

        await using var stream = File.OpenRead(installerPath);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        string actual = Convert.ToHexString(hash);

        if (!actual.Equals(expected.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(installerPath);
            throw new InvalidDataException("O instalador baixado não confere com o checksum publicado (arquivo corrompido).");
        }
    }

    private static HttpClient CreateHttpClient(TimeSpan timeout, bool githubApi)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ResSync-Updater");
        if (githubApi)
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static string ResolveCurrentVersion()
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        string? informationalVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        return NormalizeVersionText(informationalVersion ?? assembly.GetName().Version?.ToString() ?? "0.0.0");
    }

    private static string? ResolveAssetUrl(JsonElement root, string assetName)
    {
        if (!root.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
            return null;

        foreach (JsonElement asset in assets.EnumerateArray())
        {
            string name = asset.TryGetProperty("name", out JsonElement nameElement)
                ? nameElement.GetString() ?? string.Empty
                : string.Empty;
            if (!name.Equals(assetName, StringComparison.OrdinalIgnoreCase))
                continue;

            return asset.TryGetProperty("browser_download_url", out JsonElement urlElement)
                ? urlElement.GetString()
                : null;
        }

        return null;
    }

    private static int CompareVersions(string left, string right)
    {
        int[] leftParts = ParseVersionParts(left);
        int[] rightParts = ParseVersionParts(right);
        int length = Math.Max(leftParts.Length, rightParts.Length);

        for (int i = 0; i < length; i++)
        {
            int leftValue = i < leftParts.Length ? leftParts[i] : 0;
            int rightValue = i < rightParts.Length ? rightParts[i] : 0;
            int comparison = leftValue.CompareTo(rightValue);
            if (comparison != 0)
                return comparison;
        }

        return 0;
    }

    private static int[] ParseVersionParts(string version)
        => NormalizeVersionText(version)
            .Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => int.TryParse(part, out int value) ? value : 0)
            .ToArray();

    private static string NormalizeVersionText(string version)
    {
        string text = version.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
            text = text[1..];

        int metadataIndex = text.IndexOf('+');
        if (metadataIndex >= 0)
            text = text[..metadataIndex];

        int suffixIndex = text.IndexOf('-');
        if (suffixIndex >= 0)
            text = text[..suffixIndex];

        return string.IsNullOrWhiteSpace(text) ? "0.0.0" : text;
    }
}
