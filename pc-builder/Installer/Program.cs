using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.Intrinsics.X86;
using System.Runtime.InteropServices;

namespace MkwiiPcBuilder;

internal sealed class RuntimeFiles : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "MKWii-PC-Builder", Guid.NewGuid().ToString("N"));
    public string Python => Path.Combine(Root, "python", "python.exe");
    public string Worker => Path.Combine(Root, "payload", "worker", "build_game.py");
    public string Launcher => Path.Combine(Root, "payload", "tools", "WiiCompiled-Launcher.exe");
    public void Prepare()
    {
        Directory.CreateDirectory(Root);
        Extract("PythonRuntime.zip", Path.Combine(Root, "python"));
        PreparePayload();
    }
    public void PrepareLauncher()
    {
        Directory.CreateDirectory(Root);
        PreparePayload();
    }
    private void PreparePayload()
    {
        var payload = Path.Combine(Root, "payload");
        if (!Directory.Exists(payload)) Extract("BuilderPayload.zip", payload);
        var manifestPath = Path.Combine(payload, "payload-files.json");
        var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(manifestPath))
            ?? throw new InvalidDataException("El manifiesto del paquete está vacío.");
        foreach (var (relative, expected) in entries)
        {
            var full = SafeTarget(payload, relative);
            using var input = File.OpenRead(full);
            if (!Convert.ToHexString(SHA256.HashData(input)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("El paquete del instalador está dañado: " + relative);
        }
        if (!File.Exists(Launcher))
            throw new FileNotFoundException("El instalador no contiene WiiCompiled Launcher.", Launcher);
    }
    private static string SafeTarget(string root, string relative)
    {
        if (relative.Contains(':') || Path.IsPathRooted(relative)) throw new InvalidDataException("Ruta de paquete inválida");
        var path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Ruta fuera del paquete");
        return path;
    }
    private static void Extract(string name, string target)
    {
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new IOException("Falta " + name);
        using var zip = new ZipArchive(resource);
        foreach (var item in zip.Entries)
        {
            if (item.FullName.EndsWith('/')) continue;
            var path = SafeTarget(target, item.FullName); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = item.Open(); using var output = File.Create(path); input.CopyTo(output);
        }
    }
    public void Dispose()
    {
        var parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "MKWii-PC-Builder")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(Root).StartsWith(parent, StringComparison.OrdinalIgnoreCase)) return;
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

internal static class LauncherIntegration
{
    public static string Install(string bundledLauncher, string gameRoot)
    {
        string root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(gameRoot));
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("La carpeta del juego no existe: " + root);
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("La carpeta del juego no puede ser un enlace simbólico o junction.");
        if (!File.Exists(bundledLauncher)) throw new FileNotFoundException("Falta WiiCompiled Launcher en el paquete.", bundledLauncher);

        string target = Path.Combine(root, "WiiCompiled-Launcher.exe");
        string temporary = target + ".new-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(bundledLauncher, temporary, overwrite: false);
            File.Move(temporary, target, overwrite: true);
            return target;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static bool IsCompatibleExistingInstallation(string gameRoot, out string reason)
    {
        reason = string.Empty;
        try
        {
            string root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(gameRoot));
            if (!Directory.Exists(root)) { reason = "La carpeta seleccionada no existe."; return false; }
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            { reason = "La carpeta seleccionada es un enlace o junction y no se modificará."; return false; }

            bool baseExecutable = File.Exists(Path.Combine(root, "Mario Kart Wii.exe")) ||
                                  File.Exists(Path.Combine(root, "WiiCompiled.exe"));
            string gameData = Path.Combine(root, "GameData");
            string retroRuntime = Path.Combine(gameData, "Install", "RetroRewind", "RetroRewind.exe");
            string retroContent = Path.Combine(gameData, "RetroRewind6");
            if (!baseExecutable || !Directory.Exists(gameData) ||
                !File.Exists(retroRuntime) ||
                !File.Exists(Path.Combine(retroContent, "Binaries", "Code.pul")) ||
                !File.Exists(Path.Combine(retroContent, "version.txt")))
            {
                reason = "No se encontró una instalación compatible. Se necesita el ejecutable del juego, GameData, RetroRewind.exe y RetroRewind6 con Code.pul y version.txt.";
                return false;
            }

            foreach (string path in new[] { gameData, retroRuntime, retroContent,
                         Path.Combine(retroContent, "Binaries", "Code.pul"), Path.Combine(retroContent, "version.txt") })
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                { reason = "La instalación contiene un enlace o junction en una ruta necesaria. No se modificó nada."; return false; }
            }
            return true;
        }
        catch (Exception ex)
        {
            reason = "No se pudo validar la instalación: " + ex.Message;
            return false;
        }
    }

    public static string CreateShortcuts(string launcherPath, bool createDesktopShortcut)
    {
        string launcher = Path.GetFullPath(launcherPath);
        string startMenu = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
            "Programs", "Mario Kart Wii PC");
        Directory.CreateDirectory(startMenu);
        SaveShortcut(Path.Combine(startMenu, "WiiCompiled Launcher.lnk"), launcher);

        if (createDesktopShortcut)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            Directory.CreateDirectory(desktop);
            SaveShortcut(Path.Combine(desktop, "WiiCompiled Launcher (Mario Kart Wii PC).lnk"), launcher);
        }
        return createDesktopShortcut ? "Accesos directos del menú Inicio y del escritorio creados." : "Acceso directo del menú Inicio creado.";
    }

    private static void SaveShortcut(string shortcutPath, string targetPath)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        object shellObject = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("No se pudo iniciar el creador de accesos directos de Windows.");
        object? shortcutObject = null;
        try
        {
            dynamic shell = shellObject;
            shortcutObject = shell.CreateShortcut(shortcutPath);
            dynamic shortcut = shortcutObject;
            shortcut.TargetPath = targetPath;
            shortcut.WorkingDirectory = Path.GetDirectoryName(targetPath);
            shortcut.Description = "WiiCompiled Launcher para Mario Kart Wii PC";
            shortcut.IconLocation = targetPath + ",0";
            shortcut.Save();
        }
        finally
        {
            if (shortcutObject is not null && Marshal.IsComObject(shortcutObject))
                Marshal.FinalReleaseComObject(shortcutObject);
            if (Marshal.IsComObject(shellObject)) Marshal.FinalReleaseComObject(shellObject);
        }
    }
}

internal sealed record BuildOptions(string Iso, string Destination, string? Desktop, string? Cache = null, string Language = "es", int Jobs = 0, bool Offline = false);
internal static class ProgressProtocol
{
    public static bool TryGetStage(JsonElement root, out string? stage)
    {
        stage = null;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("stage", out var property) || property.ValueKind != JsonValueKind.String)
            return false;
        stage = property.GetString();
        return true;
    }
}
internal sealed class BuildRunner : IDisposable
{
    private Process? process;
    public void Cancel() { try { if (process is { HasExited: false }) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } }
    public async Task<int> Run(RuntimeFiles runtime, BuildOptions options, Action<string> output, CancellationToken token)
    {
        var start = new ProcessStartInfo(runtime.Python) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        start.Environment["PYTHONUTF8"] = "1"; start.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (var a in new[] { "-I", "-u", runtime.Worker, "--iso", options.Iso, "--install-dir", Environment.ExpandEnvironmentVariables(options.Destination), "--language", options.Language, "--cpu-count", Environment.ProcessorCount.ToString(), "--jobs", options.Jobs.ToString() }) start.ArgumentList.Add(a);
        if (options.Desktop is not null) { start.ArgumentList.Add("--desktop-dir"); start.ArgumentList.Add(options.Desktop); }
        if (options.Cache is not null) { start.ArgumentList.Add("--cache-dir"); start.ArgumentList.Add(options.Cache); }
        if (options.Offline) start.ArgumentList.Add("--offline");
        process = Process.Start(start) ?? throw new IOException("No se pudo iniciar el compilador");
        using var registration = token.Register(Cancel);
        async Task Pump(StreamReader reader) { while (await reader.ReadLineAsync() is { } line) output(line); }
        await Task.WhenAll(Pump(process.StandardOutput), Pump(process.StandardError));
        await process.WaitForExitAsync(CancellationToken.None); token.ThrowIfCancellationRequested(); return process.ExitCode;
    }
    public void Dispose() { Cancel(); process?.Dispose(); }
}

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Contains("--test-progress-parser"))
            {
                foreach (var sample in new[] { "{\"bytes\":783448,\"ids\":2998,\"languages\":[]}", "[]", "42", "{\"stage\":null}" })
                {
                    using var ignored = JsonDocument.Parse(sample);
                    if (ProgressProtocol.TryGetStage(ignored.RootElement, out _)) return 1;
                }
                using var valid = JsonDocument.Parse("{\"stage\":\"complete\"}");
                return ProgressProtocol.TryGetStage(valid.RootElement, out var stage) && stage == "complete" ? 0 : 1;
            }
            if (args.Contains("--version")) { Console.WriteLine("1.2.0"); return 0; }
            if (Array.IndexOf(args, "--render-preview") is var preview && preview >= 0 && preview + 1 < args.Length)
            {
                ApplicationConfiguration.Initialize(); using var form = new BuilderForm(); form.ShowInTaskbar = false; form.StartPosition = FormStartPosition.Manual; form.Location = new Point(-12000, -12000); form.Show(); Application.DoEvents();
                using var bitmap = new Bitmap(form.Width, form.Height); form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                bitmap.Save(args[preview + 1], System.Drawing.Imaging.ImageFormat.Png); return 0;
            }
            if (args.Contains("--self-test"))
            {
                using var runtime = new RuntimeFiles(); runtime.Prepare();
                if (!File.Exists(runtime.Launcher)) throw new FileNotFoundException("Falta WiiCompiled Launcher en el paquete integrado.", runtime.Launcher);
                var p = new ProcessStartInfo(runtime.Python) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                p.ArgumentList.Add("-I"); p.ArgumentList.Add("-c"); p.ArgumentList.Add("import sys,ssl,hashlib,zipfile;print(sys.version);print('Embedded runtime OK')");
                using var child = Process.Start(p)!; Console.Write(child.StandardOutput.ReadToEnd()); Console.Error.Write(child.StandardError.ReadToEnd()); child.WaitForExit(); return child.ExitCode;
            }
            if (args.Contains("--iso"))
            {
                string? Get(string key) { var i = Array.IndexOf(args, key); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
                var options = new BuildOptions(Get("--iso")!, Get("--install-dir") ?? throw new ArgumentException("Falta --install-dir"), args.Contains("--no-desktop") ? null : Get("--desktop-dir") ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Get("--cache-dir"), Get("--language") ?? "es", int.TryParse(Get("--jobs"), out var jobs) ? Math.Clamp(jobs, 1, 16) : 0, args.Contains("--offline"));
                using var runtime = new RuntimeFiles(); runtime.Prepare(); using var runner = new BuildRunner();
                return runner.Run(runtime, options, Console.WriteLine, CancellationToken.None).GetAwaiter().GetResult();
            }
            ApplicationConfiguration.Initialize(); Application.Run(new BuilderForm()); return 0;
        }
        catch (Exception error)
        {
            if (args.Length > 0) Console.Error.WriteLine(error);
            else MessageBox.Show(error.Message, "Mario Kart Wii PC Builder", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}

internal sealed class BuilderForm : Form
{
    private static readonly string[] LanguageCodes = ["es", "en", "fr", "de", "it", "nl", "cs", "fi", "ru", "tr", "es-419", "ca", "gl", "eu", "and_ES"];
    private readonly TextBox iso = new() { ReadOnly = true, PlaceholderText = "Selecciona tu imagen de Mario Kart Wii PAL (RMCP01)" };
    private readonly TextBox destination = new() { Text = @"%LOCALAPPDATA%\MarioKartWiiPC\Game" };
    private readonly ComboBox language = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox interfaceLanguage = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly CheckBox desktop = new() { Text = "Crear acceso directo de WiiCompiled Launcher en el escritorio", Checked = true, AutoSize = true };
    private readonly CheckBox details = new() { Text = "Mostrar detalles", AutoSize = true };
    private readonly Label status = new() { AutoSize = false, Text = "Selecciona tu disco para empezar.", ForeColor = Color.FromArgb(45, 70, 85) };
    private readonly ProgressBar progress = new();
    private readonly RichTextBox log = new() { ReadOnly = true, Visible = false, BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(238, 244, 248), Font = new Font("Consolas", 9) };
    private readonly Button install = new() { Text = "Compilar e instalar", BackColor = Color.FromArgb(0, 133, 190), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
    private readonly Button cancel = new() { Text = "Cancelar", Enabled = false };
    private readonly Button launch = new() { Text = "Abrir el juego", Visible = false };
    private readonly Button selectIso = new() { Text = "Elegir imagen…" };
    private readonly Button selectFolder = new() { Text = "Cambiar carpeta…" };
    private readonly Button addLauncher = new() { Text = "Añadir / actualizar Launcher", BackColor = Color.FromArgb(230, 239, 245), FlatStyle = FlatStyle.Flat };
    private CancellationTokenSource? cancellation;
    private BuildRunner? runner;
    private bool running;
    private string? game;

    public BuilderForm()
    {
        SuspendLayout(); AutoScaleDimensions = new SizeF(96f, 96f); AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Mario Kart Wii · PC Builder"; ClientSize = new Size(880, 580); MinimumSize = new Size(896, 619); StartPosition = FormStartPosition.CenterScreen;
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        Font = new Font("Segoe UI", 10); BackColor = Color.White;
        var header = new Panel { Bounds = new Rectangle(0, 0, 880, 110), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
        header.Paint += (_, e) =>
        {
            using var bg = new System.Drawing.Drawing2D.LinearGradientBrush(header.ClientRectangle, Color.FromArgb(0, 111, 171), Color.FromArgb(29, 174, 210), 0f);
            e.Graphics.FillRectangle(bg, header.ClientRectangle);
            using var square = new SolidBrush(Color.FromArgb(38, Color.White));
            for (int y = 0; y < 6; y++) for (int x = 0; x < 12; x++) if ((x + y) % 2 == 0) e.Graphics.FillRectangle(square, header.Width - 240 + x * 24, y * 24 - 16, 24, 24);
        };
        var title = new Label { Text = "Mario Kart Wii · PC Builder", Font = new Font("Segoe UI", 23, FontStyle.Bold), AutoSize = true, ForeColor = Color.White, BackColor = Color.Transparent, Location = new Point(28, 20) };
        var subtitle = new Label { Text = "Tu disco. Tu compilación para Windows.", AutoSize = true, ForeColor = Color.White, BackColor = Color.Transparent, Location = new Point(32, 70) };
        var interfaceLanguageLabel = new Label
        {
            Text = "Idioma de la interfaz",
            AutoSize = true,
            ForeColor = Color.White,
            BackColor = Color.Transparent,
            Location = new Point(650, 16)
        };

        interfaceLanguage.Items.AddRange(["Espa\u00F1ol", "English"]);
        interfaceLanguage.Bounds = new Rectangle(650, 42, 190, 30);
        interfaceLanguage.SelectedIndex = BuilderLocalization.IsEnglish ? 1 : 0;

        header.Controls.Add(title);
        header.Controls.Add(subtitle);
        header.Controls.Add(interfaceLanguageLabel);
        header.Controls.Add(interfaceLanguage);
        Controls.Add(header);
        void Add(Control c, int x, int y, int w, int h) { c.Bounds = new Rectangle(x, y, w, h); Controls.Add(c); }
        Add(new Label { Text = "1   Imagen del juego", Font = new Font(Font, FontStyle.Bold) }, 32, 135, 750, 24);
        Add(iso, 32, 165, 630, 30); Add(selectIso, 680, 163, 166, 34);
        Add(new Label { Text = "2   Carpeta de instalación", Font = new Font(Font, FontStyle.Bold) }, 32, 220, 750, 24);
        Add(destination, 32, 250, 630, 30); Add(selectFolder, 680, 248, 166, 34);
        Add(new Label { Text = "Idioma inicial" }, 32, 310, 120, 28); Add(language, 160, 307, 175, 30);
        UpdateGameLanguageItems(0);
        Add(desktop, 360, 310, 485, 30);
        Add(new Label { Text = "Se instalarán el juego, Retro Rewind y WiiCompiled Launcher. Tu imagen y tus partidas permanecen en tu PC.\nNecesita Windows x64 con AVX2, Internet y 20 GiB libres para compilar.\n15 idiomas revisados. Cambio de idioma inmediato desde el juego.", ForeColor = Color.DimGray }, 32, 355, 540, 56);
        Add(addLauncher, 590, 358, 256, 42);
        Add(status, 32, 418, 814, 42); Add(progress, 32, 465, 814, 12);
        Add(details, 32, 502, 175, 28); Add(install, 596, 495, 250, 42); Add(cancel, 462, 495, 120, 42); Add(launch, 596, 495, 250, 42);
        Add(log, 32, 550, 814, 180);
        var credit = new Label { Text = "Basado en WiiCompiled y Retro Rewind · No incluye el juego", AutoSize = true, ForeColor = Color.Gray, Location = new Point(32, 549) };
        Controls.Add(credit);
        details.CheckedChanged += (_, _) => { log.Visible = details.Checked; credit.Visible = !details.Checked; ClientSize = new Size(ClientSize.Width, (int)Math.Round((details.Checked ? 755 : 580) * DeviceDpi / 96f)); };
        selectIso.Click += (_, _) => { using var dialog = new OpenFileDialog { Filter = BuilderLocalization.T("Imagen de Wii|*.iso;*.wbfs;*.rvz"), CheckFileExists = true, Title = BuilderLocalization.T("Selecciona tu Mario Kart Wii PAL") }; if (dialog.ShowDialog(this) == DialogResult.OK) iso.Text = dialog.FileName; };
        selectFolder.Click += (_, _) => { using var dialog = new FolderBrowserDialog { Description = BuilderLocalization.T("Carpeta para el juego y los archivos de compilaci\u00F3n"), UseDescriptionForTitle = true }; if (dialog.ShowDialog(this) == DialogResult.OK) destination.Text = dialog.SelectedPath; };
        install.Click += async (_, _) => await Install();
        addLauncher.Click += async (_, _) => await AddOrUpdateLauncher();
        cancel.Click += (_, _) => { cancellation?.Cancel(); status.Text = BuilderLocalization.T("Deteniendo la compilaci\u00F3n\u2026"); };
        launch.Click += (_, _) => { if (game is not null) Process.Start(new ProcessStartInfo(game) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(game) }); };
        FormClosing += (_, e) => { if (running) { cancellation?.Cancel(); runner?.Cancel(); } };

        interfaceLanguage.SelectedIndexChanged += (_, _) =>
        {
            bool useEnglish = interfaceLanguage.SelectedIndex == 1;
            if (useEnglish == BuilderLocalization.IsEnglish) return;

            int selectedGameLanguage = language.SelectedIndex;

            BuilderLocalization.SetLanguage(useEnglish);
            BuilderLocalization.TranslateControlTree(this);

            iso.PlaceholderText = BuilderLocalization.T(
                "Selecciona tu imagen de Mario Kart Wii PAL (RMCP01)");

            UpdateGameLanguageItems(selectedGameLanguage);
        };

        BuilderLocalization.TranslateControlTree(this);

        iso.PlaceholderText = BuilderLocalization.T(
            "Selecciona tu imagen de Mario Kart Wii PAL (RMCP01)");
        ResumeLayout(performLayout: true);
    }

    private void UpdateGameLanguageItems(int selectedIndex)
    {
        language.BeginUpdate();

        try
        {
            language.Items.Clear();
            language.Items.AddRange(BuilderLocalization.GameLanguageNames);

            language.SelectedIndex =
                selectedIndex >= 0 && selectedIndex < language.Items.Count
                    ? selectedIndex
                    : 0;
        }
        finally
        {
            language.EndUpdate();
        }
    }

    private void Output(string line)
    {
        if (IsDisposed || !IsHandleCreated) return;

        try
        {
            BeginInvoke((Action)(() =>
            {
                if (log.TextLength > 150000) log.Clear();
                log.AppendText(line + Environment.NewLine);

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;

                    if (!ProgressProtocol.TryGetStage(root, out var stage) || stage is null)
                        return;

                    if (root.TryGetProperty("percent", out var percentElement) &&
                        percentElement.TryGetInt32(out int percent))
                    {
                        progress.Style = ProgressBarStyle.Continuous;
                        progress.Value = Math.Clamp(percent, 0, 100);
                    }
                    else if (stage is "compile" or "translate-base" or "translate-retro" or "configure" or "shards")
                    {
                        progress.Style = ProgressBarStyle.Marquee;
                    }

                    if (root.TryGetProperty("message", out var messageElement) &&
                        messageElement.ValueKind == JsonValueKind.String)
                    {
                        status.Text = BuilderLocalization.Progress(
                            stage,
                            messageElement.GetString() ?? string.Empty);
                    }

                    if (stage == "complete")
                        game = root.GetProperty("game_exe").GetString();
                }
                catch (JsonException)
                {
                }
            }));
        }
        catch (InvalidOperationException)
        {
        }
    }

    private async Task Install()
    {
        if (!File.Exists(iso.Text)) { status.Text = BuilderLocalization.T("Selecciona una imagen ISO, WBFS o RVZ antes de continuar."); return; }
        if (!Avx2.IsSupported) { status.Text = BuilderLocalization.T("Esta compilaci\u00F3n necesita un procesador x64 con AVX2."); return; }
        running = true; install.Enabled = addLauncher.Enabled = false; cancel.Enabled = true; selectIso.Enabled = selectFolder.Enabled = destination.Enabled = language.Enabled = interfaceLanguage.Enabled = desktop.Enabled = false;
        cancellation = new CancellationTokenSource(); runner = new BuildRunner();
        var options = new BuildOptions(iso.Text, destination.Text, null, Language: LanguageCodes[language.SelectedIndex]);
        try
        {
            status.Text = BuilderLocalization.T("Preparando el instalador\u2026"); using var runtime = new RuntimeFiles(); await Task.Run(runtime.Prepare);
            var code = await runner.Run(runtime, options, Output, cancellation.Token);
            if (code == 0)
            {
                string gameRoot = Environment.ExpandEnvironmentVariables(destination.Text);
                string launcherPath = LauncherIntegration.Install(runtime.Launcher, gameRoot);
                string shortcutStatus;
                try { shortcutStatus = LauncherIntegration.CreateShortcuts(launcherPath, desktop.Checked); }
                catch (Exception shortcutError) { shortcutStatus = BuilderLocalization.T("Launcher instalado; no se pudieron crear los accesos directos: ") + shortcutError.Message; }
                game = launcherPath;
                status.Text = BuilderLocalization.T("Listo. El juego y WiiCompiled Launcher están instalados. ") + BuilderLocalization.T(shortcutStatus);
                progress.Style = ProgressBarStyle.Continuous; progress.Value = 100;
                install.Visible = false; launch.Text = BuilderLocalization.T("Abrir WiiCompiled Launcher"); launch.Visible = true;
            }
            else { status.Text += BuilderLocalization.T("  Los detalles están en la carpeta .mkwii-builder de la instalación."); details.Checked = true; }
        }
        catch (OperationCanceledException) { status.Text = BuilderLocalization.T("Compilación cancelada. Puedes volver a intentarlo; las descargas se conservan."); }
        catch (Exception error) { status.Text = BuilderLocalization.T(error.Message); details.Checked = true; }
        finally
        {
            running = false; runner.Dispose(); runner = null; cancellation.Dispose(); cancellation = null; cancel.Enabled = false; install.Enabled = addLauncher.Enabled = true;
            selectIso.Enabled = selectFolder.Enabled = destination.Enabled = language.Enabled = interfaceLanguage.Enabled = desktop.Enabled = true;
            if (progress.Style == ProgressBarStyle.Marquee) { progress.Style = ProgressBarStyle.Continuous; progress.Value = 0; }
        }
    }
    private async Task AddOrUpdateLauncher()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = BuilderLocalization.T("Selecciona la carpeta existente de Mario Kart Wii PC (la que contiene GameData y Mario Kart Wii.exe)."),
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        if (!LauncherIntegration.IsCompatibleExistingInstallation(dialog.SelectedPath, out string reason))
        {
            MessageBox.Show(this, BuilderLocalization.T(reason), BuilderLocalization.T("Instalación no compatible"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        running = true;
        install.Enabled = addLauncher.Enabled = false;
        selectIso.Enabled = selectFolder.Enabled = destination.Enabled = language.Enabled = interfaceLanguage.Enabled = desktop.Enabled = false;
        try
        {
            status.Text = BuilderLocalization.T("Preparando WiiCompiled Launcher…");
            using var runtime = new RuntimeFiles();
            await Task.Run(runtime.PrepareLauncher);
            string launcherPath = LauncherIntegration.Install(runtime.Launcher, dialog.SelectedPath);
            string shortcutStatus;
            try { shortcutStatus = LauncherIntegration.CreateShortcuts(launcherPath, desktop.Checked); }
            catch (Exception shortcutError) { shortcutStatus = BuilderLocalization.T("Launcher instalado; no se pudieron crear los accesos directos: ") + shortcutError.Message; }
            status.Text = BuilderLocalization.T("WiiCompiled Launcher se añadió correctamente. ") + BuilderLocalization.T(shortcutStatus);
            MessageBox.Show(this,
                BuilderLocalization.T("WiiCompiled Launcher se instaló en la carpeta existente. No se recompiló el juego ni se modificaron GameData, UserData, Config.toml o Retro Rewind."),
                BuilderLocalization.T("Launcher instalado"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            status.Text = BuilderLocalization.T("No se pudo añadir WiiCompiled Launcher: ") + ex.Message;
            MessageBox.Show(this, BuilderLocalization.T(ex.Message), BuilderLocalization.T("No se pudo instalar el Launcher"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            running = false;
            install.Enabled = addLauncher.Enabled = true;
            selectIso.Enabled = selectFolder.Enabled = destination.Enabled = language.Enabled = interfaceLanguage.Enabled = desktop.Enabled = true;
        }
    }

}
