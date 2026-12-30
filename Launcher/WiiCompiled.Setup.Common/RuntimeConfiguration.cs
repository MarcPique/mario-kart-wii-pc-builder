using System.Text;
using Tomlyn;
using Tomlyn.Parsing;
using Tomlyn.Syntax;

namespace WiiCompiled.Setup.Common;

public sealed record RuntimeConfigSnapshot(bool Existed, byte[] Contents);

/// <summary>
/// Reads and writes the runtime's <c>Config.toml</c>. Every entry point takes the file it operates on
/// since its location depends on the installation (portable <c>UserData</c> vs. per-user app data);
/// callers obtain it once via <see cref="ResolveConfigPath"/>. Shared by both installers - Linux
/// never creates a <see cref="PortableRoot.MarkerFileName"/> marker file, so
/// <see cref="ResolveConfigPath"/>/<see cref="FormatPathValue"/>'s portable-root lookups always miss
/// there and this degrades to the same plain per-user-app-data, always-absolute-path behavior a
/// non-portable Windows install already gets.
/// </summary>
public static class RuntimeConfiguration
{
    public const string ConfigFileName = "Config.toml";

    /// <summary>The per-user configuration an ordinary (non-portable) installation shares.</summary>
    public static string ApplicationDataConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WiiCompiled", ConfigFileName);

    /// <summary>
    /// The configuration file that governs <paramref name="installDirectory"/>. This mirrors
    /// <c>RuntimeConfigFile::ResolveConfigPath</c> in the runtime: portable roots win, everything
    /// else is per-user application data.
    /// </summary>
    public static string ResolveConfigPath(string? installDirectory)
    {
        if (!string.IsNullOrWhiteSpace(installDirectory) &&
            PortableRoot.TryFind(installDirectory) is { } portableRoot)
            return Path.Combine(PortableRoot.UserDataDirectory(portableRoot), ConfigFileName);
        return ApplicationDataConfigPath;
    }

    /// <summary>
    /// Resolves a legacy portable Config.toml only when its location is known. A recognized portable
    /// marker selects the runtime's canonical UserData path; without one, exactly one existing legacy
    /// candidate must be found. This never guesses a new location for an unmarked installation.
    /// </summary>
    public static bool TryResolveLegacyPortableConfigPath(
        string? installDirectory, out string configPath, out string? reason)
    {
        configPath = string.Empty;
        reason = null;
        if (string.IsNullOrWhiteSpace(installDirectory))
        {
            reason = "No installation directory is selected.";
            return false;
        }

        try
        {
            var fullInstall = Path.GetFullPath(installDirectory);
            if (PortableRoot.TryFind(fullInstall) is { } portableRoot)
            {
                // Use the same canonical directory helper as ResolveConfigPath. Its result is
                // the runtime's own portable UserData location, not an independently guessed path.
                var canonical = Path.GetFullPath(
                    Path.Combine(PortableRoot.UserDataDirectory(portableRoot), ConfigFileName));
                configPath = canonical;
                return true;
            }

            var candidates = new[]
            {
                Path.Combine(fullInstall, "UserData", ConfigFileName),
                Path.Combine(fullInstall, ConfigFileName),
                ApplicationDataConfigPath,
            };
            var existing = candidates
                .Where(File.Exists)
                .Select(candidate => Path.GetFullPath(candidate))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (existing.Length == 1)
            {
                configPath = existing[0];
                return true;
            }
            if (existing.Length > 1)
            {
                reason = "More than one possible legacy Config.toml exists. The launcher will not guess which one the runtime uses.";
                return false;
            }

            reason = "No portable marker or unique existing legacy Config.toml was found. The launcher will not create a configuration file at a guessed location.";
            return false;
        }
        catch (Exception ex)
        {
            reason = "The legacy configuration path could not be verified: " + ex.Message;
            return false;
        }
    }

    public static RuntimeConfigSnapshot Capture(string configPath) =>
        File.Exists(configPath)
            ? new RuntimeConfigSnapshot(true, File.ReadAllBytes(configPath))
            : new RuntimeConfigSnapshot(false, []);

    public static void Restore(string configPath, RuntimeConfigSnapshot snapshot)
    {
        if (snapshot.Existed)
            FileSystemUtilities.WriteAtomic(configPath, snapshot.Contents);
        else
            File.Delete(configPath);
    }

    public static void SetDvdRoot(string configPath, string dvdRoot) =>
        SetPath(configPath, "dvd_root", dvdRoot);

    /// <summary>
    /// Records the one canonical Retro Rewind installation Wheel Wizard owns. The runtime builds its
    /// asset overlay by scanning this directory live at launch, so an asset-only Retro Rewind update
    /// needs no backend work: the next launch simply reads the new files.
    /// </summary>
    public static void SetRetroRewindRoot(string configPath, string retroRewindRoot) =>
        SetPath(configPath, "retro_rewind_root", retroRewindRoot);

    /// <summary>The canonical Retro Rewind root, or null when no installation has recorded one.</summary>
    public static string? GetRetroRewindRoot(string configPath) =>
        GetResolvedPath(configPath, "retro_rewind_root");

    public static void RemoveRetroRewindRootIfOwned(string configPath, string retroRewindRoot) =>
        RemovePathIfOwned(configPath, "retro_rewind_root", retroRewindRoot);

    public static void RemoveDvdRootIfOwned(string configPath, string dvdRoot) =>
        RemovePathIfOwned(configPath, "dvd_root", dvdRoot);

    /// <summary>The stored string of a <c>[paths]</c> key, exactly as the file holds it.</summary>
    public static string? GetPath(string configPath, string key) =>
        TryLoad(configPath) is { } document && Find(document, ["paths"], key)?.Item.Value is StringValueSyntax value
            ? value.Value!
            : null;

    /// <summary>
    /// A <c>[paths]</c> value as the runtime will actually use it. The runtime resolves every relative
    /// <c>[paths]</c> value against the directory holding <c>Config.toml</c> (never the working
    /// directory), so the host must resolve it the same way before comparing or reading it.
    /// </summary>
    public static string? GetResolvedPath(string configPath, string key)
    {
        var stored = GetPath(configPath, key);
        return string.IsNullOrWhiteSpace(stored) ? null : ResolveAgainstConfig(configPath, stored);
    }

    public static string ConfigDirectory(string configPath) =>
        Path.GetDirectoryName(Path.GetFullPath(configPath))
        ?? throw new InvalidOperationException($"{configPath} has no containing directory.");

    public static string ResolveAgainstConfig(string configPath, string value) =>
        Path.GetFullPath(value, ConfigDirectory(configPath));

    /// <summary>Audio preferences shared by the launcher and runtime Config.toml.</summary>
    public sealed record AudioSettings(
        float MasterVolume = 1f,
        float MusicVolume = 1f,
        float SoundEffectsVolume = 1f,
        float UiVolume = 1f,
        float VoicesVolume = 1f,
        bool Muted = false,
        bool MixWorker = true,
        bool AttenuateMusicWhenMediaPlays = false);

    /// <summary>Reads only the audio section. A malformed existing TOML file is never treated as defaults.</summary>
    public static AudioSettings ReadAudioSettings(string configPath)
    {
        if (!File.Exists(configPath))
            return new AudioSettings();

        var document = TryLoad(configPath)
            ?? throw new InvalidDataException($"The runtime configuration is not valid TOML: {configPath}");

        return new AudioSettings(
            ReadAudioVolume(document, "volume", 1f),
            ReadAudioVolume(document, "music_volume", 1f),
            ReadAudioVolume(document, "sound_effects_volume", 1f),
            ReadAudioVolume(document, "ui_volume", 1f),
            ReadAudioVolume(document, "voices_volume", 1f),
            ReadAudioBoolean(document, "muted", false),
            ReadAudioBoolean(document, "mix_worker", true),
            ReadAudioBoolean(document, "attenuate_music_when_media_plays", false));
    }

    /// <summary>
    /// Saves the audio section as one validated, atomic TOML update. All unrelated sections,
    /// settings, and existing comments are retained. Invalid TOML is left untouched.
    /// </summary>
    public static bool TrySaveAudioSettings(string configPath, AudioSettings settings, out string? error)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(settings);
            ValidateAudioVolume(settings.MasterVolume, nameof(settings.MasterVolume));
            ValidateAudioVolume(settings.MusicVolume, nameof(settings.MusicVolume));
            ValidateAudioVolume(settings.SoundEffectsVolume, nameof(settings.SoundEffectsVolume));
            ValidateAudioVolume(settings.UiVolume, nameof(settings.UiVolume));
            ValidateAudioVolume(settings.VoicesVolume, nameof(settings.VoicesVolume));

            var document = File.Exists(configPath)
                ? Parse(File.ReadAllText(configPath))
                : Parse(DefaultConfig);

            SetAudioValue(document, "volume", FormatAudioVolume(settings.MasterVolume));
            SetAudioValue(document, "music_volume", FormatAudioVolume(settings.MusicVolume));
            SetAudioValue(document, "sound_effects_volume", FormatAudioVolume(settings.SoundEffectsVolume));
            SetAudioValue(document, "ui_volume", FormatAudioVolume(settings.UiVolume));
            SetAudioValue(document, "voices_volume", FormatAudioVolume(settings.VoicesVolume));
            SetAudioValue(document, "muted", settings.Muted ? "true" : "false");
            SetAudioValue(document, "mix_worker", settings.MixWorker ? "true" : "false");
            SetAudioValue(document, "attenuate_music_when_media_plays",
                settings.AttenuateMusicWhenMediaPlays ? "true" : "false");

            Save(configPath, document);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static float ReadAudioVolume(DocumentSyntax document, string key, float fallback)
    {
        var raw = ReadScalarRawValue(document, "audio", key);
        return float.TryParse(raw, System.Globalization.NumberStyles.Float,
                   System.Globalization.CultureInfo.InvariantCulture, out var value)
               && float.IsFinite(value) && value >= 0f && value <= 1f
            ? value
            : fallback;
    }

    private static bool ReadAudioBoolean(DocumentSyntax document, string key, bool fallback)
    {
        var raw = ReadScalarRawValue(document, "audio", key);
        return bool.TryParse(raw, out var value) ? value : fallback;
    }

    private static void ValidateAudioVolume(float value, string name)
    {
        if (!float.IsFinite(value) || value < 0f || value > 1f)
            throw new ArgumentOutOfRangeException(name, "Audio volume must be between 0 and 1.");
    }

    private static string FormatAudioVolume(float value) =>
        value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Parses one scalar using Tomlyn, then detaches it from the temporary key/value node before
    /// inserting it into the destination document. Tomlyn syntax nodes may have only one parent.
    /// </summary>
    private static ValueSyntax ParseDetachedValue(string rawValue)
    {
        var temporaryKeyValue = Parse("value = " + rawValue + "\n").KeyValues.First();
        var parsedValue = temporaryKeyValue.Value
            ?? throw new InvalidDataException("Tomlyn did not produce a value for the setting.");
        temporaryKeyValue.Value = null;
        if (parsedValue.Parent is not null)
            throw new InvalidOperationException("The parsed TOML value could not be detached from its temporary parent.");
        return parsedValue;
    }

    private static void SetAudioValue(DocumentSyntax document, string key, string rawValue)
    {
        // Parse the scalar through Tomlyn instead of constructing syntax nodes by hand.
        var parsedValue = ParseDetachedValue(rawValue);
        if (Find(document, ["audio"], key) is { } existing)
        {
            LastToken(parsedValue).TrailingTrivia = LastToken(existing.Item.Value!).TrailingTrivia;
            existing.Item.Value = parsedValue;
        }
        else
        {
            Append(document, ["audio"], new KeyValueSyntax(key, parsedValue));
        }
    }

    /// <summary>Graphics preferences supported by the Windows runtime.</summary>
    public sealed record GraphicsSettings(
        string DisplayMode = "windowed",
        string GraphicsApi = "auto",
        string AspectRatio = "auto",
        float ResolutionMultiplier = 1f,
        uint FrameInterpolationFps = 0,
        bool ForceAspect169 = false,
        bool Vsync = false,
        bool ShowFps = true,
        bool SkipUnreadyPipelines = true,
        bool DisableCopyFilter = true,
        bool DisableBloom = false,
        bool GxWorker = true,
        bool TextureReplacements = false,
        bool TextureDumps = false);

    /// <summary>Game-language and Retro Rewind preferences.</summary>
    public sealed record GameplaySettings(
        string Language = "en",
        uint MyStuffMode = 0,
        bool SeparateRetroSave = false);

    /// <summary>Persistent controller and Wii Remote preferences. Live device assignment remains in-game.</summary>
    public sealed record ControllerSettings(
        bool Rumble = true,
        bool WiiRemotes = false,
        bool WiiAutoPair = true,
        bool WiiSensorBarAbove = false,
        int WiiIrSensitivity = 3,
        int WiiSpeakerVolume = 0x59,
        bool WiiRumble = true);

    /// <summary>Network and Discord presence preferences.</summary>
    public sealed record ConnectivitySettings(
        bool NetworkEnabled = true,
        bool DiscordPresenceEnabled = true);

    private static readonly string[] SupportedAspectRatios =
    [
        "auto", "4:3", "5:4", "3:2", "16:10", "16:9", "1.85:1", "2:1",
        "21:9", "43:18", "64:27", "32:10", "32:9", "48:9", "1:1", "9:16"
    ];

    private static readonly string[] SupportedLanguages =
    [
        "es", "en", "fr", "de", "it", "nl", "cs", "fi", "ru", "tr",
        "es-419", "ca", "gl", "eu", "and_ES"
    ];

    private static DocumentSyntax ReadSettingsDocument(string configPath) =>
        File.Exists(configPath) ? Parse(File.ReadAllText(configPath)) : Parse(DefaultConfig);

    private static string? ReadScalarRawValue(DocumentSyntax document, string section, string key)
    {
        var value = Find(document, [section], key)?.Item.Value;
        if (value is null) return null;
        return value is BooleanValueSyntax or IntegerValueSyntax or FloatValueSyntax
            ? LastToken(value).Text?.Trim()
            : null;
    }

    private static string ReadStringSetting(DocumentSyntax document, string section, string key, string fallback) =>
        Find(document, [section], key)?.Item.Value is StringValueSyntax value
            ? value.Value ?? fallback
            : fallback;

    private static bool ReadBooleanSetting(DocumentSyntax document, string section, string key, bool fallback)
    {
        var raw = ReadScalarRawValue(document, section, key);
        return bool.TryParse(raw, out var value) ? value : fallback;
    }

    private static uint ReadUnsignedSetting(DocumentSyntax document, string section, string key, uint fallback)
    {
        var raw = ReadScalarRawValue(document, section, key);
        if (string.IsNullOrEmpty(raw)) return fallback;
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(raw[2..], System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var hex) ? hex : fallback;
        return uint.TryParse(raw, System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;
    }

    private static float ReadFloatSetting(DocumentSyntax document, string section, string key, float fallback)
    {
        var raw = ReadScalarRawValue(document, section, key);
        return float.TryParse(raw, System.Globalization.NumberStyles.Float,
                   System.Globalization.CultureInfo.InvariantCulture, out var value) && float.IsFinite(value)
            ? value : fallback;
    }

    public static GraphicsSettings ReadGraphicsSettings(string configPath)
    {
        var document = ReadSettingsDocument(configPath);
        var displayMode = ReadStringSetting(document, "video", "display_mode", "windowed");
        if (displayMode is not ("windowed" or "borderless" or "exclusive")) displayMode = "windowed";
        var graphicsApi = ReadStringSetting(document, "video", "graphics_api", "auto");
        if (graphicsApi is not ("auto" or "d3d12" or "vulkan")) graphicsApi = "auto";
        var aspectRatio = ReadStringSetting(document, "video", "aspect_ratio", "auto");
        if (!SupportedAspectRatios.Contains(aspectRatio, StringComparer.Ordinal)) aspectRatio = "auto";
        var resolution = ReadFloatSetting(document, "video", "resolution_multiplier", 1f);
        if (resolution is not (0f or 1f or 1.5f or 2f or 3f or 4f or 6f or 8f)) resolution = 1f;
        var interpolation = ReadUnsignedSetting(document, "video", "frame_interpolation_fps", 0);
        if (interpolation is not (0 or 120 or 180 or 240)) interpolation = 0;
        if (interpolation == 240) interpolation = 180;
        var postProcessing = ReadUnsignedSetting(document, "video", "disabled_post_processing_paths", 0);

        return new GraphicsSettings(
            displayMode,
            graphicsApi,
            aspectRatio,
            resolution,
            interpolation,
            ReadBooleanSetting(document, "video", "force_16_9", false),
            ReadBooleanSetting(document, "video", "vsync", false),
            ReadBooleanSetting(document, "video", "show_fps", true),
            ReadBooleanSetting(document, "video", "skip_unready_pipelines", true),
            ReadBooleanSetting(document, "video", "disable_copy_filter", true),
            (postProcessing & 0x10u) != 0,
            ReadBooleanSetting(document, "video", "gx_worker", true),
            ReadBooleanSetting(document, "video", "texture_replacements", false),
            ReadBooleanSetting(document, "video", "texture_dumps", false));
    }

    public static bool TrySaveGraphicsSettings(string configPath, GraphicsSettings settings, out string? error)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (settings.DisplayMode is not ("windowed" or "borderless" or "exclusive"))
                throw new ArgumentOutOfRangeException(nameof(settings.DisplayMode));
            if (settings.GraphicsApi is not ("auto" or "d3d12" or "vulkan"))
                throw new ArgumentOutOfRangeException(nameof(settings.GraphicsApi));
            if (!SupportedAspectRatios.Contains(settings.AspectRatio, StringComparer.Ordinal))
                throw new ArgumentOutOfRangeException(nameof(settings.AspectRatio));
            if (settings.ResolutionMultiplier is not (0f or 1f or 1.5f or 2f or 3f or 4f or 6f or 8f))
                throw new ArgumentOutOfRangeException(nameof(settings.ResolutionMultiplier));
            if (settings.FrameInterpolationFps is not (0 or 120 or 180))
                throw new ArgumentOutOfRangeException(nameof(settings.FrameInterpolationFps));

            var document = ReadSettingsDocument(configPath);
            SetConfigValue(document, "video", "display_mode", TomlString(settings.DisplayMode));
            SetConfigValue(document, "video", "graphics_api", TomlString(settings.GraphicsApi));
            SetConfigValue(document, "video", "aspect_ratio", TomlString(settings.AspectRatio));
            SetConfigValue(document, "video", "widescreen", settings.AspectRatio == "4:3" ? "false" : "true");
            SetConfigValue(document, "video", "resolution_multiplier", settings.ResolutionMultiplier.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
            SetConfigValue(document, "video", "frame_interpolation_fps", settings.FrameInterpolationFps.ToString(System.Globalization.CultureInfo.InvariantCulture));
            SetConfigValue(document, "video", "force_16_9", settings.ForceAspect169 ? "true" : "false");
            SetConfigValue(document, "video", "vsync", settings.Vsync ? "true" : "false");
            SetConfigValue(document, "video", "show_fps", settings.ShowFps ? "true" : "false");
            SetConfigValue(document, "video", "skip_unready_pipelines", settings.SkipUnreadyPipelines ? "true" : "false");
            SetConfigValue(document, "video", "disable_copy_filter", settings.DisableCopyFilter ? "true" : "false");
            SetConfigValue(document, "video", "disabled_post_processing_paths", settings.DisableBloom ? "0x10" : "0");
            SetConfigValue(document, "video", "gx_worker", settings.GxWorker ? "true" : "false");
            SetConfigValue(document, "video", "texture_replacements", settings.TextureReplacements ? "true" : "false");
            SetConfigValue(document, "video", "texture_dumps", settings.TextureDumps ? "true" : "false");
            Save(configPath, document);
            error = null;
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    public static GameplaySettings ReadGameplaySettings(string configPath)
    {
        var document = ReadSettingsDocument(configPath);
        var language = ReadStringSetting(document, "system", "language", "en");
        if (!SupportedLanguages.Contains(language, StringComparer.Ordinal)) language = "en";
        var myStuff = ReadUnsignedSetting(document, "retro", "my_stuff", 0);
        if (myStuff > 4) myStuff = 0;
        return new GameplaySettings(language, myStuff,
            ReadBooleanSetting(document, "retro", "separate_save", false));
    }

    public static bool TrySaveGameplaySettings(string configPath, GameplaySettings settings, out string? error)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (!SupportedLanguages.Contains(settings.Language, StringComparer.Ordinal))
                throw new ArgumentOutOfRangeException(nameof(settings.Language));
            if (settings.MyStuffMode > 4) throw new ArgumentOutOfRangeException(nameof(settings.MyStuffMode));
            var document = ReadSettingsDocument(configPath);
            SetConfigValue(document, "system", "language", TomlString(settings.Language));
            SetConfigValue(document, "retro", "my_stuff", settings.MyStuffMode.ToString(System.Globalization.CultureInfo.InvariantCulture));
            SetConfigValue(document, "retro", "separate_save", settings.SeparateRetroSave ? "true" : "false");
            Save(configPath, document);
            error = null;
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    public static ControllerSettings ReadControllerSettings(string configPath)
    {
        var document = ReadSettingsDocument(configPath);
        var sensitivity = ReadUnsignedSetting(document, "controller", "wii_ir_sensitivity", 3);
        if (sensitivity is < 1 or > 5) sensitivity = 3;
        var speaker = ReadUnsignedSetting(document, "controller", "wii_speaker_volume", 0x59);
        if (speaker > 127) speaker = 0x59;
        var sensorBar = ReadStringSetting(document, "controller", "wii_sensor_bar", "below");
        return new ControllerSettings(
            ReadBooleanSetting(document, "controller", "rumble", true),
            ReadBooleanSetting(document, "controller", "wii_remotes", false),
            ReadBooleanSetting(document, "controller", "wii_auto_pair", true),
            sensorBar == "above",
            (int)sensitivity,
            (int)speaker,
            ReadBooleanSetting(document, "controller", "wii_rumble", true));
    }

    public static bool TrySaveControllerSettings(string configPath, ControllerSettings settings, out string? error)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (settings.WiiIrSensitivity is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(settings.WiiIrSensitivity));
            if (settings.WiiSpeakerVolume is < 0 or > 127) throw new ArgumentOutOfRangeException(nameof(settings.WiiSpeakerVolume));
            var document = ReadSettingsDocument(configPath);
            SetConfigValue(document, "controller", "rumble", settings.Rumble ? "true" : "false");
            SetConfigValue(document, "controller", "wii_remotes", settings.WiiRemotes ? "true" : "false");
            SetConfigValue(document, "controller", "wii_auto_pair", settings.WiiAutoPair ? "true" : "false");
            SetConfigValue(document, "controller", "wii_sensor_bar", TomlString(settings.WiiSensorBarAbove ? "above" : "below"));
            SetConfigValue(document, "controller", "wii_ir_sensitivity", settings.WiiIrSensitivity.ToString(System.Globalization.CultureInfo.InvariantCulture));
            SetConfigValue(document, "controller", "wii_speaker_volume", settings.WiiSpeakerVolume.ToString(System.Globalization.CultureInfo.InvariantCulture));
            SetConfigValue(document, "controller", "wii_rumble", settings.WiiRumble ? "true" : "false");
            Save(configPath, document);
            error = null;
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    public static ConnectivitySettings ReadConnectivitySettings(string configPath)
    {
        var document = ReadSettingsDocument(configPath);
        return new ConnectivitySettings(
            ReadBooleanSetting(document, "network", "enabled", true),
            ReadBooleanSetting(document, "discord", "enabled", true));
    }

    public static bool TrySaveConnectivitySettings(string configPath, ConnectivitySettings settings, out string? error)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(settings);
            var document = ReadSettingsDocument(configPath);
            SetConfigValue(document, "network", "enabled", settings.NetworkEnabled ? "true" : "false");
            SetConfigValue(document, "discord", "enabled", settings.DiscordPresenceEnabled ? "true" : "false");
            Save(configPath, document);
            error = null;
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    private static string TomlString(string value)
    {
        var parsed = Parse("value = " + System.Text.Json.JsonSerializer.Serialize(value) + "\n");
        return parsed.KeyValues.First().Value!.ToString();
    }

    private static void SetConfigValue(DocumentSyntax document, string section, string key, string rawValue)
    {
        var parsedValue = ParseDetachedValue(rawValue);
        if (Find(document, [section], key) is { } existing)
        {
            LastToken(parsedValue).TrailingTrivia = LastToken(existing.Item.Value!).TrailingTrivia;
            existing.Item.Value = parsedValue;
        }
        else
        {
            Append(document, [section], new KeyValueSyntax(key, parsedValue));
        }
    }

    private static void SetPath(string configPath, string key, string value)
    {
        var document = Parse(File.Exists(configPath) ? File.ReadAllText(configPath) : DefaultConfig);
        var section = new[] { "paths" };
        var newValue = new StringValueSyntax(FormatPathValue(configPath, value));
        if (Find(document, section, key) is { } existing)
        {
            LastToken(newValue).TrailingTrivia = LastToken(existing.Item.Value!).TrailingTrivia;
            existing.Item.Value = newValue;
        }
        else
        {
            Append(document, section, new KeyValueSyntax(key, newValue));
        }
        Save(configPath, document);
    }

    /// <summary>
    /// Paths inside the portable root are stored relative to the config directory (forward slashes,
    /// needing no TOML escaping) so the tree keeps working if the user moves or renames the root.
    /// Everything else, including all non-portable paths, is stored absolute.
    /// </summary>
    private static string FormatPathValue(string configPath, string value)
    {
        var full = Path.GetFullPath(value);
        var configDirectory = ConfigDirectory(configPath);
        if (PortableRoot.TryFind(configDirectory) is not { } root || !PortableRoot.Contains(root, full))
            return full;
        var relative = Path.GetRelativePath(configDirectory, full);
        return Path.IsPathRooted(relative)
            ? full
            : relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    private static void RemovePathIfOwned(string configPath, string key, string expectedValue)
    {
        if (TryLoad(configPath) is not { } document ||
            Find(document, ["paths"], key) is not { } entry ||
            entry.Item.Value is not StringValueSyntax configured)
            return;
        // A portable installation stores this relative, so ownership is decided on the path the
        // runtime would actually resolve, not on the stored text.
        if (!ResolveAgainstConfig(configPath, configured.Value!)
                .Equals(Path.GetFullPath(expectedValue), StringComparison.OrdinalIgnoreCase))
            return;
        var previous = entry.Previous?.EndOfLineToken ?? entry.Table?.EndOfLineToken;
        if (previous is not null && entry.Item.EndOfLineToken?.TrailingTrivia is { } trivia)
            (previous.TrailingTrivia ??= []).AddRange(trivia);
        entry.Items.RemoveChild(entry.Item);
        Save(configPath, document);
    }

    private const string DefaultConfig = "# WiiCompiled user configuration\n\n";

    private sealed record Entry(
        KeyValueSyntax Item, SyntaxList<KeyValueSyntax> Items, TableSyntax? Table, KeyValueSyntax? Previous);

    private static DocumentSyntax Parse(string text) => SyntaxParser.ParseStrict(text);

    private static DocumentSyntax? TryLoad(string configPath)
    {
        if (!File.Exists(configPath)) return null;
        try { return Parse(File.ReadAllText(configPath)); }
        catch (TomlException) { return null; }
    }

    /// <summary>Re-parses the edited tree before replacing the file, so an invalid edit never reaches disk.</summary>
    private static void Save(string configPath, DocumentSyntax document)
    {
        var text = document.ToString();
        Parse(text);
        FileSystemUtilities.WriteAtomic(configPath, new UTF8Encoding(false).GetBytes(text));
    }

    private static IEnumerable<TableSyntax> Tables(DocumentSyntax document) =>
        document.Tables.OfType<TableSyntax>();

    private static string[] Parts(KeySyntax key) =>
        [Part(key.Key!), .. key.DotKeys.Select(dotted => Part(dotted.Key!))];

    private static string Part(BareKeyOrStringValueSyntax part) =>
        part is StringValueSyntax quoted ? quoted.Value! : ((BareKeySyntax)part).Key!.Text!;

    /// <summary>Matches by TOML meaning, so <c>"dvd_root"</c> and <c>dvd_root</c> are the same key.</summary>
    private static Entry? Find(DocumentSyntax document, string[] section, string key)
    {
        string[] wanted = [.. section, key];
        var scopes = Tables(document)
            .Select(table => (Table: (TableSyntax?)table, Prefix: Parts(table.Name!), Items: table.Items))
            .Prepend((Table: null, Prefix: [], Items: document.KeyValues));
        foreach (var (table, prefix, items) in scopes)
        {
            KeyValueSyntax? previous = null;
            foreach (var item in items)
            {
                if (prefix.Concat(Parts(item.Key!)).SequenceEqual(wanted))
                    return new Entry(item, items, table, previous);
                previous = item;
            }
        }
        return null;
    }

    private static void Append(DocumentSyntax document, string[] section, KeyValueSyntax item)
    {
        var text = document.ToString();
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var table = Tables(document).FirstOrDefault(t => Parts(t.Name!).SequenceEqual(section));
        if (table is null)
        {
            var name = new KeySyntax(section[0]);
            foreach (var part in section.Skip(1)) name.DotKeys.Add(new DottedKeyItemSyntax(part));
            table = new TableSyntax(name) { EndOfLineToken = NewLine(newline) };
            var blankLine = text.EndsWith("\n\n") || text.EndsWith("\n\r\n");
            var gap = text.Length == 0 ? 0 : !text.EndsWith('\n') ? 2 : blankLine ? 0 : 1;
            for (var i = 0; i < gap; i++) (table.LeadingTrivia ??= []).Add(new SyntaxTrivia(TokenKind.NewLine, newline));
            document.Tables.Add(table);
        }

        // Blank lines and comments after the last entry stay after the new one.
        var last = table.Items.LastOrDefault();
        var before = last is null ? table.EndOfLineToken ??= NewLine(newline) : last.EndOfLineToken ??= NewLine(newline);
        item.EndOfLineToken = NewLine(newline);
        item.EndOfLineToken.TrailingTrivia = before.TrailingTrivia;
        before.TrailingTrivia = null;
        table.Items.Add(item);
    }

    private static SyntaxToken NewLine(string text) => new(TokenKind.NewLine, text);

    private static SyntaxToken LastToken(SyntaxNode node)
    {
        while (node is not SyntaxToken)
            node = node.GetChild(node.ChildrenCount - 1)!;
        return (SyntaxToken)node;
    }
}
