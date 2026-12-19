using System.IO.Compression;
using TorpediaModdingTerminal.Core.Models;

namespace TorpediaModdingTerminal.Core.Services;

/// <summary>
/// Handles clean installation of mods from .zip archives (or folders) into Mods\&lt;id&gt;\,
/// automatically locating mod.toml even when nested inside wrapper folders, protecting against
/// Zip-Slip path traversal, and cleanly deleting installed mods without touching source archives.
/// </summary>
public static class ModInstallerService
{
    public static InstallResult InstallFromZip(string zipPath, string modsDirectory)
    {
        if (!File.Exists(zipPath))
            return Fail($"Archive not found: '{zipPath}'.");

        string tempRoot = Path.Combine(Path.GetTempPath(), "TorpediaModdingTerminal_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            ExtractZipSafely(zipPath, tempRoot);

            string? modRoot = FindModRoot(tempRoot);
            if (modRoot == null)
                return Fail("Could not find a 'mod.toml' file inside this zip archive.");

            return InstallFromFolderInternal(modRoot, modsDirectory);
        }
        catch (InvalidDataException)
        {
            return Fail("The selected file is not a valid zip archive.");
        }
        catch (Exception ex)
        {
            return Fail($"Failed installing zip archive: {ex.Message}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    public static InstallResult InstallFromFolder(string sourceFolder, string modsDirectory)
    {
        if (!Directory.Exists(sourceFolder))
            return Fail($"Folder not found: '{sourceFolder}'.");

        string? modRoot = FindModRoot(sourceFolder);
        if (modRoot == null)
            return Fail("Could not find a 'mod.toml' file in the selected folder.");

        return InstallFromFolderInternal(modRoot, modsDirectory);
    }

    /// <summary>
    /// Deletes an installed mod folder from Mods\ (never touching any original zip archive).
    /// Refuses to delete 'core' or any folder outside modsDirectory.
    /// </summary>
    public static (bool Success, string Message) DeleteInstalledMod(ModInfo mod, string modsDirectory)
    {
        if (mod.IsCore)
            return (false, "The base game 'Core' pack cannot be deleted.");

        if (string.IsNullOrWhiteSpace(mod.DirectoryPath) || !Directory.Exists(mod.DirectoryPath))
            return (false, $"Mod folder was already removed: '{mod.DirectoryPath}'.");

        string fullModsRoot = Path.GetFullPath(modsDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                              + Path.DirectorySeparatorChar;
        string fullTarget = Path.GetFullPath(mod.DirectoryPath);

        if (!fullTarget.StartsWith(fullModsRoot, StringComparison.OrdinalIgnoreCase))
            return (false, "Refusing to delete a folder outside the configured Mods directory.");

        try
        {
            Directory.Delete(fullTarget, recursive: true);
            return (true, $"Deleted '{mod.Name}' from the Mods folder.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not delete '{mod.Name}': {ex.Message}");
        }
    }

    private static InstallResult InstallFromFolderInternal(string modRoot, string modsDirectory)
    {
        if (!ModScannerAndManifest.TryReadModInfo(modRoot, out ModInfo info, out string error))
            return Fail(error);

        if (info.IsCore)
            return Fail("A mod cannot use the reserved ID 'core'.");

        string safeFolderName = SanitizeFolderName(info.Id);
        Directory.CreateDirectory(modsDirectory);
        string destDir = Path.Combine(modsDirectory, safeFolderName);
        string fullSource = Path.GetFullPath(modRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string fullDest = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (fullSource.Equals(fullDest, StringComparison.OrdinalIgnoreCase))
        {
            ModScannerAndManifest.TryReadModInfo(destDir, out ModInfo existing, out _);
            return new InstallResult
            {
                Success = true,
                ReplacedExisting = false,
                InstalledMod = existing,
                Message = $"'{existing.Name}' is already installed in {Path.Combine("Mods", safeFolderName)}.",
            };
        }

        bool replaced = false;

        try
        {
            if (Directory.Exists(destDir))
            {
                replaced = true;
                Directory.Delete(destDir, recursive: true);
            }

            CopyDirectory(modRoot, destDir);

            // Re-read metadata from final installed location so DirectoryPath points to Mods\<id>
            ModScannerAndManifest.TryReadModInfo(destDir, out ModInfo installed, out _);
            return new InstallResult
            {
                Success = true,
                ReplacedExisting = replaced,
                InstalledMod = installed,
                Message = replaced
                    ? $"Updated '{installed.Name}' (v{installed.Version}) in {Path.Combine("Mods", safeFolderName)}."
                    : $"Installed '{installed.Name}' (v{installed.Version}) to {Path.Combine("Mods", safeFolderName)}.",
            };
        }
        catch (Exception ex)
        {
            return Fail($"Failed copying mod files to '{destDir}': {ex.Message}");
        }
    }

    /// <summary>
    /// Locates the shallowest directory containing mod.toml (handles zips packaged with an extra wrapper folder).
    /// </summary>
    private static string? FindModRoot(string rootDir)
    {
        if (File.Exists(Path.Combine(rootDir, "mod.toml")))
            return rootDir;

        var candidates = Directory.GetFiles(rootDir, "mod.toml", SearchOption.AllDirectories)
            .OrderBy(p => p.Length)
            .ToArray();

        return candidates.Length > 0 ? Path.GetDirectoryName(candidates[0]) : null;
    }

    private static void ExtractZipSafely(string zipPath, string destinationRoot)
    {
        string fullDestRoot = Path.GetFullPath(destinationRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                              + Path.DirectorySeparatorChar;

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            // Normalize Windows-style backslashes inside zips so archives extract cleanly on Linux/macOS too.
            string normalizedEntry = entry.FullName.Replace('\\', '/');
            string destPath = Path.GetFullPath(Path.Combine(destinationRoot, normalizedEntry));
            if (!destPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Refused unsafe path in zip archive: '{entry.FullName}'.");

            if (string.IsNullOrEmpty(entry.Name) || normalizedEntry.EndsWith('/'))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }

            string? parent = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            entry.ExtractToFile(destPath, overwrite: true);
        }
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (string file in Directory.GetFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (string subDir in Directory.GetDirectories(sourceDir))
        {
            CopyDirectory(subDir, Path.Combine(destDir, Path.GetFileName(subDir)));
        }
    }

    private static string SanitizeFolderName(string id)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        return new string(id.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }

    private static InstallResult Fail(string message) => new()
    {
        Success = false,
        Message = message,
    };
}
