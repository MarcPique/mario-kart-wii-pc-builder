using Microsoft.Win32;

namespace WiiCompiled.Setup.Windows;

internal static class ShellIntegration
{
    private const string ShortcutFileName = "wiicompiled (base) (beta).lnk";

    public static void RegisterUninstaller(string installDirectory, bool retroInstalled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(ProductInfo.UninstallKey, writable: true)
                        ?? throw new InvalidOperationException("Could not register the uninstaller.");
        var cli = Path.Combine(installDirectory, ProductInfo.SetupCopyName);
        key.SetValue("DisplayName", ProductInfo.Name);
        key.SetValue("DisplayVersion", ProductInfo.Version);
        key.SetValue("Publisher", "WiiCompiled");
        key.SetValue("InstallLocation", installDirectory);
        var launcher = Path.Combine(installDirectory, ProductInfo.LauncherCopyName);
        key.SetValue("DisplayIcon", File.Exists(launcher) ? launcher : cli);
        key.SetValue("UninstallString", $"\"{cli}\" --uninstall --install-dir \"{installDirectory}\"");
        key.SetValue("QuietUninstallString", $"\"{cli}\" --silent-uninstall --install-dir \"{installDirectory}\"");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        key.SetValue("EstimatedSize", EstimateSizeKb(installDirectory), RegistryValueKind.DWord);
        key.SetValue("Comments", retroInstalled ? "Includes the Retro Rewind profile" : "WiiCompiled");
    }

    public static void UnregisterUninstaller() =>
        Registry.CurrentUser.DeleteSubKeyTree(ProductInfo.UninstallKey, throwOnMissingSubKey: false);

    /// <summary>Creates the desktop and Start Menu shortcuts that launch the base game.</summary>
    public static void CreateShortcuts(string installDirectory, bool createIfMissing = true)
    {
        var launcher = Path.Combine(installDirectory, ProductInfo.LauncherCopyName);
        if (!File.Exists(launcher))
            throw new FileNotFoundException("The desktop launcher is missing from the installation.", launcher);
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
                        ?? throw new InvalidOperationException("The Windows Script Host shell is unavailable.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        foreach (var path in ShortcutPaths())
        {
            var existed = File.Exists(path);
            if (!existed && !createIfMissing) continue;
            dynamic shortcut = shell.CreateShortcut(path);
            if (existed)
            {
                var currentTarget = Convert.ToString(shortcut.TargetPath) ?? "";
                var currentArguments = Convert.ToString(shortcut.Arguments) ?? "";
                var alreadyLauncher = PathsEqual(currentTarget, launcher);
                var legacyBaseShortcut = PathsEqual(currentTarget, Path.Combine(installDirectory, ProductInfo.SetupCopyName)) &&
                    currentArguments.Contains("--launch-base", StringComparison.OrdinalIgnoreCase);
                if (!alreadyLauncher && !legacyBaseShortcut) continue;
            }
            shortcut.TargetPath = launcher;
            shortcut.Arguments = "";
            shortcut.WorkingDirectory = installDirectory;
            shortcut.IconLocation = launcher + ",0";
            shortcut.Description = "Manage and play Mario Kart WiiCompiled";
            shortcut.Save();
        }
    }

    private static bool PathsEqual(string left, string right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        try { return Path.GetFullPath(left).Equals(Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    public static void RemoveShortcuts() => RemoveShortcuts(ShortcutPaths());

    internal static void RemoveShortcuts(IEnumerable<string> shortcutPaths)
    {
        var failures = new List<Exception>();
        foreach (var path in shortcutPaths)
            DeleteFileBestEffort(path, failures);

        if (failures.Count != 0)
            throw new AggregateException("One or more WiiCompiled shortcuts could not be removed.", failures);
    }

    private static string[] ShortcutPaths() =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutFileName),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs", ShortcutFileName),
    ];

    private static void DeleteFileBestEffort(string path, List<Exception> failures)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            failures.Add(new IOException($"Could not delete shortcut {path}: {ex.Message}", ex));
        }
    }

    private static int EstimateSizeKb(string directory)
    {
        try
        {
            var bytes = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Sum(path => new FileInfo(path).Length);
            return (int)Math.Min(int.MaxValue, (bytes + 1023) / 1024);
        }
        catch
        {
            return 0;
        }
    }
}
