using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using TorpediaModdingTerminal.Core.Models;

namespace TorpediaModdingTerminal.Core.Services;

/// <summary>
/// Portable settings stored in <c>settings.json</c> right next to the application executable
/// so Torpedia Modding Terminal stays 100% self-contained in a single folder.
/// Delete the app folder to cleanly uninstall the app.
/// </summary>
public sealed class TerminalSettings
{
    public string GameDirectory { get; set; } = string.Empty;
    public string ModsDirectory { get; set; } = string.Empty;
    public string ManifestPath { get; set; } = string.Empty;
    public bool AutoEnableOnInstall { get; set; } = true;
}

public static class TerminalPathsAndSettings
{
    private static readonly byte[] LauncherSignature = Encoding.ASCII.GetBytes("TORPEDO_LOADER_LAUNCHER_SIGNATURE_V1");

    public static string SettingsFilePath => Path.Combine(AppContext.BaseDirectory, "settings.json");

    public static TerminalSettings LoadOrCreate()
    {
        TerminalSettings? settings = null;
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                settings = JsonSerializer.Deserialize<TerminalSettings>(json);
            }
        }
        catch
        {
            settings = null;
        }

        settings ??= new TerminalSettings();

        if (string.IsNullOrWhiteSpace(settings.GameDirectory) || !Directory.Exists(settings.GameDirectory))
            settings.GameDirectory = DetectDefaultGameDirectory();

        string defaultLocalData = DetectDefaultLocalDataDirectory();
        if (string.IsNullOrWhiteSpace(settings.ModsDirectory))
            settings.ModsDirectory = Path.Combine(defaultLocalData, "Mods");

        if (string.IsNullOrWhiteSpace(settings.ManifestPath))
            settings.ManifestPath = Path.Combine(defaultLocalData, "ModManifest.toml");

        return settings;
    }

    public static void Save(TerminalSettings settings)
    {
        try
        {
            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsFilePath, json);
        }
        catch
        {
            // Portable folder may be read-only; ignore persistence error rather than crashing.
        }
    }

    public static string DetectDefaultLocalDataDirectory()
    {
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(documents))
            documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        return Path.Combine(documents, "My Games", "Torpedia");
    }

    public static string DetectDefaultGameDirectory()
    {
        var candidates = new List<string>();

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            candidates.Add(@"C:\Program Files\Ahwoo\Games\Torpedia");
            candidates.Add(@"C:\Program Files (x86)\Ahwoo\Games\Torpedia");

            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(localApp))
                candidates.Add(Path.Combine(localApp, "Ahwoo", "Games", "Torpedia"));

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(userProfile))
                candidates.Add(Path.Combine(userProfile, "Games", "Torpedia"));
        }
        else
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                candidates.Add(Path.Combine(home, "Games", "Torpedia"));
                candidates.Add(Path.Combine(home, ".local", "share", "Torpedia"));
                candidates.Add(Path.Combine(home, "Applications", "Torpedia"));
            }
        }

        foreach (string dir in candidates)
        {
            if (IsValidGameDirectory(dir))
                return dir;
        }

        return string.Empty;
    }

    public static bool IsValidGameDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return false;

        return File.Exists(Path.Combine(dir, "Torpedia.exe")) ||
               File.Exists(Path.Combine(dir, "Torpedia.orig.exe")) ||
               File.Exists(Path.Combine(dir, "Torpedia")) ||
               File.Exists(Path.Combine(dir, "Content", "Core", "mod.toml"));
    }

    public static TorpedoLoaderState DetectTorpedoLoaderState(string? gameDir)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return TorpedoLoaderState.NotInstalled;

        string mainExe = Path.Combine(gameDir, "Torpedia.exe");
        string origExe = Path.Combine(gameDir, "Torpedia.orig.exe");
        string moddedExe = Path.Combine(gameDir, "TorpediaModded.exe");
        string loaderDll = Path.Combine(gameDir, "ModLoader", "TorpediaModLoader.dll");

        bool hasLoaderDll = File.Exists(loaderDll);
        if (!hasLoaderDll)
            return TorpedoLoaderState.NotInstalled;

        bool hasOrig = File.Exists(origExe);
        if (File.Exists(mainExe) && IsLauncherExe(mainExe))
            return hasOrig ? TorpedoLoaderState.InstalledAhwooIntegrated : TorpedoLoaderState.NotInstalled;

        if (hasOrig)
            return TorpedoLoaderState.GameUpdateReset;

        if (File.Exists(moddedExe) || hasLoaderDll)
            return TorpedoLoaderState.InstalledStandalone;

        return TorpedoLoaderState.NotInstalled;
    }

    private static bool IsLauncherExe(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= 0 || fi.Length > 8 * 1024 * 1024)
                return false;

            byte[] data = File.ReadAllBytes(path);
            return data.AsSpan().IndexOf(LauncherSignature) >= 0;
        }
        catch
        {
            return false;
        }
    }
}
