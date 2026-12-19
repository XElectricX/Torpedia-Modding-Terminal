using System.Text;
using Tomlet;
using Tomlet.Models;
using TorpediaModdingTerminal.Core.Models;

namespace TorpediaModdingTerminal.Core.Services;

/// <summary>
/// Reads mod.toml manifests, reconciles &amp; writes Torpedia's ModManifest.toml,
/// and validates dependencies, load order, conflicts, game version, and Torpedo Loader requirements.
/// </summary>
public static class ModScannerAndManifest
{
    public static bool TryReadModInfo(string modDirectory, out ModInfo info, out string error)
    {
        info = new ModInfo();
        error = string.Empty;

        string tomlPath = Path.Combine(modDirectory, "mod.toml");
        if (!File.Exists(tomlPath))
        {
            error = $"Missing mod.toml in '{modDirectory}'.";
            return false;
        }

        try
        {
            TomlDocument doc = TomlParser.ParseFile(tomlPath);
            string id = ReadString(doc, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                error = $"mod.toml in '{modDirectory}' is missing required field 'id'.";
                return false;
            }

            string name = ReadString(doc, "name");
            if (string.IsNullOrWhiteSpace(name))
                name = id;

            string version = ReadString(doc, "version");
            if (string.IsNullOrWhiteSpace(version))
                version = "0.0.0";

            string reqGameRaw = ReadString(doc, "required_game_version");
            VersionRange.TryParse(reqGameRaw, out VersionRange reqGameRange);

            var requires = ReadRelations(doc, "requires");
            var optional = ReadRelations(doc, "optional");
            var incompatible = ReadRelations(doc, "incompatible");
            var assets = ReadStringList(doc, "assets");

            string assembliesDir = Path.Combine(modDirectory, "Assemblies");
            var codeDlls = Directory.Exists(assembliesDir)
                ? Directory.GetFiles(assembliesDir, "*.dll", SearchOption.TopDirectoryOnly)
                    .Where(p => !p.EndsWith(".resources.dll", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .ToArray()
                : Array.Empty<string>();

            info = new ModInfo
            {
                Id = id,
                Name = name,
                Version = version,
                Author = ReadString(doc, "author"),
                Description = ReadString(doc, "description"),
                Preview = ReadString(doc, "preview"),
                RequiredGameVersionRaw = reqGameRaw,
                RequiredGameVersion = reqGameRange,
                Requires = requires,
                Optional = optional,
                Incompatible = incompatible,
                Assets = assets,
                DirectoryPath = Path.GetFullPath(modDirectory),
                HasCodeAssemblies = codeDlls.Length > 0,
                CodeAssemblyPaths = codeDlls,
            };
            return true;
        }
        catch (Exception ex)
        {
            error = $"Failed parsing '{tomlPath}': {ex.Message}";
            return false;
        }
    }

    public static List<ModManifestEntry> ReadManifest(string manifestPath)
    {
        var entries = new List<ModManifestEntry>();
        if (!File.Exists(manifestPath))
            return entries;

        try
        {
            TomlDocument doc = TomlParser.ParseFile(manifestPath);
            if (!doc.ContainsKey("mods") || doc.GetValue("mods") is not TomlArray modsArray)
                return entries;

            foreach (TomlValue item in modsArray)
            {
                if (item is not TomlTable table)
                    continue;

                string id = table.ContainsKey("id") ? table.GetString("id").Trim() : string.Empty;
                if (string.IsNullOrEmpty(id))
                    continue;

                bool enabled = table.ContainsKey("enabled") && table.GetBoolean("enabled");
                if (!entries.Any(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                    entries.Add(new ModManifestEntry { Id = id, Enabled = enabled });
            }
        }
        catch
        {
            // Return empty; reconciliation will rebuild cleanly
        }

        return entries;
    }

    /// <summary>
    /// Writes ModManifest.toml in Torpedia's native format with 'core' pinned at index 0 and enabled.
    /// </summary>
    public static void WriteManifest(string manifestPath, IEnumerable<ManagedMod> orderedMods)
    {
        string? parent = Path.GetDirectoryName(manifestPath);
        if (!string.IsNullOrEmpty(parent))
            Directory.CreateDirectory(parent);

        var sb = new StringBuilder();
        sb.AppendLine("mods = [");

        // Ensure 'core' is always first and enabled
        sb.AppendLine("\t{ enabled = true, id = \"core\" },");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "core" };
        foreach (ManagedMod mod in orderedMods)
        {
            if (seen.Add(mod.Info.Id))
            {
                string boolStr = mod.Enabled ? "true" : "false";
                sb.AppendLine($"\t{{ enabled = {boolStr}, id = \"{EscapeToml(mod.Info.Id)}\" }},");
            }
        }

        sb.AppendLine("]");

        // Atomic write via temp file to avoid corrupting ModManifest.toml
        string tmpPath = manifestPath + ".tmp";
        File.WriteAllText(tmpPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmpPath, manifestPath, overwrite: true);
    }

    /// <summary>
    /// Scans Core + user Mods folder, reconciles load order with ModManifest.toml, runs save-safety analysis,
    /// and validates prerequisites, load order, conflicts, game version, and Torpedo Loader requirements.
    /// </summary>
    public static List<ManagedMod> ScanAll(
        string? gameDir,
        string? modsDir,
        string? manifestPath,
        SemVersion? gameVersion,
        TorpedoLoaderState loaderState)
    {
        var discovered = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);

        // 1. Core mod
        if (!string.IsNullOrWhiteSpace(gameDir))
        {
            string coreDir = Path.Combine(gameDir, "Content", "Core");
            if (TryReadModInfo(coreDir, out ModInfo coreInfo, out _))
                discovered[coreInfo.Id] = coreInfo;
        }

        // 2. User mods (direct subfolders containing mod.toml)
        if (!string.IsNullOrWhiteSpace(modsDir) && Directory.Exists(modsDir))
        {
            foreach (string subDir in Directory.GetDirectories(modsDir))
            {
                if (TryReadModInfo(subDir, out ModInfo userInfo, out _) && !userInfo.IsCore)
                    discovered.TryAdd(userInfo.Id, userInfo);
            }
        }

        // 3. Reconcile order against ModManifest.toml
        List<ModManifestEntry> manifestEntries = !string.IsNullOrWhiteSpace(manifestPath)
            ? ReadManifest(manifestPath)
            : new List<ModManifestEntry>();

        var result = new List<ManagedMod>();
        var addedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Core always pinned at index 0
        if (discovered.TryGetValue("core", out ModInfo? core))
        {
            result.Add(new ManagedMod
            {
                Info = core,
                Enabled = true,
                LoadIndex = 0,
                SaveSafety = SaveSafetyReport.LikelySafe("Built-in base game content.", "Base game pack."),
            });
            addedIds.Add("core");
        }

        // Existing manifest order
        foreach (ModManifestEntry entry in manifestEntries)
        {
            if (addedIds.Contains(entry.Id) || !discovered.TryGetValue(entry.Id, out ModInfo? info))
                continue;

            result.Add(new ManagedMod
            {
                Info = info,
                Enabled = entry.Enabled,
                LoadIndex = result.Count,
                SaveSafety = SaveSafetyAnalyzer.Analyze(info),
            });
            addedIds.Add(entry.Id);
        }

        // Newly discovered mods (not yet in manifest) default to disabled, matching Torpedia
        foreach (ModInfo info in discovered.Values.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (addedIds.Contains(info.Id))
                continue;

            result.Add(new ManagedMod
            {
                Info = info,
                Enabled = false,
                LoadIndex = result.Count,
                SaveSafety = SaveSafetyAnalyzer.Analyze(info),
            });
            addedIds.Add(info.Id);
        }

        ReindexAndValidate(result, gameVersion, loaderState);
        return result;
    }

    /// <summary>
    /// Re-indexes load order and refreshes all dependency / conflict / version / loader warnings in place.
    /// </summary>
    public static void ReindexAndValidate(
        IList<ManagedMod> mods,
        SemVersion? gameVersion,
        TorpedoLoaderState loaderState)
    {
        for (int i = 0; i < mods.Count; i++)
        {
            mods[i].LoadIndex = i;
            mods[i].Issues.Clear();
        }

        var byId = mods.ToDictionary(m => m.Info.Id, StringComparer.OrdinalIgnoreCase);

        foreach (ManagedMod mod in mods)
        {
            if (mod.Info.IsCore)
                continue;

            // 1. Torpedo Loader prerequisite check for C# code mods
            if (mod.Info.HasCodeAssemblies)
            {
                if (loaderState == TorpedoLoaderState.NotInstalled)
                {
                    mod.Issues.Add(new ModIssue(
                        IssueSeverity.Error,
                        "Requires Torpedo Loader",
                        "This mod contains C# code (Assemblies/*.dll). Without Torpedo Loader installed, its code will not run."));
                }
                else if (loaderState == TorpedoLoaderState.GameUpdateReset)
                {
                    mod.Issues.Add(new ModIssue(
                        IssueSeverity.Warning,
                        "Torpedo Loader needs re-install",
                        "Torpedia was recently updated and reset Torpedia.exe. Re-run TorpedoLoader-Installer.exe so this C# mod runs again."));
                }
            }

            // 2. Game version compatibility check
            if (!mod.Info.RequiredGameVersion.IsEmpty && gameVersion is { } gv)
            {
                if (!mod.Info.RequiredGameVersion.IsSatisfiedBy(gv))
                {
                    mod.Issues.Add(new ModIssue(
                        IssueSeverity.Warning,
                        "Game version mismatch",
                        $"This mod specifies required_game_version '{mod.Info.RequiredGameVersion}', while your installed Torpedia is v{gv}. It may still work, or it may need an update."));
                }
            }

            // 3. Required prerequisite mods
            foreach (ModRelation req in mod.Info.Requires)
            {
                if (!byId.TryGetValue(req.ModId, out ManagedMod? target))
                {
                    mod.Issues.Add(new ModIssue(
                        IssueSeverity.Error,
                        $"Missing required mod: {req.ModId}",
                        $"'{mod.Info.Name}' requires '{req}' to be installed."));
                    continue;
                }

                if (!req.Range.IsEmpty &&
                    SemVersion.TryParse(target.Info.Version, out SemVersion targetVer) &&
                    !req.Range.IsSatisfiedBy(targetVer))
                {
                    mod.Issues.Add(new ModIssue(
                        IssueSeverity.Error,
                        $"Incompatible version of {target.Info.Name}",
                        $"Requires {req}, but installed version is {target.Info.Version}."));
                }

                if (mod.Enabled && !target.Enabled)
                {
                    mod.Issues.Add(new ModIssue(
                        IssueSeverity.Error,
                        $"Required mod disabled: {target.Info.Name}",
                        $"Enable '{target.Info.Name}' ({target.Info.Id}) so '{mod.Info.Name}' can load."));
                }
                else if (mod.Enabled && target.LoadIndex > mod.LoadIndex)
                {
                    mod.Issues.Add(new ModIssue(
                        IssueSeverity.Error,
                        $"Load order error: {target.Info.Name}",
                        $"Move '{target.Info.Name}' above '{mod.Info.Name}' so it loads first."));
                }
            }

            // 4. Optional mod order/version check
            foreach (ModRelation opt in mod.Info.Optional)
            {
                if (!byId.TryGetValue(opt.ModId, out ManagedMod? target) || !mod.Enabled || !target.Enabled)
                    continue;

                if (!opt.Range.IsEmpty &&
                    SemVersion.TryParse(target.Info.Version, out SemVersion targetVer) &&
                    !opt.Range.IsSatisfiedBy(targetVer))
                {
                    mod.Issues.Add(new ModIssue(
                        IssueSeverity.Warning,
                        $"Optional mod version mismatch: {target.Info.Name}",
                        $"Expects {opt}, found {target.Info.Version}."));
                }

                if (target.LoadIndex > mod.LoadIndex)
                {
                    mod.Issues.Add(new ModIssue(
                        IssueSeverity.Warning,
                        $"Optional load order: {target.Info.Name}",
                        $"Move '{target.Info.Name}' above '{mod.Info.Name}' for full compatibility."));
                }
            }

            // 5. Incompatible conflicts
            foreach (ModRelation inc in mod.Info.Incompatible)
            {
                if (!byId.TryGetValue(inc.ModId, out ManagedMod? target) || !mod.Enabled || !target.Enabled)
                    continue;

                bool matches = inc.Range.IsEmpty ||
                               !SemVersion.TryParse(target.Info.Version, out SemVersion targetVer) ||
                               inc.Range.IsSatisfiedBy(targetVer);
                if (matches)
                {
                    mod.Issues.Add(new ModIssue(
                        IssueSeverity.Error,
                        $"Conflict with {target.Info.Name}",
                        $"'{mod.Info.Name}' is marked incompatible with '{inc}'. Disable one of them."));
                }
            }
        }
    }

    private static string ReadString(TomlDocument doc, string key)
    {
        if (!doc.ContainsKey(key)) return string.Empty;
        try { return doc.GetString(key).Trim(); }
        catch { return string.Empty; }
    }

    private static List<string> ReadStringList(TomlDocument doc, string key)
    {
        var list = new List<string>();
        if (!doc.ContainsKey(key) || doc.GetValue(key) is not TomlArray arr)
            return list;

        foreach (TomlValue v in arr)
        {
            if (v is TomlString s && !string.IsNullOrWhiteSpace(s.Value))
                list.Add(s.Value.Trim());
        }
        return list;
    }

    private static List<ModRelation> ReadRelations(TomlDocument doc, string key)
    {
        var list = new List<ModRelation>();
        foreach (string raw in ReadStringList(doc, key))
        {
            if (ModRelation.TryParse(raw, out ModRelation rel))
                list.Add(rel);
        }
        return list;
    }

    private static string EscapeToml(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
