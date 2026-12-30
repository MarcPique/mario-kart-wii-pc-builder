using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WiiCompiled.Launcher.Windows;

internal sealed record LegacyPortableVerificationResult(
    string GameRoot,
    string BaseStatus,
    string RetroStatus,
    bool StructureValid,
    bool HasChangedFiles,
    bool CanAcceptNewBaseline,
    string OverallStatus,
    string Summary,
    string BaseDetail,
    string RetroDetail,
    string Details,
    string? ContentVersion);

/// <summary>
/// Verifies the older split portable layout without adopting the newer managed-installer contract.
/// The SHA-256 file is a local first-seen baseline, not a publisher signature or a trusted upstream hash.
/// Only executable/runtime files and the core Retro Rewind code/version files are fingerprinted;
/// mutable caches and the full asset tree are deliberately excluded.
/// </summary>
internal static class LegacyPortableVerifier
{
    private const string PortableMarkerText = "Keep Mario Kart Wii.exe, GameData and UserData together.";
    private const string PortableDataMarkerText = "Mario Kart Wii PC portable data";
    private const string BaselineFilePrefix = "legacy-portable-baseline-";

    private static readonly string[] RequiredContentDirectories =
    [
        "Assets", "Binaries", "BT", "Character", "CT", "Ghosts",
        "Language", "strm", "Tracks", "UI", "xml"
    ];

    // These are the app-local runtime libraries listed in the user's installed RetroRewind folder.
    // The full MSVC support set is fingerprinted when present, but these core renderer/runtime files
    // are required for a structurally complete executable folder.
    private static readonly string[] RequiredRuntimeFiles =
    [
        "libunwind.dll", "libc++.dll", "dxil.dll", "dxcompiler.dll", "SDL3.dll",
        "webgpu_dawn.dll", "libzlib1.dll", "libpng16.dll", "vcruntime140.dll", "msvcp140.dll"
    ];

    private sealed class LocalBaseline
    {
        public int SchemaVersion { get; set; } = 2;
        public string GameRoot { get; set; } = string.Empty;
        public DateTimeOffset CapturedUtc { get; set; } = DateTimeOffset.UtcNow;
        public Dictionary<string, string> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static LegacyPortableVerificationResult Verify(
        string dataRoot,
        string installRoot,
        string? baseExecutable,
        string? retroExecutable,
        string? retroContentRoot,
        string launcherStateDirectory,
        bool acceptCurrentFilesAsBaseline = false)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        string fullDataRoot = SafeFullPath(dataRoot);
        string gameRoot = Directory.GetParent(fullDataRoot)?.FullName ?? fullDataRoot;
        string fullInstallRoot = SafeFullPath(installRoot);
        string expectedInstallRoot = Path.Combine(fullDataRoot, "Install");
        string expectedContentRoot = Path.Combine(fullDataRoot, "RetroRewind6");
        string portableMarker = Path.Combine(gameRoot, "portable.txt");
        string dataMarker = Path.Combine(fullDataRoot, "portable-data.txt");
        string userData = Path.Combine(gameRoot, "UserData");

        if (!Directory.Exists(gameRoot)) errors.Add("Portable game root is missing: " + gameRoot);
        if (!MarkerContains(portableMarker, PortableMarkerText))
            errors.Add("portable.txt is missing or does not contain the expected portable-root instruction.");
        if (!MarkerEquals(dataMarker, PortableDataMarkerText))
            errors.Add("GameData\\portable-data.txt is missing or has an unexpected marker value.");
        if (!SamePath(fullInstallRoot, expectedInstallRoot) || !Directory.Exists(expectedInstallRoot))
            errors.Add("GameData\\Install does not match the detected portable installation root.");
        if (!Directory.Exists(userData))
            warnings.Add("UserData is not present beside Mario Kart Wii.exe. The launcher did not create it.");

        string expectedBase = Path.Combine(gameRoot, "Mario Kart Wii.exe");
        if (!File.Exists(expectedBase) && File.Exists(Path.Combine(gameRoot, "WiiCompiled.exe")))
            expectedBase = Path.Combine(gameRoot, "WiiCompiled.exe");
        if (string.IsNullOrWhiteSpace(baseExecutable) || !File.Exists(baseExecutable))
            errors.Add("The Base Game executable is missing.");
        else if (!SamePath(baseExecutable!, expectedBase))
            errors.Add("The Base Game executable is not beside the portable root as expected.");
        else if (!TryReadPeArchitecture(baseExecutable, out var baseArchitecture) || baseArchitecture != "x64")
            errors.Add("The Base Game executable is not a valid Windows x64 PE executable.");

        string expectedRetroExecutable = Path.Combine(expectedInstallRoot, "RetroRewind", "RetroRewind.exe");
        if (string.IsNullOrWhiteSpace(retroExecutable) || !File.Exists(retroExecutable))
            errors.Add("GameData\\Install\\RetroRewind\\RetroRewind.exe is missing.");
        else if (!SamePath(retroExecutable!, expectedRetroExecutable))
            errors.Add("The Retro Rewind executable is outside the expected Install\\RetroRewind folder.");
        else if (!TryReadPeArchitecture(retroExecutable, out var retroArchitecture) || retroArchitecture != "x64")
            errors.Add("The Retro Rewind executable is not a valid Windows x64 PE executable.");

        string expectedRetroFolder = Path.Combine(expectedInstallRoot, "RetroRewind");
        if (Directory.Exists(expectedRetroFolder))
        {
            foreach (var file in RequiredRuntimeFiles)
            {
                if (!File.Exists(Path.Combine(expectedRetroFolder, file)))
                    errors.Add("Required Retro Rewind runtime file is missing: " + file);
            }
        }
        else
        {
            errors.Add("The Install\\RetroRewind runtime folder is missing.");
        }

        if (string.IsNullOrWhiteSpace(retroContentRoot) || !SamePath(retroContentRoot, expectedContentRoot))
            errors.Add("The RetroRewind6 content folder was not resolved to GameData\\RetroRewind6.");
        if (!Directory.Exists(expectedContentRoot))
            errors.Add("GameData\\RetroRewind6 is missing.");
        foreach (var directory in RequiredContentDirectories)
        {
            if (!Directory.Exists(Path.Combine(expectedContentRoot, directory)))
                errors.Add("RetroRewind6 content directory is missing: " + directory);
        }

        string codePul = Path.Combine(expectedContentRoot, "Binaries", "Code.pul");
        string versionFile = Path.Combine(expectedContentRoot, "version.txt");
        if (!HasContent(codePul)) errors.Add("RetroRewind6\\Binaries\\Code.pul is missing or empty.");
        if (!HasContent(versionFile)) errors.Add("RetroRewind6\\version.txt is missing or empty.");

        string? contentVersion = ReadContentVersion(versionFile);
        // Keep the Home cards focused on useful launch information. Executable metadata
        // and raw file fingerprints remain implementation details of the local verifier.
        string baseDetail = string.IsNullOrWhiteSpace(baseExecutable)
            ? "Base Game executable not found."
            : "Installed executable: " + Path.GetFileName(baseExecutable);
        string retroDetail = string.IsNullOrWhiteSpace(retroExecutable)
            ? "Retro Rewind executable not found."
            : "Retro Rewind runtime detected." +
              (contentVersion is null ? "" : Environment.NewLine + "Content version: " + contentVersion);

        if (errors.Count != 0)
        {
            var summary = "Portable structure verification failed: " + string.Join(" ", errors);
            if (warnings.Count != 0) summary += " Warnings: " + string.Join(" ", warnings);
            return new LegacyPortableVerificationResult(
                gameRoot, "failed", "failed", false, false, false,
                "Installation needs attention", summary, baseDetail, retroDetail,
                string.Join(" | ", errors.Concat(warnings)), contentVersion);
        }

        SortedDictionary<string, string> fingerprints;
        try
        {
            fingerprints = BuildFingerprint(gameRoot, baseExecutable!, expectedRetroFolder, codePul, versionFile);
        }
        catch (Exception ex)
        {
            var summary = "The installation was found, but its file checks could not be completed: " + ex.Message;
            return new LegacyPortableVerificationResult(
                gameRoot, "failed", "failed", false, false, false,
                "File check failed", summary, baseDetail, retroDetail, ex.ToString(), contentVersion);
        }

        // A single launcher can manage several legacy portable installations. Give each root
        // its own local baseline so switching games never compares one install against another.
        string baselinePath = GetBaselinePath(launcherStateDirectory, gameRoot);
        LocalBaseline? baseline = null;
        if (File.Exists(baselinePath))
        {
            try
            {
                baseline = JsonSerializer.Deserialize<LocalBaseline>(File.ReadAllText(baselinePath));
                if (baseline is null || baseline.SchemaVersion != 2 ||
                    string.IsNullOrWhiteSpace(baseline.GameRoot) || !SamePath(baseline.GameRoot, gameRoot) ||
                    baseline.Files is null || baseline.Files.Count == 0)
                    throw new InvalidDataException("The saved local file-check data is unsupported, mismatched, or empty.");
            }
            catch (Exception ex)
            {
                var summary = "The previous local check data could not be read and was left untouched: " + ex.Message;
                return new LegacyPortableVerificationResult(
                    gameRoot, "failed", "failed", false, false, false,
                    "Previous check unavailable", summary, baseDetail, retroDetail, ex.ToString(), contentVersion);
            }
        }

        if (baseline is null || acceptCurrentFilesAsBaseline)
        {
            try
            {
                WriteBaselineAtomically(baselinePath, new LocalBaseline
                {
                    GameRoot = gameRoot,
                    Files = new Dictionary<string, string>(fingerprints, StringComparer.OrdinalIgnoreCase)
                });
            }
            catch (Exception ex)
            {
                var baselineSaveFailureSummary = "The installation passed its structure checks, but the launcher could not save its local check data: " + ex.Message;
                return new LegacyPortableVerificationResult(
                    gameRoot, "failed", "failed", false, false, false,
                    "Check data unavailable", baselineSaveFailureSummary, baseDetail, retroDetail, ex.ToString(), contentVersion);
            }

            var accepted = acceptCurrentFilesAsBaseline;
            var summary = accepted
                ? "Updated files accepted. Future checks will use the current installation as their reference."
                : "The portable installation passed its structure and required-file checks. The launcher will watch key files for changes.";
            if (warnings.Count != 0) summary += " Warnings: " + string.Join(" ", warnings);
            var status = "baseline-created";
            return new LegacyPortableVerificationResult(
                gameRoot, status, status, true, false, false,
                accepted ? "Updated files accepted" : "Installation ready",
                summary, baseDetail, retroDetail,
                BuildDetails(gameRoot, baselinePath, fingerprints, warnings, accepted ? "baseline refreshed" : "baseline created"),
                contentVersion);
        }

        var changed = FindChangedFiles(baseline.Files, fingerprints);
        if (changed.Count == 0)
        {
            var summary = "The portable installation and its required files passed the latest check.";
            if (warnings.Count != 0) summary += " Warnings: " + string.Join(" ", warnings);
            return new LegacyPortableVerificationResult(
                gameRoot, "verified", "verified", true, false, false,
                "Installation verified", summary, baseDetail, retroDetail,
                BuildDetails(gameRoot, baselinePath, fingerprints, warnings, "baseline matched"), contentVersion);
        }

        bool baseChanged = changed.Any(key => key.Equals("Mario Kart Wii.exe", StringComparison.OrdinalIgnoreCase) ||
            key.Equals("WiiCompiled.exe", StringComparison.OrdinalIgnoreCase));
        bool retroChanged = changed.Any(key => !baseChanged ||
            (!key.Equals("Mario Kart Wii.exe", StringComparison.OrdinalIgnoreCase) &&
             !key.Equals("WiiCompiled.exe", StringComparison.OrdinalIgnoreCase)));
        if (baseChanged) baseDetail = "Base-game files have changed since the previous check.";
        if (retroChanged) retroDetail = "Retro Rewind files have changed since the previous check." +
            (contentVersion is null ? "" : Environment.NewLine + "Content version: " + contentVersion);

        var changedSummary = "Some installation files have changed since the previous check: " + string.Join(", ", changed.Take(12));
        if (changed.Count > 12) changedSummary += $" and {changed.Count - 12} more";
        changedSummary += ". This may be a legitimate update. If you made these changes intentionally, review them and select ACCEPT UPDATED FILES.";
        if (warnings.Count != 0) changedSummary += " Warnings: " + string.Join(" ", warnings);
        return new LegacyPortableVerificationResult(
            gameRoot,
            baseChanged ? "changed" : "verified",
            retroChanged ? "changed" : "verified",
            true,
            true,
            true,
            "Files changed since last check",
            changedSummary, baseDetail, retroDetail,
            BuildDetails(gameRoot, baselinePath, fingerprints, warnings, "files changed: " + string.Join(", ", changed)),
            contentVersion);
    }

    public static void AcceptTrustedRetroRewindVersionUpdate(
        string launcherStateDirectory, string gameRoot, string retroContentRoot)
    {
        string fullGameRoot = Path.GetFullPath(gameRoot);
        string fullVersionPath = Path.GetFullPath(Path.Combine(retroContentRoot, "version.txt"));
        string baselinePath = GetBaselinePath(launcherStateDirectory, fullGameRoot);
        if (!File.Exists(baselinePath)) return;

        var baseline = JsonSerializer.Deserialize<LocalBaseline>(File.ReadAllText(baselinePath));
        if (baseline is null || baseline.SchemaVersion != 2 ||
            string.IsNullOrWhiteSpace(baseline.GameRoot) || !SamePath(baseline.GameRoot, fullGameRoot) ||
            baseline.Files is null)
            throw new InvalidDataException("The existing local file-check data is invalid; it was not changed.");

        string relative = Path.GetRelativePath(fullGameRoot, fullVersionPath)
            .Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(relative) || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("The Retro Rewind version file is outside the selected game folder.");
        if (!baseline.Files.ContainsKey(relative)) return;

        AddFingerprint(baseline.Files, fullGameRoot, fullVersionPath);
        baseline.CapturedUtc = DateTimeOffset.UtcNow;
        WriteBaselineAtomically(baselinePath, baseline);
    }

    private static string SafeFullPath(string value)
    {
        try { return Path.GetFullPath(value); }
        catch { return value; }
    }

    private static bool SamePath(string first, string second) =>
        Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Equals(Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);

    private static string GetBaselinePath(string launcherStateDirectory, string gameRoot)
    {
        var normalizedRoot = Path.GetFullPath(gameRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var identity = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(normalizedRoot.ToUpperInvariant())));
        return Path.Combine(launcherStateDirectory, BaselineFilePrefix + identity + ".json");
    }

    private static bool MarkerContains(string path, string expected)
    {
        try { return File.Exists(path) && File.ReadAllText(path).Contains(expected, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private static bool MarkerEquals(string path, string expected)
    {
        try { return File.Exists(path) && File.ReadAllText(path).Trim().Equals(expected, StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private static bool HasContent(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length > 0; }
        catch { return false; }
    }

    private static bool TryReadPeArchitecture(string path, out string architecture)
    {
        architecture = "unknown";
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < 64) return false;
            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
            if (reader.ReadUInt16() != 0x5A4D) return false; // MZ
            stream.Position = 0x3C;
            var peOffset = reader.ReadInt32();
            if (peOffset < 0 || peOffset > stream.Length - 6) return false;
            stream.Position = peOffset;
            if (!reader.ReadBytes(4).SequenceEqual(new byte[] { (byte)'P', (byte)'E', 0, 0 })) return false;
            var machine = reader.ReadUInt16();
            architecture = machine switch
            {
                0x8664 => "x64",
                0x014c => "x86",
                0xAA64 => "ARM64",
                _ => $"unknown (0x{machine:X4})"
            };
            return true;
        }
        catch { return false; }
    }

    private static string? ReadContentVersion(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var value = File.ReadLines(path).Select(line => line.Trim()).FirstOrDefault(line => line.Length != 0);
            if (string.IsNullOrWhiteSpace(value)) return null;
            return value.Length > 160 ? value[..160] : value;
        }
        catch { return null; }
    }

    private static SortedDictionary<string, string> BuildFingerprint(
        string gameRoot, string baseExecutable, string retroFolder, string codePul, string versionFile)
    {
        var fingerprints = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        AddFingerprint(fingerprints, gameRoot, baseExecutable);
        foreach (var file in Directory.EnumerateFiles(retroFolder, "*", SearchOption.TopDirectoryOnly)
                     .Where(path => Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                                    Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase)))
            AddFingerprint(fingerprints, gameRoot, file);
        AddFingerprint(fingerprints, gameRoot, codePul);
        AddFingerprint(fingerprints, gameRoot, versionFile);
        return fingerprints;
    }

    private static void AddFingerprint(IDictionary<string, string> destination, string root, string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            1024 * 1024, FileOptions.SequentialScan);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        var relative = Path.GetRelativePath(root, path).Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        destination[relative] = hash;
    }

    private static List<string> FindChangedFiles(
        IReadOnlyDictionary<string, string> previous, IReadOnlyDictionary<string, string> current)
    {
        var changed = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in current)
        {
            if (!previous.TryGetValue(pair.Key, out var oldHash) ||
                !oldHash.Equals(pair.Value, StringComparison.OrdinalIgnoreCase))
                changed.Add(pair.Key);
        }
        foreach (var oldPath in previous.Keys)
        {
            if (!current.ContainsKey(oldPath)) changed.Add(oldPath);
        }
        return changed.ToList();
    }

    private static void WriteBaselineAtomically(string path, LocalBaseline value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static string BuildDetails(
        string gameRoot, string baselinePath, IReadOnlyDictionary<string, string> fingerprints,
        IEnumerable<string> warnings, string outcome)
    {
        var detail = $"root={gameRoot}; baseline={baselinePath}; files={fingerprints.Count}; outcome={outcome}";
        var warningList = warnings.ToArray();
        if (warningList.Length != 0) detail += "; warnings=" + string.Join(" | ", warningList);
        return detail;
    }
}
