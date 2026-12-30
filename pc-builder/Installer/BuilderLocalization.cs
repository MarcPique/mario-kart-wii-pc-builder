using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace MkwiiPcBuilder;

internal static class BuilderLocalization
{
    private static readonly string SettingsDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MarioKartWiiPC",
        "Builder");

    private static readonly string SettingsFile =
        Path.Combine(SettingsDirectory, "interface-language.txt");

    private static bool english = LoadLanguage();

    public static bool IsEnglish => english;

    private static readonly Dictionary<string, string> English =
        new(StringComparer.Ordinal)
    {
        ["Idioma de la interfaz"] = "Interface language",
        ["Tu disco. Tu compilación para Windows."] = "Your disc. Your Windows build.",
        ["1   Imagen del juego"] = "1   Game image",
        ["2   Carpeta de instalación"] = "2   Installation folder",
        ["Idioma inicial"] = "Game language",
        ["Crear acceso directo de WiiCompiled Launcher en el escritorio"] =
            "Create a WiiCompiled Launcher desktop shortcut",
        ["Mostrar detalles"] = "Show details",
        ["Selecciona tu disco para empezar."] = "Select your game disc to get started.",
        ["Compilar e instalar"] = "Build and install",
        ["Cancelar"] = "Cancel",
        ["Abrir el juego"] = "Open game",
        ["Elegir imagen…"] = "Browse for image...",
        ["Cambiar carpeta…"] = "Change folder...",
        ["Añadir / actualizar Launcher"] = "Add / update Launcher",
        ["Se instalarán el juego, Retro Rewind y WiiCompiled Launcher. Tu imagen y tus partidas permanecen en tu PC.\nNecesita Windows x64 con AVX2, Internet y 20 GiB libres para compilar.\n15 idiomas revisados. Cambio de idioma inmediato desde el juego."] =
            "Mario Kart Wii, Retro Rewind and WiiCompiled Launcher will be installed. Your disc image and saved games stay on your PC.\nRequires Windows x64 with AVX2, an Internet connection and 20 GiB of free space.\n15 reviewed game languages. Change the game language instantly from within the game.",
        ["Basado en WiiCompiled y Retro Rewind · No incluye el juego"] =
            "Based on WiiCompiled and Retro Rewind · Game not included",
        ["Imagen de Wii|*.iso;*.wbfs;*.rvz"] =
            "Wii image|*.iso;*.wbfs;*.rvz",
        ["Selecciona tu Mario Kart Wii PAL"] =
            "Select your PAL Mario Kart Wii image",
        ["Carpeta para el juego y los archivos de compilación"] =
            "Folder for the game and build files",
        ["Deteniendo la compilación…"] = "Stopping the build...",
        ["Compilando el juego para Windows. Puede tardar varios minutos…"] =
            "Building the Windows game. This may take several minutes...",
        ["Preparando y traduciendo localmente tu juego…"] =
            "Preparing and translating your game locally...",
        ["Selecciona una imagen ISO, WBFS o RVZ antes de continuar."] =
            "Select an ISO, WBFS or RVZ image before continuing.",
        ["Esta compilación necesita un procesador x64 con AVX2."] =
            "This build requires an x64 processor with AVX2.",
        ["Preparando el instalador…"] = "Preparing the installer...",
        ["Preparando WiiCompiled Launcher…"] = "Preparing WiiCompiled Launcher...",
        ["Launcher instalado; no se pudieron crear los accesos directos: "] =
            "Launcher installed; shortcuts could not be created: ",
        ["Selecciona tu imagen de Mario Kart Wii PAL (RMCP01)"] =
            "Select your PAL Mario Kart Wii image (RMCP01)",
        ["Listo. El juego y WiiCompiled Launcher están instalados. "] =
            "Done. The game and WiiCompiled Launcher are installed. ",
        ["Abrir WiiCompiled Launcher"] = "Open WiiCompiled Launcher",
        ["  Los detalles están en la carpeta .mkwii-builder de la instalación."] =
            " Details are available in the installation's .mkwii-builder folder.",
        ["Compilación cancelada. Puedes volver a intentarlo; las descargas se conservan."] =
            "Build cancelled. You can try again; downloaded files have been kept.",
        ["Instalación no compatible"] = "Unsupported installation",
        ["Selecciona la carpeta existente de Mario Kart Wii PC (la que contiene GameData y Mario Kart Wii.exe)."] =
            "Select the existing Mario Kart Wii PC folder (the one containing GameData and Mario Kart Wii.exe).",
        ["WiiCompiled Launcher se añadió correctamente. "] =
            "WiiCompiled Launcher was added successfully. ",
        ["WiiCompiled Launcher se instaló en la carpeta existente. No se recompiló el juego ni se modificaron GameData, UserData, Config.toml o Retro Rewind."] =
            "WiiCompiled Launcher was installed in the existing folder. The game was not rebuilt, and GameData, UserData, Config.toml and Retro Rewind were not modified.",
        ["Launcher instalado"] = "Launcher installed",
        ["No se pudo añadir WiiCompiled Launcher: "] =
            "Could not add WiiCompiled Launcher: ",
        ["No se pudo instalar el Launcher"] = "Could not install Launcher",
        ["Accesos directos del menú Inicio y del escritorio creados."] =
            "Start Menu and Desktop shortcuts created.",
        ["Acceso directo del menú Inicio creado."] =
            "Start Menu shortcut created.",
        ["El manifiesto del paquete está vacío."] = "The payload manifest is empty.",
        ["Ruta de paquete inválida"] = "Invalid payload path",
        ["Ruta fuera del paquete"] = "Path is outside the payload",
        ["La carpeta del juego no existe: "] = "The game folder does not exist: ",
        ["La carpeta del juego no puede ser un enlace simbólico o junction."] =
            "The game folder cannot be a symbolic link or junction.",
        ["Falta WiiCompiled Launcher en el paquete."] =
            "WiiCompiled Launcher is missing from the payload.",
        ["La carpeta seleccionada no existe."] =
            "The selected folder does not exist.",
        ["La carpeta seleccionada es un enlace o junction y no se modificará."] =
            "The selected folder is a link or junction and will not be modified.",
        ["No se encontró una instalación compatible. Se necesita el ejecutable del juego, GameData, RetroRewind.exe y RetroRewind6 con Code.pul y version.txt."] =
            "No compatible installation was found. The game executable, GameData, RetroRewind.exe and RetroRewind6 containing Code.pul and version.txt are required.",
        ["La instalación contiene un enlace o junction en una ruta necesaria. No se modificó nada."] =
            "The installation contains a link or junction in a required path. Nothing was changed.",
        ["No se pudo iniciar el compilador"] =
            "Could not start the build process.",
        ["Extrayendo el toolkit verificado..."] =
            "Extracting verified build tools...",
        ["Validando y extrayendo tu imagen del juego..."] =
            "Validating and extracting your game image...",
        ["Traduciendo localmente el código de tu disco..."] =
            "Translating your game disc locally...",
        ["Compilando el juego para Windows. Puede tardar varios minutos..."] =
            "Compiling the Windows game. This may take several minutes...",
        ["Preparando menús e idiomas a partir de tu disco..."] =
            "Preparing game menus and language files from your disc...",
        ["Publicando el juego y creando el EXE del escritorio..."] =
            "Publishing the game and creating the desktop executable...",
        ["Instalación terminada. Tu juego se ha compilado localmente."] =
            "Installation complete. Your game was built locally.",
        ["La compilación falló. Consulta .mkwii-builder\\builder.log para obtener detalles."] =
            "The build failed. See .mkwii-builder\\builder.log for details.",
        ["Preparando el juego localmente..."] =
            "Preparing your game locally...",
        ["Configurando la compilación nativa..."] =
            "Configuring the native build...",
        ["Preparando los recursos gráficos..."] =
            "Preparing graphics assets...",
        ["Instalando los archivos del juego..."] =
            "Installing game files..."
    };

    private static readonly Dictionary<string, string> Spanish =
        BuildReverseDictionary();

    private static Dictionary<string, string> BuildReverseDictionary()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var pair in English)
        {
            if (!result.TryAdd(pair.Value, pair.Key))
                throw new InvalidOperationException(
                    "Duplicate English localization entry: " + pair.Value);
        }

        return result;
    }

    private static bool LoadLanguage()
    {
        try
        {
            return File.Exists(SettingsFile) &&
                File.ReadAllText(SettingsFile).Trim()
                    .Equals("en", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    public static void SetLanguage(bool useEnglish)
    {
        english = useEnglish;

        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(
                SettingsFile,
                english ? "en" : "es",
                new UTF8Encoding(false));
        }
        catch
        {
            // The language switch still works for this session
            // if Windows prevents saving the preference.
        }
    }

    public static string T(string value)
    {
        if (english)
            return English.TryGetValue(value, out var translated)
                ? translated : value;

        return Spanish.TryGetValue(value, out var original)
            ? original : value;
    }

    public static void TranslateControlTree(Control parent)
    {
        if (parent is not ComboBox && !string.IsNullOrEmpty(parent.Text))
            parent.Text = T(parent.Text);

        foreach (Control child in parent.Controls)
            TranslateControlTree(child);
    }

    public static string[] GameLanguageNames =>
        english
            ?
            [
                "Spanish", "English", "French", "German", "Italian",
                "Dutch", "Czech", "Finnish", "Russian", "Turkish",
                "Latin American Spanish", "Catalan", "Galician",
                "Basque", "Andalusian Spanish"
            ]
            :
            [
                "Español", "English", "Français", "Deutsch", "Italiano",
                "Nederlands", "Čeština", "Suomi", "Русский", "Türkçe",
                "Español (Latinoamérica)", "Català", "Galego",
                "Euskara", "Andalûh"
            ];

    public static string Progress(string stage, string message)
    {
        if (stage == "download")
            return message;

        if (stage == "retro")
        {
            const string prefix = "Preparando Retro Rewind ";

            if (message.StartsWith(prefix, StringComparison.Ordinal))
            {
                string version = message.Substring(prefix.Length).TrimEnd('.');
                return english
                    ? $"Preparing Retro Rewind {version}..."
                    : message;
            }
        }


        if (stage == "error")
            return T(message);

        string spanish = stage switch
        {
            "toolkit" => "Extrayendo el toolkit verificado...",
            "disc" => "Validando y extrayendo tu imagen del juego...",
            "graphics" => "Preparando los recursos gráficos...",
            "translate" => "Traduciendo localmente el código de tu disco...",
            "translate-base" or "translate-retro" or "manifest" or
            "data-init" or "shards" => "Preparando el juego localmente...",
            "configure" => "Configurando la compilación nativa...",
            "compile" => "Compilando el juego para Windows. Puede tardar varios minutos...",
            "assets" => "Preparando menús e idiomas a partir de tu disco...",
            "install" => "Publicando el juego y creando el EXE del escritorio...",
            "complete" => "Instalación terminada. Tu juego se ha compilado localmente.",
            _ => message
        };

        return T(spanish);
    }
}