using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WiiCompiled.Setup.Common;

namespace WiiCompiled.Launcher.Windows;

public partial class MainWindow : Window
{
    private const string SetupExeName = "WiiCompiled-Setup.exe";
    private const string InstallStateName = "install-state.json";
    private string _installRoot;
    private string _setupPath;
    private string? _directBaseExecutablePath;
    private string? _directRetroExecutablePath;
    private string? _portableDataRoot;
    private string? _legacyRetroContentRoot;
    private readonly string _launcherDataDirectory;
    private readonly string _launcherLogPath;
    private string? _retroRewindRoot;
    private string? _retroWfcPayloadMode;
    private string _baseStatus = "unknown";
    private string _retroStatus = "unknown";
    private bool _busy;
    private bool _repairAvailable;
    private bool _retroUpdateCheckRunning;
    private readonly DispatcherTimer _retroUpdateTimer = new() { Interval = TimeSpan.FromMinutes(30) };

    public MainWindow()
    {
        InitializeComponent();
        _launcherDataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WiiCompiled", "Launcher");
        _launcherLogPath = Path.Combine(_launcherDataDirectory, "launcher.log");
        _installRoot = ResolveInstallRoot(_launcherDataDirectory) ?? string.Empty;
        _setupPath = GetSetupPath(_installRoot);
        RefreshDirectExecutablePaths();
        SidebarBuildVersion.Text = $"Launcher {GetLauncherVersion()}";
        HomeInstallPath.Text = string.IsNullOrWhiteSpace(_installRoot) ? "No game location selected" : _installRoot;
        ConfigPathText.Text = RuntimeConfiguration.ResolveConfigPath(
            string.IsNullOrWhiteSpace(_installRoot) ? null : _installRoot);
        NavigateTo("Home");
        Loaded += MainWindow_Loaded;
        _retroUpdateTimer.Tick += async (_, _) => await CheckRetroRewindUpdatesAsync();
        Closed += (_, _) => _retroUpdateTimer.Stop();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Log($"Launcher started. Installation root: {_installRoot}");
        await RefreshInstallationAsync();
        await CheckRetroRewindUpdatesAsync(forceCheck: true);
        _retroUpdateTimer.Start();
        RefreshLogs();
    }

    private async Task CheckRetroRewindUpdatesAsync(bool forceCheck = false)
    {
        if (_retroUpdateCheckRunning || _portableDataRoot is null ||
            string.IsNullOrWhiteSpace(_installRoot) ||
            string.IsNullOrWhiteSpace(_retroRewindRoot) ||
            !Directory.Exists(_retroRewindRoot))
            return;

        _retroUpdateCheckRunning = true;
        bool launchBlockedForUpdate = false;
        try
        {
            string updateGameRoot = Directory.GetParent(_portableDataRoot)?.FullName
                ?? throw new InvalidOperationException("The portable game root could not be resolved.");
            var result = await RetroRewindUpdater.CheckAndApplyAsync(
                updateGameRoot,
                _retroRewindRoot,
                _launcherDataDirectory,
                forceCheck: forceCheck,
                report: message =>
                {
                    bool applyingUpdate =
                        message.StartsWith("Downloading Retro Rewind update", StringComparison.OrdinalIgnoreCase) ||
                        message.StartsWith("Preparing a protected copy", StringComparison.OrdinalIgnoreCase) ||
                        message.StartsWith("Applying Retro Rewind", StringComparison.OrdinalIgnoreCase) ||
                        message.StartsWith("Finishing the Retro Rewind update", StringComparison.OrdinalIgnoreCase);
                    if (applyingUpdate)
                    {
                        launchBlockedForUpdate = true;
                        PlayBaseButton.IsEnabled = false;
                        PlayRetroButton.IsEnabled = false;
                        HomeRetroStatus.Text = "Updating Retro Rewind";
                    }
                    else if (!launchBlockedForUpdate)
                    {
                        HomeRetroStatus.Text = "Checking for updates";
                    }
                    HomeRetroDetail.Text = message;
                    Log(message);
                });

            if (!result.Checked && !result.RebuildRequired)
            {
                if (result.Status.Contains("waiting", StringComparison.OrdinalIgnoreCase) ||
                    result.Status.Contains("queued", StringComparison.OrdinalIgnoreCase))
                {
                    HomeRetroStatus.Text = "Update waiting";
                    HomeRetroDetail.Text = result.Status;
                    HomeActivityText.Text = result.Status;
                }
                return;
            }

            if (result.Installed)
            {
                await RefreshInstallationAsync();
                HomeRetroStatus.Text = "Updated successfully";
                HomeRetroDetail.Text = result.Status;
                HomeActivityText.Text = result.Status;
                Log(result.Status);
            }
            else if (result.RebuildRequired)
            {
                HomeRetroStatus.Text = "Game rebuild required";
                HomeRetroDetail.Text = result.Status;
                HomeActivityText.Text = result.Status;
                Log(result.Status);
            }
            else if (result.Status.Contains("up to date", StringComparison.OrdinalIgnoreCase))
            {
                HomeRetroStatus.Text = "Up to date";
                HomeRetroDetail.Text = result.Status;
            }
            else if (result.Status.Contains("queued", StringComparison.OrdinalIgnoreCase) ||
                     result.Status.Contains("waiting", StringComparison.OrdinalIgnoreCase))
            {
                HomeRetroStatus.Text = "Update waiting";
                HomeRetroDetail.Text = result.Status;
                HomeActivityText.Text = result.Status;
                Log(result.Status);
            }
            else
            {
                HomeRetroStatus.Text = "Update check unavailable";
                HomeRetroDetail.Text = result.Status;
                Log(result.Status);
            }
        }
        catch (Exception ex)
        {
            HomeRetroStatus.Text = "Update check unavailable";
            HomeRetroDetail.Text = "The weekly Retro Rewind check failed. Your installed game files were not changed.";
            Log("Retro Rewind update check error: " + ex);
        }
        finally
        {
            if (launchBlockedForUpdate)
            {
                PlayBaseButton.IsEnabled = _directBaseExecutablePath is not null;
                PlayRetroButton.IsEnabled = _directRetroExecutablePath is not null;
            }
            _retroUpdateCheckRunning = false;
        }
    }

    private static string GetSetupPath(string root) =>
        string.IsNullOrWhiteSpace(root) ? string.Empty : Path.Combine(root, SetupExeName);

    private static string? ResolveInstallRoot(string launcherDataDirectory)
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                var full = Path.GetFullPath(path);
                if (seen.Add(full)) candidates.Add(full);
            }
            catch { /* Ignore malformed or unavailable discovery roots. */ }
        }

        // The last explicitly selected installation wins, followed by conventional install paths.
        var rememberedRoot = ReadRememberedInstallRoot(launcherDataDirectory);
        Add(rememberedRoot);
        if (!string.IsNullOrWhiteSpace(rememberedRoot))
        {
            try
            {
                var rememberedFullPath = Path.GetFullPath(rememberedRoot);
                if (HasSetupHost(rememberedFullPath) || HasPlayableProduct(rememberedFullPath))
                    return rememberedFullPath;
            }
            catch { /* Continue with conventional locations if the remembered path is stale. */ }
        }
        Add(AppContext.BaseDirectory);
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "WiiCompiled"));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WiiCompiled"));
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Games"));
        Add(@"C:\Games");
        Add(@"D:\Games");

        // Search only immediate child folders of known game/install roots. This is intentionally
        // bounded: startup must never crawl every drive or enumerate arbitrary user data.
        var scanRoots = candidates.ToArray();
        foreach (var scanRoot in scanRoots)
        {
            if (!Directory.Exists(scanRoot)) continue;
            try
            {
                foreach (var child in Directory.EnumerateDirectories(scanRoot).Take(100))
                    Add(child);
            }
            catch { /* A protected or removable directory is not a fatal discovery error. */ }
        }

        // Prefer managed installations because they expose integrity checks, repair, and CLI launch.
        var managed = candidates.FirstOrDefault(HasSetupHost);
        if (managed is not null) return managed;

        // Recognize the older portable-data marker and resolve its split GameData layout.
        foreach (var candidate in candidates)
        {
            var legacy = TryFindLegacyPortableLayout(candidate);
            if (legacy is not null) return legacy.InstallRoot;
        }

        // Standalone builds can still be launched directly, with their status clearly marked unverified.
        return candidates.FirstOrDefault(HasPlayableProduct);
    }

    private static string? ReadRememberedInstallRoot(string launcherDataDirectory)
    {
        var statePath = Path.Combine(launcherDataDirectory, "launcher-state.json");
        if (!File.Exists(statePath)) return null;
        try
        {
            using var state = JsonDocument.Parse(File.ReadAllText(statePath));
            return GetJsonString(state.RootElement, "InstallRoot");
        }
        catch { return null; }
    }

    private static bool HasSetupHost(string root) =>
        File.Exists(Path.Combine(root, SetupExeName));

    private static string? FirstExistingFile(IEnumerable<string> paths) =>
        paths.FirstOrDefault(File.Exists);

    private static string? FindBaseExecutable(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        return FirstExistingFile(new[]
        {
            Path.Combine(root, "Base", "WiiCompiled.exe"),
            Path.Combine(root, "Base", "Mario Kart Wii.exe"),
            Path.Combine(root, "WiiCompiled.exe"),
            Path.Combine(root, "Mario Kart Wii.exe"),
            Path.Combine(root, "Install", "Base", "WiiCompiled.exe"),
            Path.Combine(root, "Install", "Base", "Mario Kart Wii.exe"),
            Path.Combine(root, "Install", "WiiCompiled.exe"),
            Path.Combine(root, "Install", "Mario Kart Wii.exe")
        });
    }

    private static string? FindRetroExecutable(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        return FirstExistingFile(new[]
        {
            Path.Combine(root, "RetroRewind", "RetroRewind.exe"),
            Path.Combine(root, "RetroRewind.exe"),
            Path.Combine(root, "Install", "RetroRewind", "RetroRewind.exe")
        });
    }

    private static bool HasPlayableProduct(string root) =>
        FindBaseExecutable(root) is not null || FindRetroExecutable(root) is not null;

    private static string? FindSelectedInstallRoot(string selectedPath, out string? reason)
    {
        reason = null;
        if (HasSetupHost(selectedPath) || HasPlayableProduct(selectedPath))
            return selectedPath;

        List<string> matches;
        try
        {
            matches = Directory.EnumerateDirectories(selectedPath)
                .Take(100)
                .Where(path => HasSetupHost(path) || HasPlayableProduct(path))
                .ToList();
        }
        catch (Exception ex)
        {
            reason = "The selected folder could not be inspected: " + ex.Message;
            return null;
        }

        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1)
        {
            reason = "More than one possible installation was found in this folder. Select the exact WiiCompiled installation folder instead of its parent.";
            return null;
        }

        reason = "No WiiCompiled-Setup.exe, Mario Kart Wii.exe, WiiCompiled.exe, or RetroRewind.exe was found in this folder or its immediate child folders. The launcher will not search the whole drive.";
        return null;
    }

    private void RefreshDirectExecutablePaths()
    {
        var legacy = string.IsNullOrWhiteSpace(_installRoot)
            ? null : TryFindLegacyPortableLayout(_installRoot);
        if (legacy is not null)
        {
            _portableDataRoot = legacy.DataRoot;
            _legacyRetroContentRoot = legacy.RetroContentRoot;
            _installRoot = legacy.InstallRoot;
            _setupPath = GetSetupPath(_installRoot);
            _directBaseExecutablePath = legacy.BaseExecutable;
            _directRetroExecutablePath = legacy.RetroExecutable;
            return;
        }

        _portableDataRoot = null;
        _legacyRetroContentRoot = null;
        _directBaseExecutablePath = string.IsNullOrWhiteSpace(_installRoot)
            ? null : FindBaseExecutable(_installRoot);
        _directRetroExecutablePath = string.IsNullOrWhiteSpace(_installRoot)
            ? null : FindRetroExecutable(_installRoot);
    }

    private async void ChooseGame_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the Mario Kart WiiCompiled game or installation folder",
            InitialDirectory = Directory.Exists(_installRoot)
                ? _installRoot
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (dialog.ShowDialog(this) != true) return;

        var selected = Path.GetFullPath(dialog.FolderName);
        var legacy = TryFindLegacyPortableLayout(selected);
        string? selectionReason = null;
        var selectedInstallRoot = legacy is null
            ? FindSelectedInstallRoot(selected, out selectionReason)
            : null;
        if (legacy is null && selectedInstallRoot is null)
        {
            MessageBox.Show(this,
                selectionReason ?? "This folder does not contain a supported WiiCompiled installation. " +
                "Choose GameData, Install, the game folder, or a parent folder containing exactly one installation.",
                "Game not found or ambiguous", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _portableDataRoot = legacy?.DataRoot;
        _legacyRetroContentRoot = legacy?.RetroContentRoot;
        _installRoot = legacy?.InstallRoot ?? selectedInstallRoot!;
        _setupPath = GetSetupPath(_installRoot);
        RefreshDirectExecutablePaths();
        HomeInstallPath.Text = _installRoot;
        ConfigPathText.Text = RuntimeConfiguration.ResolveConfigPath(_installRoot);
        PersistLauncherState();
        Log("Game/install folder selected: " + _installRoot);
        await RefreshInstallationAsync();
        await CheckRetroRewindUpdatesAsync(forceCheck: true);
        LoadAudioSettingsForCurrentInstall();
        LoadExtendedSettingsForCurrentInstall();
    }

    private void PersistLauncherState()
    {
        try
        {
            Directory.CreateDirectory(_launcherDataDirectory);
            var path = Path.Combine(_launcherDataDirectory, "launcher-state.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                InstallRoot = string.IsNullOrWhiteSpace(_installRoot) ? null : _installRoot,
                LastCheckUtc = DateTimeOffset.UtcNow
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log("Could not save selected game location: " + ex.Message); }
    }

    private sealed record LegacyPortableLayout(
        string DataRoot,
        string GameRoot,
        string InstallRoot,
        string? BaseExecutable,
        string? RetroExecutable,
        string? RetroContentRoot);

    /// <summary>
    /// Finds the legacy PC Builder portable-data layout. This is intentionally separate from
    /// PortableRoot/portable.txt: old installations use portable-data.txt and place the executable
    /// under GameData\\Install while RetroRewind6 remains beside Install.
    /// Search is bounded to four ancestors and two descendant levels, with at most 100 directories
    /// enumerated at each level. No drive-wide recursive scan is performed.
    /// </summary>
    private static LegacyPortableLayout? TryFindLegacyPortableLayout(string selectedPath)
    {
        if (string.IsNullOrWhiteSpace(selectedPath)) return null;
        string full;
        try { full = Path.GetFullPath(selectedPath); }
        catch { return null; }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<string>();
        void Add(string path)
        {
            try
            {
                var normalized = Path.GetFullPath(path);
                if (visited.Add(normalized)) candidates.Add(normalized);
            }
            catch { /* Ignore malformed paths from removable or inaccessible locations. */ }
        }

        // A user may select GameData, Install, RetroRewind, or one of their parent folders.
        var ancestor = full;
        for (var level = 0; level <= 4 && !string.IsNullOrWhiteSpace(ancestor); level++)
        {
            Add(ancestor);
            var parent = Path.GetDirectoryName(ancestor);
            if (string.IsNullOrWhiteSpace(parent) || parent.Equals(ancestor, StringComparison.OrdinalIgnoreCase))
                break;
            ancestor = parent;
        }

        // When a parent such as D:\\Games is selected, inspect only two levels below it.
        var frontier = new List<string> { full };
        for (var depth = 0; depth < 2; depth++)
        {
            var next = new List<string>();
            foreach (var directory in frontier)
            {
                try
                {
                    foreach (var child in Directory.EnumerateDirectories(directory).Take(100))
                    {
                        Add(child);
                        next.Add(child);
                    }
                }
                catch { /* Permission denied or disconnected drive: keep searching other candidates. */ }
            }
            frontier = next;
            if (frontier.Count == 0) break;
        }

        foreach (var dataRoot in candidates)
        {
            var installRoot = Path.Combine(dataRoot, "Install");
            if (!Directory.Exists(installRoot)) continue;

            var gameRoot = Directory.GetParent(dataRoot)?.FullName ?? dataRoot;
            var retroContent = Path.Combine(dataRoot, "RetroRewind6");
            var retroContentRoot = File.Exists(Path.Combine(retroContent, "Binaries", "Code.pul"))
                ? retroContent
                : Directory.Exists(retroContent) ? retroContent : null;

            // In the legacy portable layout, the base executable is beside GameData,
            // while Retro Rewind's executable lives under GameData\\Install.
            // Resolve them independently: neither product may borrow the other's executable.
            var baseExecutable = FirstExistingFile(new[]
            {
                Path.Combine(gameRoot, "Mario Kart Wii.exe"),
                Path.Combine(gameRoot, "WiiCompiled.exe"),
                Path.Combine(installRoot, "Base", "WiiCompiled.exe"),
                Path.Combine(installRoot, "Base", "Mario Kart Wii.exe"),
                Path.Combine(installRoot, "WiiCompiled.exe"),
                Path.Combine(installRoot, "Mario Kart Wii.exe")
            });
            var retroExecutableCandidate = Path.Combine(installRoot, "RetroRewind", "RetroRewind.exe");
            var retroExecutable = File.Exists(retroExecutableCandidate) ? retroExecutableCandidate : null;

            bool hasPortableMarker = File.Exists(Path.Combine(dataRoot, "portable-data.txt"));
            bool hasCompleteSupportedLayout = baseExecutable is not null &&
                retroExecutable is not null && retroContentRoot is not null &&
                File.Exists(Path.Combine(retroContentRoot, "Binaries", "Code.pul")) &&
                File.Exists(Path.Combine(retroContentRoot, "version.txt"));

            // Older compatible Recomp installs may predate the portable-data marker.
            // Require the complete, exact GameData layout before recognizing them.
            bool hasRecognizableMarkerLayout = hasPortableMarker &&
                (baseExecutable is not null || retroExecutable is not null || retroContentRoot is not null);
            if (hasRecognizableMarkerLayout || hasCompleteSupportedLayout)
                return new LegacyPortableLayout(
                    dataRoot, gameRoot, installRoot, baseExecutable, retroExecutable, retroContentRoot);
        }
        return null;
    }

    private static string GetLauncherVersion() =>
        typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "dev";

    private void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string page)
            NavigateTo(page);
    }

    private void NavigateTo(string page)
    {
        if (page == "Settings")
            LoadAudioSettingsForCurrentInstall();
        if (page == "Settings")
            LoadExtendedSettingsForCurrentInstall();

        HomePage.Visibility = page == "Home" ? Visibility.Visible : Visibility.Collapsed;
        UpdatesPage.Visibility = page == "Updates" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
        LogsPage.Visibility = page == "Logs" ? Visibility.Visible : Visibility.Collapsed;

        PageTitle.Text = page switch
        {
            "Updates" => "Updates & Patches",
            "Settings" => "Settings",
            "Logs" => "Logs & Diagnostics",
            _ => "Home"
        };
        PageSubtitle.Text = page switch
        {
            "Updates" => "Manage content, native builds, and targeted fixes independently.",
            "Settings" => "Keep the runtime's existing preferences and controller setup in one place.",
            "Logs" => "Installation checks, update history, and troubleshooting details.",
            _ => "Your game, builds, and updates in one place."
        };

        foreach (var item in new[] { HomeNavButton, UpdatesNavButton, SettingsNavButton, LogsNavButton })
        {
            var selected = Equals(item.Tag, page);
            item.Background = selected ? new SolidColorBrush(Color.FromRgb(32, 49, 64)) : Brushes.Transparent;
            item.Foreground = selected ? Brushes.White : new SolidColorBrush(Color.FromRgb(182, 195, 208));
        }
    }

    private async Task RefreshInstallationAsync()
    {
        if (!File.Exists(_setupPath))
        {
            if (HasPlayableProduct(_installRoot))
                RefreshStandaloneInstallation();
            else
                SetInstallationMissing();
            return;
        }

        RefreshDirectExecutablePaths();
        SetBusy(true);
        TopStatus.Text = "CHECKING INSTALLATION";
        SidebarInstallStatus.Text = "Checking...";
        try
        {
            ReadInstallState();
            var result = await RunSetupAsync(["--check-products"]);
            var output = result.StandardOutput;
            _baseStatus = ReadProductStatus(output, "base");
            _retroStatus = ReadProductStatus(output, "retro-rewind");

            if (result.ExitCode is not (0 or 2))
            {
                var detail = string.IsNullOrWhiteSpace(result.StandardError)
                    ? output.Trim()
                    : result.StandardError.Trim();
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail)
                    ? $"Product inspection failed with exit code {result.ExitCode}."
                    : detail);
            }

            HomeBaseStatus.Text = FormatStatus(_baseStatus);
            HomeBaseDetail.Text = BuildProductDetail(_baseStatus, "Base game");
            HomeRetroStatus.Text = FormatStatus(_retroStatus);
            HomeRetroDetail.Text = BuildProductDetail(_retroStatus, "Retro Rewind");
            HomeBuildStatus.Text = _baseStatus == "current" && _retroStatus == "current"
                ? "Up to date"
                : (_baseStatus == "current" || _retroStatus == "current" ? "Partially ready" : "Needs attention");
            HomeBuildDetail.Text = $"Base: {FormatStatus(_baseStatus)}. Retro Rewind: {FormatStatus(_retroStatus)}.";
            BuildChannelStatus.Text = $"Base: {FormatStatus(_baseStatus)}. Retro Rewind: {FormatStatus(_retroStatus)}.";
            RetroChannelStatus.Text = string.IsNullOrWhiteSpace(_retroRewindRoot)
                ? "The installed state does not contain a canonical Retro Rewind content folder."
                : $"Content source: {_retroRewindRoot}";

            var installedVersion = ReadStateString("ProductVersion") ?? "Version not recorded";
            SidebarVersion.Text = installedVersion;
            SidebarInstallStatus.Text = _retroStatus == "current" ? "Retro Rewind ready" : FormatStatus(_baseStatus);
            TopStatus.Text = result.ExitCode == 0 ? "INSTALLATION CHECKED" : "ACTION REQUIRED";
            _repairAvailable = result.ExitCode == 2 && !string.IsNullOrWhiteSpace(_retroRewindRoot);
            RepairBuildButton.IsEnabled = _repairAvailable;
            HomeActivityText.Text = $"Last integrity check: {DateTime.Now:yyyy-MM-dd HH:mm:ss}. {BuildOverallStatus()}";
            SaveLastCheck(DateTimeOffset.UtcNow);
            Log($"Product check finished with exit code {result.ExitCode}. Base={_baseStatus}; RetroRewind={_retroStatus}.");
        }
        catch (Exception ex)
        {
            _repairAvailable = false;
            TopStatus.Text = "CHECK FAILED";
            SidebarInstallStatus.Text = "Check failed";
            HomeBuildStatus.Text = "Check failed";
            HomeBuildDetail.Text = ex.Message;
            BuildChannelStatus.Text = ex.Message;
            Log("Product check failed: " + ex);
            MessageBox.Show(this, ex.Message, "WiiCompiled", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            SetBusy(false);
            RefreshLogs();
        }
    }

    private void ReadInstallState()
    {
        _retroRewindRoot = null;
        _retroWfcPayloadMode = null;
        if (string.IsNullOrWhiteSpace(_installRoot)) return;
        var path = Path.Combine(_installRoot, InstallStateName);
        if (!File.Exists(path)) return;

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            _retroRewindRoot = GetJsonString(root, "RetroRewindRoot");
            _retroWfcPayloadMode = GetJsonString(root, "RetroWfcPayloadMode");
        }
        catch (Exception ex)
        {
            Log("Could not read installation state: " + ex.Message);
        }
    }

    private string? ReadStateString(string property)
    {
        if (string.IsNullOrWhiteSpace(_installRoot)) return null;
        var path = Path.Combine(_installRoot, InstallStateName);
        if (!File.Exists(path)) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return GetJsonString(document.RootElement, property);
        }
        catch { return null; }
    }

    private static string? GetJsonString(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private void RefreshStandaloneInstallation()
    {
        _retroRewindRoot = _legacyRetroContentRoot;
        _retroWfcPayloadMode = null;
        _repairAvailable = false;

        if (_portableDataRoot is not null)
        {
            var verification = LegacyPortableVerifier.Verify(
                _portableDataRoot,
                _installRoot,
                _directBaseExecutablePath,
                _directRetroExecutablePath,
                _legacyRetroContentRoot,
                _launcherDataDirectory);
            ApplyLegacyPortableVerification(verification);
            return;
        }

        _baseStatus = _directBaseExecutablePath is null ? "absent" : "external";
        _retroStatus = _directRetroExecutablePath is null ? "absent" : "external";
        HomeBaseStatus.Text = _directBaseExecutablePath is null ? "Not found" : "Detected (unverified)";
        HomeBaseDetail.Text = _directBaseExecutablePath ??
            "No Mario Kart Wii.exe or WiiCompiled.exe was found in the selected installation.";
        HomeRetroStatus.Text = _directRetroExecutablePath is null ? "Not found" : "Detected (unverified)";
        HomeRetroDetail.Text = _directRetroExecutablePath is null
            ? "No RetroRewind.exe was found in the selected installation."
            : "Executable: " + _directRetroExecutablePath;
        HomeBuildStatus.Text = "Standalone installation";
        HomeBuildDetail.Text = "WiiCompiled-Setup.exe is absent, so managed integrity checks and repairs are unavailable.";
        BuildChannelStatus.Text = "The game executable can be launched directly. Build verification and repair require a managed WiiCompiled setup host.";
        RetroChannelStatus.Text = "Direct executable detection only. The managed Retro Rewind content source has not been verified.";
        SidebarInstallStatus.Text = "Game executable found";
        SidebarVersion.Text = "Standalone / unverified";
        TopStatus.Text = "GAME FOUND";
        HomeActivityText.Text = "A playable executable was detected. Direct launch is available; managed build checks and repairs require WiiCompiled-Setup.exe.";
        PlayBaseButton.IsEnabled = _directBaseExecutablePath is not null;
        PlayRetroButton.IsEnabled = _directRetroExecutablePath is not null;
        CheckBuildButton.IsEnabled = false;
        RepairBuildButton.IsEnabled = false;
        RefreshBaselineButton.Visibility = Visibility.Collapsed;
        RefreshBaselineButton.IsEnabled = false;
        HomeInstallPath.Text = _installRoot;
        ConfigPathText.Text = RuntimeConfiguration.ResolveConfigPath(_installRoot);
        Log("Standalone executable detection: base=" + (_directBaseExecutablePath ?? "none") +
            "; retro=" + (_directRetroExecutablePath ?? "none"));
    }

    private void ApplyLegacyPortableVerification(LegacyPortableVerificationResult result)
    {
        _baseStatus = result.BaseStatus;
        _retroStatus = result.RetroStatus;
        _repairAvailable = false;

        HomeBaseStatus.Text = FormatStatus(result.BaseStatus);
        HomeBaseDetail.Text = result.BaseDetail;
        HomeRetroStatus.Text = FormatStatus(result.RetroStatus);
        HomeRetroDetail.Text = result.RetroDetail;
        HomeBuildStatus.Text = result.OverallStatus;
        HomeBuildDetail.Text = result.Summary;
        BuildChannelStatus.Text = "Legacy portable layout: folder markers, 64-bit executable format, required runtime files, and local file-change checks are checked. Managed compilation and repair still require WiiCompiled-Setup.exe.";
        RetroChannelStatus.Text = result.RetroDetail + Environment.NewLine +
            "Content updates remain separate and are not applied by this verification step.";
        SidebarInstallStatus.Text = result.StructureValid ? "Portable layout checked" : "Portable layout needs attention";
        SidebarVersion.Text = string.IsNullOrWhiteSpace(result.ContentVersion)
            ? "Legacy portable / version unavailable"
            : "Retro Rewind " + result.ContentVersion;
        TopStatus.Text = result.StructureValid
            ? (result.HasChangedFiles ? "FILES CHANGED" : "PORTABLE VERIFIED LOCALLY")
            : "CHECK FAILED";
        HomeActivityText.Text = result.Summary;
        HomeInstallPath.Text = _installRoot;
        ConfigPathText.Text = "Portable root: " + result.GameRoot + Environment.NewLine +
            "Game data: " + _portableDataRoot + Environment.NewLine +
            "Existing Config.toml and runtime settings are not read, created, or modified by this verifier.";
        PlayBaseButton.IsEnabled = _directBaseExecutablePath is not null;
        PlayRetroButton.IsEnabled = _directRetroExecutablePath is not null;
        CheckBuildButton.IsEnabled = false;
        RepairBuildButton.IsEnabled = false;
        RefreshBaselineButton.Visibility = result.CanAcceptNewBaseline ? Visibility.Visible : Visibility.Collapsed;
        RefreshBaselineButton.IsEnabled = result.CanAcceptNewBaseline;
        Log("Legacy portable verification: " + result.Details);
    }

    private void RefreshLegacyBaseline_Click(object sender, RoutedEventArgs e)
    {
        if (_portableDataRoot is null) return;
        var answer = MessageBox.Show(this,
            "This will update the launcher's local file-change reference using the files currently in this portable installation. " +
            "It does not prove who published those files, and it does not modify the game, Retro Rewind content, saves, or settings. " +
            "Only accept this after you intentionally updated or replaced the files. Continue?",
            "Accept updated local files", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        var verification = LegacyPortableVerifier.Verify(
            _portableDataRoot,
            _installRoot,
            _directBaseExecutablePath,
            _directRetroExecutablePath,
            _legacyRetroContentRoot,
            _launcherDataDirectory,
            acceptCurrentFilesAsBaseline: true);
        ApplyLegacyPortableVerification(verification);
    }

    private void SetInstallationMissing()
    {
        TopStatus.Text = "NOT INSTALLED";
        SidebarInstallStatus.Text = "Setup host not found";
        SidebarVersion.Text = "No installation detected";
        HomeBaseStatus.Text = "Not installed";
        HomeRetroStatus.Text = "Not installed";
        HomeBuildStatus.Text = "Not installed";
        _baseStatus = "absent";
        _retroStatus = "absent";
        HomeBaseDetail.Text = "Choose the folder containing Mario Kart Wii.exe or WiiCompiled.exe.";
        HomeRetroDetail.Text = "Choose a managed WiiCompiled installation or a folder containing RetroRewind.exe.";
        HomeBuildDetail.Text = "No game location selected.";
        BuildChannelStatus.Text = "Choose a folder containing WiiCompiled-Setup.exe to enable build checks and repairs.";
        RetroChannelStatus.Text = "No installed content source detected.";
        HomeActivityText.Text = "No game location detected. Use Choose Game / Folder to locate your installation.";
        HomeInstallPath.Text = "No game location selected";
        _repairAvailable = false;
        RepairBuildButton.IsEnabled = false;
        CheckBuildButton.IsEnabled = false;
        PlayRetroButton.IsEnabled = false;
        PlayBaseButton.IsEnabled = false;
        RefreshBaselineButton.Visibility = Visibility.Collapsed;
        RefreshBaselineButton.IsEnabled = false;
        Log("No managed installation or supported game executable was detected.");
    }

    private static string ReadProductStatus(string output, string product)
    {
        var line = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(candidate => candidate.TrimStart().StartsWith(product + ":", StringComparison.OrdinalIgnoreCase));
        if (line is null) return "unknown";
        var value = line[(line.IndexOf(':') + 1)..].Trim();
        var token = value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token?.ToLowerInvariant() ?? "unknown";
    }

    private static string FormatStatus(string status) => status switch
    {
        "current" => "Ready",
        "baseline-created" => "Ready to play",
        "verified" => "Ready to play",
        "changed" => "Files changed",
        "failed" => "Needs attention",
        "external" => "Detected (unverified)",
        "absent" => "Not installed",
        "toolkit-changed" => "Build update required",
        "code-pul-changed" => "Content rebuild required",
        "compile-inputs-changed" => "Build update required",
        "payload-changed" => "Payload repair required",
        "inputs-missing" => "Source folder missing",
        "blocked" => "Repair required",
        "broken" => "Files missing or damaged",
        _ => "Unknown"
    };

    private static string BuildProductDetail(string status, string product) => status switch
    {
        "current" => $"{product} files passed the installed integrity check.",
        "absent" => $"{product} is not present in this installation.",
        _ => $"{product} needs attention before it can be launched."
    };

    private string BuildOverallStatus() =>
        _baseStatus == "current" && _retroStatus == "current"
            ? "Both installed products are current."
            : $"Base: {FormatStatus(_baseStatus)}. Retro Rewind: {FormatStatus(_retroStatus)}.";

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshInstallationAsync();
    private async void CheckBuild_Click(object sender, RoutedEventArgs e) => await RefreshInstallationAsync();

    private async void RepairBuild_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        if (!File.Exists(_setupPath))
        {
            MessageBox.Show(this, "Choose a managed WiiCompiled installation containing WiiCompiled-Setup.exe before using build repair.",
                "Repair unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(_retroRewindRoot) || !Directory.Exists(_retroRewindRoot))
        {
            MessageBox.Show(this,
                "The canonical Retro Rewind folder recorded by this installation could not be found. The build cannot be repaired safely without it.",
                "Repair unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var payloadFlag = (_retroWfcPayloadMode ?? "").ToLowerInvariant() switch
        {
            "online" => "--download-retro-wfc-payload",
            "skipped" => "--skip-retro-wfc-payload",
            _ => null
        };
        if (payloadFlag is null)
        {
            MessageBox.Show(this,
                "The installation does not record a valid Retro-WFC payload choice. No repair was started.",
                "Repair unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var answer = MessageBox.Show(this,
            "Repair the installed PC build and runtime using the existing game data and canonical Retro Rewind folder? This does not reinstall the game image.",
            "Repair PC build", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        SetBusy(true);
        BuildChannelStatus.Text = "Repair running. The game must remain closed until the operation finishes.";
        TopStatus.Text = "REPAIR IN PROGRESS";
        Log("PC build repair started.");
        try
        {
            var result = await RunSetupAsync([
                "--repair-products",
                "--install-dir", _installRoot,
                "--retro-dir", _retroRewindRoot,
                payloadFlag,
                "--progress-json"
            ]);
            Log("PC build repair exited with code " + result.ExitCode + ".");
            if (result.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(result.StandardError)
                    ? result.StandardOutput
                    : result.StandardError;
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail)
                    ? $"Repair failed with exit code {result.ExitCode}."
                    : detail.Trim());
            }
            MessageBox.Show(this, "The PC build repair completed.", "WiiCompiled", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Log("PC build repair failed: " + ex);
            MessageBox.Show(this, ex.Message, "Repair failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false);
            await RefreshInstallationAsync();
        }
    }

    private void LaunchRetro_Click(object sender, RoutedEventArgs e) =>
        LaunchGame("--launch-retro", _retroStatus, "Retro Rewind", _directRetroExecutablePath);

    private void LaunchBase_Click(object sender, RoutedEventArgs e) =>
        LaunchGame("--launch-base", _baseStatus, "Base game", _directBaseExecutablePath);

    private void LaunchGame(string argument, string status, string product, string? directExecutable)
    {
        if (_busy) return;
        try
        {
            ProcessStartInfo start;
            if (File.Exists(_setupPath))
            {
                if (status != "current")
                {
                    MessageBox.Show(this,
                        $"{product} is not ready ({FormatStatus(status)}). Check the Updates & Patches page first.",
                        "Cannot launch", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                start = new ProcessStartInfo
                {
                    FileName = _setupPath,
                    WorkingDirectory = _installRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                start.ArgumentList.Add(argument);
                Log($"Managed launch target: {_setupPath} {argument}");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(directExecutable) || !File.Exists(directExecutable))
                {
                    MessageBox.Show(this, $"No {product} executable was found. Use Choose Game / Folder to select its installation.",
                        "Cannot launch", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var executableName = Path.GetFileName(directExecutable);
                var isRetro = product.Equals("Retro Rewind", StringComparison.OrdinalIgnoreCase);
                var validTarget = isRetro
                    ? executableName.Equals("RetroRewind.exe", StringComparison.OrdinalIgnoreCase)
                    : executableName.Equals("Mario Kart Wii.exe", StringComparison.OrdinalIgnoreCase) ||
                      executableName.Equals("WiiCompiled.exe", StringComparison.OrdinalIgnoreCase);
                if (!validTarget)
                {
                    Log($"Refusing mismatched launch target for {product}: {directExecutable}");
                    MessageBox.Show(this,
                        $"The detected executable does not belong to {product}:\n{directExecutable}",
                        "Incorrect launch target", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                start = new ProcessStartInfo
                {
                    FileName = directExecutable,
                    WorkingDirectory = Path.GetDirectoryName(directExecutable) ?? _installRoot,
                    UseShellExecute = false
                };
                Log($"Direct launch target ({product}, integrity not checked): {directExecutable}");
            }

            _ = Process.Start(start) ?? throw new InvalidOperationException("The game launch process could not be started.");
            Log($"Launch requested: {product}.");
            HomeActivityText.Text = $"Launch requested: {product} at {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            Log("Launch failed: " + ex);
            MessageBox.Show(this, ex.Message, "Launch failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OpenInstallFolder_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_installRoot) && Directory.Exists(_installRoot))
            OpenPath(_installRoot, "Installation folder");
        else
            ChooseGame_Click(sender, e);
    }

    private void OpenRetroFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_retroRewindRoot))
        {
            MessageBox.Show(this, "No canonical Retro Rewind folder is recorded in this installation.",
                "Content folder not found", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OpenPath(_retroRewindRoot, "Retro Rewind content folder");
    }

    private void OpenConfig_Click(object sender, RoutedEventArgs e)
    {
        var path = RuntimeConfiguration.ResolveConfigPath(_installRoot);
        if (_portableDataRoot is not null &&
            !RuntimeConfiguration.TryResolveLegacyPortableConfigPath(_installRoot, out path, out var reason))
        {
            MessageBox.Show(this,
                reason ?? "The launcher could not identify a safe Config.toml path for this legacy portable installation. It will not guess or create a file.",
                "Legacy portable settings", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!File.Exists(path))
        {
            MessageBox.Show(this, $"The runtime configuration file does not exist yet:\n{path}\n\nLaunch the game once to let the runtime create its configuration.",
                "Configuration not found", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        OpenPath(path, "Runtime configuration");
    }

    private static void OpenPath(string path, string description)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                throw new DirectoryNotFoundException($"{description} does not exist: {path}");
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, description, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task<ProcessResult> RunSetupAsync(IReadOnlyList<string> arguments)
    {
        if (!File.Exists(_setupPath))
            throw new FileNotFoundException("The installed WiiCompiled setup host was not found.", _setupPath);

        var start = new ProcessStartInfo
        {
            FileName = _setupPath,
            WorkingDirectory = _installRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = start };
        if (!process.Start()) throw new InvalidOperationException("Could not start WiiCompiled-Setup.exe.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var result = new ProcessResult(process.ExitCode, await stdout, await stderr);
        if (!string.IsNullOrWhiteSpace(result.StandardOutput)) Log(result.StandardOutput.TrimEnd());
        if (!string.IsNullOrWhiteSpace(result.StandardError)) Log(result.StandardError.TrimEnd());
        return result;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        var managed = File.Exists(_setupPath);
        PlayRetroButton.IsEnabled = !busy && (managed ? _retroStatus == "current" : _directRetroExecutablePath is not null);
        PlayBaseButton.IsEnabled = !busy && (managed ? _baseStatus == "current" : _directBaseExecutablePath is not null);
        CheckBuildButton.IsEnabled = !busy && managed;
        RepairBuildButton.IsEnabled = !busy && managed && _repairAvailable;
    }

    private void SaveLastCheck(DateTimeOffset timestamp)
    {
        try
        {
            Directory.CreateDirectory(_launcherDataDirectory);
            var path = Path.Combine(_launcherDataDirectory, "launcher-state.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                InstallRoot = string.IsNullOrWhiteSpace(_installRoot) ? null : _installRoot,
                LastCheckUtc = timestamp
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log("Could not save launcher state: " + ex.Message); }
    }

    private void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(_launcherDataDirectory);
            File.AppendAllText(_launcherLogPath, $"[{DateTimeOffset.Now:O}] {message}{Environment.NewLine}");
        }
        catch { /* Logging must never prevent launching or checking the game. */ }
    }

    private void RefreshLogs_Click(object sender, RoutedEventArgs e) => RefreshLogs();
    private void OpenLogFolder_Click(object sender, RoutedEventArgs e) => OpenPath(_launcherDataDirectory, "Launcher log folder");

    private void RefreshLogs()
    {
        var paths = new[]
        {
            ("LAUNCHER", _launcherLogPath),
            ("SETUP", Path.Combine(Path.GetTempPath(), "WiiCompiled-setup.log")),
            ("REPAIR", Path.Combine(Path.GetTempPath(), "WiiCompiled-repair.log"))
        };
        var output = new StringBuilder();
        foreach (var (label, path) in paths)
        {
            output.AppendLine($"===== {label}: {path} =====");
            if (File.Exists(path))
            {
                try
                {
                    foreach (var line in File.ReadLines(path).TakeLast(180)) output.AppendLine(line);
                }
                catch (Exception ex) { output.AppendLine("Could not read log: " + ex.Message); }
            }
            else output.AppendLine("No log file recorded yet.");
            output.AppendLine();
        }
        LogsText.Text = output.ToString();
        LogsText.ScrollToEnd();
    }

    private sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);
}
