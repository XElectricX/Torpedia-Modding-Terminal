using System.Diagnostics;
using System.Runtime.InteropServices;
using TorpediaModdingTerminal.Core.Models;

namespace TorpediaModdingTerminal.Core.Services;

/// <summary>
/// Cross-platform launcher that starts Torpedia directly (modded via Torpedo Loader when installed,
/// or vanilla if Torpedo Loader is absent).
/// </summary>
public static class GameLauncherService
{
    public static (bool Success, string Message) Launch(string? gameDir, TorpedoLoaderState loaderState)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return (false, "Set a valid Torpedia game folder first.");

        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                string moddedExe = Path.Combine(gameDir, "TorpediaModded.exe");
                string mainExe = Path.Combine(gameDir, "Torpedia.exe");

                string target = loaderState != TorpedoLoaderState.NotInstalled && File.Exists(moddedExe)
                    ? moddedExe
                    : mainExe;

                if (!File.Exists(target))
                    return (false, $"Could not find '{target}'.");

                var psi = new ProcessStartInfo
                {
                    FileName = target,
                    WorkingDirectory = gameDir,
                    UseShellExecute = false,
                };

                // Even if Ahwoo updated Torpedia.exe, launching from here still attaches Torpedo Loader if its DLL exists.
                string loaderDll = Path.Combine(gameDir, "ModLoader", "TorpediaModLoader.dll");
                if (target.Equals(mainExe, StringComparison.OrdinalIgnoreCase) && File.Exists(loaderDll))
                {
                    psi.Environment["DOTNET_ReadyToRun"] = "0";
                    psi.Environment["DOTNET_STARTUP_HOOKS"] = loaderDll;
                }

                Process.Start(psi);
                return (true, $"Launched {Path.GetFileName(target)}.");
            }
            else
            {
                string mainBin = Path.Combine(gameDir, "Torpedia");
                string exeFallback = Path.Combine(gameDir, "Torpedia.exe");
                string target = File.Exists(mainBin) ? mainBin : exeFallback;
                if (!File.Exists(target))
                    return (false, $"Could not find Torpedia executable in '{gameDir}'.");

                var psi = new ProcessStartInfo
                {
                    FileName = target,
                    WorkingDirectory = gameDir,
                    UseShellExecute = false,
                };

                string loaderDll = Path.Combine(gameDir, "ModLoader", "TorpediaModLoader.dll");
                if (File.Exists(loaderDll))
                {
                    psi.Environment["DOTNET_ReadyToRun"] = "0";
                    psi.Environment["DOTNET_STARTUP_HOOKS"] = loaderDll;
                }

                Process.Start(psi);
                return (true, $"Launched {Path.GetFileName(target)}.");
            }
        }
        catch (Exception ex)
        {
            return (false, $"Failed launching Torpedia: {ex.Message}");
        }
    }
}
