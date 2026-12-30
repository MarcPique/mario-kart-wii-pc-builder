using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WiiCompiled.Launcher.Windows;

internal sealed record RetroRewindUpdateResult(
    bool Checked,
    bool Installed,
    bool RebuildRequired,
    string Status,
    string? InstalledVersion = null,
    string? AvailableVersion = null);

/// <summary>
/// Checks the official Retro Rewind incremental update feed once a week and applies
/// asset-only updates transactionally. A Code.pul change is never installed because
/// this PC build compiles that file into the native game executable.
/// </summary>
internal static class RetroRewindUpdater
{
    private const string VersionFeedUrl = "https://update.rwfc.net/RetroRewind/RetroRewindVersion.txt";
    private const string DeleteFeedUrl = "https://update.rwfc.net/RetroRewind/RetroRewindDelete.txt";
    private const string ApprovedZipHost = "cdn.update.rwfc.net";
    private const long MaximumFeedBytes = 1024 * 1024;
    private const long MaximumZipBytes = 1024L * 1024 * 1024;
    private const long MaximumExpandedBytes = 8L * 1024 * 1024 * 1024;
    private const int MaximumZipEntries = 100_000;

    private static readonly HttpClient Http = new(
        new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false
        })
    {
        Timeout = TimeSpan.FromMinutes(30)
    };

    private sealed class CheckState
    {
        public CheckState() { }
        public DateTimeOffset NextCheckUtc { get; set; }
        public string? PendingVersion { get; set; }
        public string? RebuildRequiredVersion { get; set; }
    }

    private readonly record struct RrVersion(int Major, int Minor, int Patch) : IComparable<RrVersion>
    {
        public int CompareTo(RrVersion other)
        {
            int value = Major.CompareTo(other.Major);
            if (value != 0) return value;
            value = Minor.CompareTo(other.Minor);
            return value != 0 ? value : Patch.CompareTo(other.Patch);
        }

        public static bool operator >(RrVersion left, RrVersion right) => left.CompareTo(right) > 0;
        public static bool operator <(RrVersion left, RrVersion right) => left.CompareTo(right) < 0;
        public static bool operator >=(RrVersion left, RrVersion right) => left.CompareTo(right) >= 0;
        public static bool operator <=(RrVersion left, RrVersion right) => left.CompareTo(right) <= 0;

        public override string ToString() => $"{Major}.{Minor}.{Patch}";

        public static bool TryParse(string? value, out RrVersion version)
        {
            version = default;
            if (string.IsNullOrWhiteSpace(value)) return false;
            var parts = value.Trim().Split('.');
            if (parts.Length != 3 ||
                !int.TryParse(parts[0], out int major) ||
                !int.TryParse(parts[1], out int minor) ||
                !int.TryParse(parts[2], out int patch) ||
                major < 0 || minor < 0 || patch < 0)
                return false;
            version = new RrVersion(major, minor, patch);
            return true;
        }
    }

    private sealed record Release(RrVersion Version, Uri DownloadUrl);
    private sealed record DeletedFile(RrVersion Version, string Path);
    private sealed class RebuildRequiredException(string message) : Exception(message)
    {
    }

    public static async Task<RetroRewindUpdateResult> CheckAndApplyAsync(
        string gameRoot,
        string retroContentRoot,
        string launcherStateDirectory,
        bool forceCheck = false,
        Action<string>? report = null,
        CancellationToken cancellationToken = default)
    {
        string fullGameRoot = Path.GetFullPath(gameRoot);
        string contentRoot = Path.GetFullPath(retroContentRoot);
        string versionPath = Path.Combine(contentRoot, "version.txt");
        string codePulPath = Path.Combine(contentRoot, "Binaries", "Code.pul");
        string statePath = GetStatePath(launcherStateDirectory, fullGameRoot);
        CheckState state = ReadState(statePath);
        string updateSignalPath = GetUpdateSignalPath(contentRoot);
        bool gameDetectedUpdate = File.Exists(updateSignalPath);

        RecoverInterruptedUpdate(contentRoot);
        if (!Directory.Exists(contentRoot) || !File.Exists(versionPath) || !File.Exists(codePulPath))
            return new(false, false, false, "Retro Rewind update check skipped: the content folder is incomplete.");
        RejectReparsePoint(contentRoot, "Retro Rewind content folder");

        if (!RrVersion.TryParse(ReadVersionFile(versionPath), out var installed))
            return new(false, false, false, "Retro Rewind update check skipped: the installed version is invalid.");

        if (RrVersion.TryParse(state.RebuildRequiredVersion, out var rebuildVersion))
        {
            if (installed >= rebuildVersion)
            {
                state.RebuildRequiredVersion = null;
                state.PendingVersion = null;
                TrySaveState(statePath, state, report);
                ClearUpdateSignal(updateSignalPath, report);
                gameDetectedUpdate = false;
            }
            else
            {
                ClearUpdateSignal(updateSignalPath, report);
                return new(false, false, true,
                    $"Retro Rewind {rebuildVersion} changes compiled code. Rebuild the game with a matching Retro Rewind version; the installed content was left unchanged.",
                    installed.ToString(), rebuildVersion.ToString());
            }
        }

        // A pending update needs only a local process check while the game is open.
        // Avoid repeatedly pinging the release feed during a long gaming session.
        if (!string.IsNullOrWhiteSpace(state.PendingVersion) && IsGameRunning())
        {
            state.NextCheckUtc = DateTimeOffset.UtcNow.AddMinutes(30);
            TrySaveState(statePath, state, report);
            ClearUpdateSignal(updateSignalPath, report);
            return new(false, false, false,
                $"Retro Rewind {state.PendingVersion} is waiting. The update will be installed after the game is closed while WiiCompiled Launcher is open.",
                installed.ToString(), state.PendingVersion);
        }

        if (state.NextCheckUtc > DateTimeOffset.UtcNow && state.PendingVersion is null &&
            !gameDetectedUpdate && !forceCheck)
        {
            if (RrVersion.TryParse(state.RebuildRequiredVersion, out rebuildVersion))
                return new(false, false, true,
                    $"Retro Rewind {rebuildVersion} is available, but this update changes Code.pul. A matching game rebuild is required; the installed content was left unchanged.",
                    installed.ToString(), rebuildVersion.ToString());
            return new(false, false, false, "The weekly Retro Rewind update check is not due yet.", installed.ToString());
        }

        string? candidateVersion = null;
        try
        {
            report?.Invoke("Checking the official Retro Rewind update feed...");
            string versionText = await GetSmallTextAsync(VersionFeedUrl, cancellationToken);
            List<Release> releases = ParseReleases(versionText)
                .Where(release => release.Version > installed)
                .OrderBy(release => release.Version)
                .ToList();

            // Retro Rewind can publish a release that only deletes obsolete content
            // files. Such a release has no ZIP line in RetroRewindVersion.txt, but
            // it is still a real content update in RetroRewindDelete.txt.
            string deleteText = await GetSmallTextAsync(DeleteFeedUrl, cancellationToken);
            List<DeletedFile> deletions = ParseDeletedFiles(deleteText)
                .Where(item => item.Version > installed)
                .OrderBy(item => item.Version)
                .ToList();

            var updateVersions = releases.Select(release => release.Version)
                .Concat(deletions.Select(item => item.Version))
                .Distinct()
                .OrderBy(version => version)
                .ToList();

            if (updateVersions.Count == 0)
            {
                state.NextCheckUtc = DateTimeOffset.UtcNow.AddDays(7);
                state.PendingVersion = null;
                state.RebuildRequiredVersion = null;
                TrySaveState(statePath, state, report);
                ClearUpdateSignal(updateSignalPath, report);
                return new(true, false, false, $"Retro Rewind is up to date ({installed}).", installed.ToString(), installed.ToString());
            }

            RrVersion latest = updateVersions[^1];
            candidateVersion = latest.ToString();

            if (IsGameRunning())
            {
                state.PendingVersion = latest.ToString();
                state.NextCheckUtc = DateTimeOffset.UtcNow.AddMinutes(30);
                TrySaveState(statePath, state, report);
                ClearUpdateSignal(updateSignalPath, report);
                return new(true, false, false,
                    $"Retro Rewind {latest} is available. The update is queued and will be installed after the game is closed while WiiCompiled Launcher is open.",
                    installed.ToString(), latest.ToString());
            }

            report?.Invoke($"Retro Rewind {latest} found. Downloading its incremental updates...");
            bool installedUpdate = await ApplyReleasesAsync(
                contentRoot, codePulPath, releases, deletions, latest, report, cancellationToken);

            if (!installedUpdate)
                return new(true, false, false, "No applicable Retro Rewind content updates were found.", installed.ToString(), latest.ToString());

            state.NextCheckUtc = DateTimeOffset.UtcNow.AddDays(7);
            state.PendingVersion = null;
            state.RebuildRequiredVersion = null;
            TrySaveState(statePath, state, report);
            ClearUpdateSignal(updateSignalPath, report);

            try
            {
                LegacyPortableVerifier.AcceptTrustedRetroRewindVersionUpdate(
                    launcherStateDirectory, fullGameRoot, contentRoot);
            }
            catch (Exception ex)
            {
                report?.Invoke("The update was installed, but the optional local file-check baseline could not be refreshed: " + ex.Message);
            }

            string updatedVersion = ReadVersionFile(versionPath);
            return new(true, true, false,
                $"Retro Rewind was updated successfully to {updatedVersion}. Your game and UserData were not rebuilt or replaced.",
                updatedVersion, latest.ToString());
        }
        catch (RebuildRequiredException ex)
        {
            state.RebuildRequiredVersion = candidateVersion ?? state.PendingVersion;
            if (state.RebuildRequiredVersion is null)
                state.RebuildRequiredVersion = installed.ToString();
            state.PendingVersion = null;
            state.NextCheckUtc = DateTimeOffset.UtcNow.AddDays(7);
            TrySaveState(statePath, state, report);
            ClearUpdateSignal(updateSignalPath, report);
            return new(true, false, true,
                ex.Message + " The existing Retro Rewind content was left untouched; rebuild the game with a matching Retro Rewind code version.",
                installed.ToString(), state.RebuildRequiredVersion);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            state.PendingVersion = null;
            state.NextCheckUtc = DateTimeOffset.UtcNow.AddDays(1);
            TrySaveState(statePath, state, report);
            ClearUpdateSignal(updateSignalPath, report);
            report?.Invoke("Retro Rewind update check failed safely: " + ex.Message);
            return new(true, false, false,
                "Retro Rewind could not be checked or updated. The installed files were left unchanged. The Launcher will retry tomorrow.",
                installed.ToString());
        }
    }

    private static void RecoverInterruptedUpdate(string contentRoot)
    {
        if (Directory.Exists(contentRoot)) return;
        string? parent = Path.GetDirectoryName(contentRoot);
        string name = Path.GetFileName(contentRoot);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent)) return;

        string? backup = Directory.EnumerateDirectories(parent, name + ".update-previous-*")
            .OrderByDescending(Directory.GetCreationTimeUtc)
            .FirstOrDefault();
        if (backup is null) return;
        if (!File.Exists(Path.Combine(backup, "version.txt")) ||
            !File.Exists(Path.Combine(backup, "Binaries", "Code.pul")))
            throw new InvalidDataException("An interrupted Retro Rewind update left the content folder missing, and its rollback copy is incomplete. No update was attempted.");

        // The original directory is moved aside only at the final publish step.
        // If it is missing, restore the newest rollback copy before doing anything else.
        Directory.Move(backup, contentRoot);
    }

    private static async Task<bool> ApplyReleasesAsync(
        string contentRoot,
        string codePulPath,
        IReadOnlyList<Release> releases,
        IReadOnlyList<DeletedFile> deletions,
        RrVersion latestVersion,
        Action<string>? report,
        CancellationToken cancellationToken)
    {
        string parent = Path.GetDirectoryName(contentRoot) ?? throw new IOException("Retro Rewind content folder has no parent directory.");
        string transactionRoot = contentRoot + ".update-work-" + Guid.NewGuid().ToString("N");
        string stageRoot = Path.Combine(transactionRoot, "RetroRewind6");
        string archiveRoot = Path.Combine(transactionRoot, "archives");
        string backupRoot = contentRoot + ".update-previous-" + Guid.NewGuid().ToString("N");
        bool originalMoved = false;
        bool stagePublished = false;

        try
        {
            Directory.CreateDirectory(transactionRoot);
            Directory.CreateDirectory(archiveRoot);
            long downloadedBytes = 0;
            var downloadedArchives = new List<(Release Release, string ArchivePath)>();
            for (int i = 0; i < releases.Count; i++)
            {
                var release = releases[i];
                string archivePath = Path.Combine(archiveRoot, $"{release.Version}-{i + 1:D3}.zip");
                report?.Invoke($"Downloading Retro Rewind update {release.Version} ({i + 1}/{releases.Count})...");
                downloadedBytes = checked(downloadedBytes + await DownloadZipAsync(release.DownloadUrl, archivePath, cancellationToken));
                downloadedArchives.Add((release, archivePath));
            }

            long existingBytes = GetDirectorySize(contentRoot);
            string driveName = Path.GetPathRoot(contentRoot) ?? parent;
            var drive = new DriveInfo(driveName);
            long requiredFree = checked(existingBytes + downloadedBytes + 256L * 1024 * 1024);
            if (drive.AvailableFreeSpace < requiredFree)
                throw new IOException($"Not enough free space for a safe update. Approximately {requiredFree / (1024 * 1024)} MiB is required.");

            report?.Invoke("Preparing a protected copy of the current Retro Rewind content...");
            CopyDirectorySafe(contentRoot, stageRoot);

            RrVersion installedVersionAtStageStart = RrVersion.TryParse(ReadVersionFile(Path.Combine(stageRoot, "version.txt")), out var stageInstalled)
                ? stageInstalled : throw new InvalidDataException("The staged Retro Rewind version file is invalid.");
            RrVersion[] versionSteps = releases.Select(release => release.Version)
                .Concat(deletions.Where(item => item.Version <= latestVersion).Select(item => item.Version))
                .Where(version => version > installedVersionAtStageStart)
                .Distinct()
                .OrderBy(version => version)
                .ToArray();

            foreach (var version in versionSteps)
            {
                var versionArchives = downloadedArchives.Where(item => item.Release.Version == version).ToList();
                for (int i = 0; i < versionArchives.Count; i++)
                {
                    report?.Invoke($"Applying Retro Rewind {version} assets ({i + 1}/{versionArchives.Count})...");
                    await ApplyArchiveAsync(versionArchives[i].ArchivePath, stageRoot, codePulPath, cancellationToken);
                }

                foreach (var deleted in deletions.Where(item => item.Version == version))
                    DeleteStagedFile(stageRoot, deleted.Path);

                File.WriteAllText(Path.Combine(stageRoot, "version.txt"), version + Environment.NewLine, new UTF8Encoding(false));
            }

            if (IsGameRunning())
                throw new IOException("The game started during the update. No files were replaced; close the game and retry.");

            report?.Invoke("Finishing the Retro Rewind update...");
            Directory.Move(contentRoot, backupRoot);
            originalMoved = true;
            try
            {
                Directory.Move(stageRoot, contentRoot);
                stagePublished = true;
            }
            catch
            {
                if (!Directory.Exists(contentRoot) && Directory.Exists(backupRoot))
                {
                    Directory.Move(backupRoot, contentRoot);
                    originalMoved = false;
                }
                throw;
            }

            try { Directory.Delete(backupRoot, recursive: true); }
            catch (Exception ex) { report?.Invoke("The update succeeded, but its temporary rollback copy could not be removed: " + ex.Message); }
            return true;
        }
        catch
        {
            if (originalMoved && !stagePublished && !Directory.Exists(contentRoot) && Directory.Exists(backupRoot))
                Directory.Move(backupRoot, contentRoot);
            throw;
        }
        finally
        {
            try { if (Directory.Exists(transactionRoot)) Directory.Delete(transactionRoot, recursive: true); }
            catch { /* Leave an orphaned staging directory rather than risk touching the installed folder. */ }
        }
    }

    private static async Task ApplyArchiveAsync(
        string archivePath,
        string stageRoot,
        string codePulPath,
        CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > MaximumZipEntries)
            throw new InvalidDataException("The Retro Rewind update archive has too many entries.");

        long expandedBytes = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            expandedBytes = checked(expandedBytes + entry.Length);
            if (expandedBytes > MaximumExpandedBytes)
                throw new InvalidDataException("The Retro Rewind update archive exceeds the safe expanded-size limit.");

            string relative = NormalizeArchivePath(entry.FullName);
            if (relative.Length == 0 || relative.Equals("RetroRewind6", StringComparison.OrdinalIgnoreCase)) continue;
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;

            RejectZipLink(entry);
            string contentRelative = relative["RetroRewind6/".Length..];
            if (contentRelative.Length == 0) continue;

            if (contentRelative.Equals("Binaries/Code.pul", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(codePulPath))
                    throw new RebuildRequiredException("This Retro Rewind update includes Code.pul, but the installed compiled-code source is missing.");
                await using var oldCode = new FileStream(codePulPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                await using var newCode = entry.Open();
                if (!await StreamsEqualAsync(oldCode, newCode, cancellationToken))
                    throw new RebuildRequiredException("A newer Retro Rewind release changes Code.pul. This changes compiled game code and cannot be safely patched into the running PC build.");
                continue;
            }

            string extension = Path.GetExtension(contentRelative);
            if (extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".pul", StringComparison.OrdinalIgnoreCase))
                throw new RebuildRequiredException("This Retro Rewind update contains a native executable or code payload. A matching PC game rebuild is required.");

            string target = SafeTarget(stageRoot, contentRelative);
            if (File.Exists(target) && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The update would overwrite a linked file: " + contentRelative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var source = entry.Open();
            await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 128, useAsync: true);
            await source.CopyToAsync(output, 1024 * 128, cancellationToken);
            if (output.Length != entry.Length)
                throw new InvalidDataException("A file in the Retro Rewind update was not fully extracted: " + contentRelative);
        }
    }

    private static void DeleteStagedFile(string stageRoot, string relativePath)
    {
        string normalized = NormalizeArchivePath(relativePath);
        if (normalized.Equals("RetroRewind6", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The update feed attempted to delete the entire RetroRewind6 folder.");
        string contentRelative = normalized["RetroRewind6/".Length..];
        if (contentRelative.Equals("Binaries/Code.pul", StringComparison.OrdinalIgnoreCase))
            throw new RebuildRequiredException("The Retro Rewind update deletes Code.pul. A matching PC game rebuild is required.");
        string target = SafeTarget(stageRoot, contentRelative);
        if (File.Exists(target))
        {
            if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("The update tried to delete a linked file: " + relativePath);
            File.Delete(target);
        }
    }

    private static string NormalizeArchivePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        string normalized = value.Replace('\\', '/').TrimStart('/');
        if (normalized.Contains('\0') || normalized.Contains(':'))
            throw new InvalidDataException("The Retro Rewind update contains an invalid path.");
        string[] segments = normalized.TrimEnd('/').Split('/');
        if (segments.Any(segment => segment.Length == 0 || segment is ".." or "."))
            throw new InvalidDataException("The Retro Rewind update contains an invalid or traversing path entry.");
        if (!normalized.StartsWith("RetroRewind6/", StringComparison.OrdinalIgnoreCase) &&
            !normalized.Equals("RetroRewind6", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Retro Rewind update contains a file outside RetroRewind6/.");
        return normalized;
    }

    private static string SafeTarget(string root, string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Contains(':') || relative.Contains('\0'))
            throw new InvalidDataException("The Retro Rewind update contains an unsafe destination path.");
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Retro Rewind update tried to write outside its staging folder.");
        return target;
    }

    private static void RejectZipLink(ZipArchiveEntry entry)
    {
        int unixType = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixType == 0xA000)
            throw new InvalidDataException("The Retro Rewind update contains a symbolic link.");
    }

    private static async Task<bool> StreamsEqualAsync(Stream first, Stream second, CancellationToken cancellationToken)
    {
        byte[] left = new byte[128 * 1024];
        byte[] right = new byte[left.Length];
        while (true)
        {
            int a = await first.ReadAsync(left, cancellationToken);
            int b = await second.ReadAsync(right, cancellationToken);
            if (a != b) return false;
            if (a == 0) return true;
            if (!left.AsSpan(0, a).SequenceEqual(right.AsSpan(0, b))) return false;
        }
    }

    private static async Task<string> GetSmallTextAsync(string url, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"Retro Rewind update feed returned HTTP {(int)response.StatusCode}.");
        if (response.Content.Headers.ContentLength is long length && length > MaximumFeedBytes)
            throw new InvalidDataException("Retro Rewind update feed is unexpectedly large.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        byte[] bytes = new byte[16 * 1024];
        while (true)
        {
            int read = await stream.ReadAsync(bytes, timeout.Token);
            if (read == 0) break;
            if (buffer.Length + read > MaximumFeedBytes)
                throw new InvalidDataException("Retro Rewind update feed exceeds the size limit.");
            buffer.Write(bytes, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.ToArray()).TrimStart('\uFEFF');
    }

    private static List<Release> ParseReleases(string text)
    {
        var result = new List<Release>();
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] columns = line.TrimEnd('\r').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length < 2 || !RrVersion.TryParse(columns[0], out var version)) continue;
            if (!Uri.TryCreate(columns[1], UriKind.Absolute, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps ||
                !uri.Host.Equals(ApprovedZipHost, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(uri.AbsolutePath) || uri.AbsolutePath.EndsWith('/'))
                throw new InvalidDataException("Retro Rewind published an update URL outside the approved HTTPS CDN.");
            result.Add(new Release(version, uri));
        }
        if (result.Count == 0)
            throw new InvalidDataException("Retro Rewind version feed did not contain any valid release entries.");
        return result.OrderBy(item => item.Version).ToList();
    }

    private static List<DeletedFile> ParseDeletedFiles(string text)
    {
        var result = new List<DeletedFile>();
        foreach (string line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] columns = line.TrimEnd('\r').Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length < 2 || !RrVersion.TryParse(columns[0], out var version)) continue;
            string deletePath = columns[1].Replace('\\', '/').TrimStart('/');
            if (!deletePath.StartsWith("RetroRewind6/", StringComparison.OrdinalIgnoreCase))
            {
                // The official feed can also list old update ZIPs that the original Wii
                // updater downloaded into its working directory. This desktop updater
                // keeps archives in a private staging folder and never writes those ZIPs
                // into the game root, so there is nothing to delete for those entries.
                if (deletePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    !deletePath.Contains('/') && !deletePath.Contains('\\') &&
                    !deletePath.Contains(':') && !deletePath.Contains("..", StringComparison.Ordinal))
                    continue;
                throw new InvalidDataException("Retro Rewind published a deletion outside RetroRewind6/ that is not a legacy update ZIP.");
            }
            _ = NormalizeArchivePath(deletePath);
            result.Add(new DeletedFile(version, deletePath));
        }
        return result;
    }

    private static async Task<long> DownloadZipAsync(Uri uri, string target, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"Retro Rewind update download returned HTTP {(int)response.StatusCode}.");
        if (response.Content.Headers.ContentLength is long length && (length <= 0 || length > MaximumZipBytes))
            throw new InvalidDataException("Retro Rewind update archive has an invalid or excessive size.");
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 256, useAsync: true);
        byte[] buffer = new byte[1024 * 256];
        long total = 0;
        while (true)
        {
            int read = await source.ReadAsync(buffer, cancellationToken);
            if (read == 0) break;
            total = checked(total + read);
            if (total > MaximumZipBytes)
                throw new InvalidDataException("Retro Rewind update download exceeded the size limit.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
        if (total == 0) throw new InvalidDataException("Retro Rewind update archive was empty.");
        return total;
    }

    private static string ReadVersionFile(string path) =>
        File.ReadLines(path).Select(line => line.Trim()).FirstOrDefault(line => line.Length != 0) ?? string.Empty;

    private static bool IsGameRunning()
    {
        string[] names = ["Mario Kart Wii", "RetroRewind", "WiiCompiled"];
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (names.Contains(process.ProcessName, StringComparer.OrdinalIgnoreCase)) return true;
            }
            catch { }
            finally { process.Dispose(); }
        }
        return false;
    }

    private static void CopyDirectorySafe(string source, string destination)
    {
        RejectReparsePoint(source, "Retro Rewind source folder");
        Directory.CreateDirectory(destination);
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.TopDirectoryOnly))
        {
            RejectReparsePoint(directory, "Retro Rewind directory");
            CopyDirectorySafe(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly))
        {
            RejectReparsePoint(file, "Retro Rewind file");
            string target = Path.Combine(destination, Path.GetFileName(file));
            File.Copy(file, target, overwrite: false);
        }
    }

    private static void RejectReparsePoint(string path, string description)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException(description + " cannot be a symbolic link or junction.");
    }

    private static long GetDirectorySize(string path)
    {
        RejectReparsePoint(path, "Retro Rewind content folder");
        long size = 0;
        foreach (string directory in Directory.EnumerateDirectories(path, "*", SearchOption.TopDirectoryOnly))
            size = checked(size + GetDirectorySize(directory));
        foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly))
        {
            RejectReparsePoint(file, "Retro Rewind file");
            size = checked(size + new FileInfo(file).Length);
        }
        return size;
    }

    private static string GetStatePath(string stateDirectory, string gameRoot)
    {
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(gameRoot.ToUpperInvariant())))[..16];
        return Path.Combine(stateDirectory, "retro-rewind-update-" + identity + ".json");
    }

    private static string GetUpdateSignalPath(string contentRoot) =>
        Path.Combine(Path.GetDirectoryName(contentRoot) ?? contentRoot, ".wiicomplied-retro-update-available");

    private static void ClearUpdateSignal(string path, Action<string>? report)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { report?.Invoke("The game update signal could not be cleared: " + ex.Message); }
    }

    private static CheckState ReadState(string path)
    {
        try { return JsonSerializer.Deserialize<CheckState>(File.ReadAllText(path)) ?? new CheckState(); }
        catch { return new CheckState(); }
    }

    private static void TrySaveState(string path, CheckState state, Action<string>? report)
    {
        string temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex)
        {
            report?.Invoke("The update state could not be saved. The next Launcher start may check again sooner: " + ex.Message);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch { }
        }
    }

}
