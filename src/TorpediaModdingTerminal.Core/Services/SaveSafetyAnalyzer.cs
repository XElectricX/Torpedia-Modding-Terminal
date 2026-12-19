using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Xml.Linq;
using TorpediaModdingTerminal.Core.Models;

namespace TorpediaModdingTerminal.Core.Services;

/// <summary>
/// Performs fast, static heuristic analysis on a mod's XML &lt;Defs&gt; and C# Assemblies/*.dll
/// to estimate whether adding or removing the mod mid-save could cause issues.
///
/// Design goals (transparency over false certainty):
///   - Mods that are highly likely safe (UI/input QoL, audio, textures, shaders, balance patches)
///     return <see cref="SaveSafetyLevel.Safe"/> so the UI omits any distracting badge.
///   - Potentially risky mods return exact findings explaining WHY they were flagged, along with
///     an honest Confidence rating and AccuracyNote explaining what static analysis cannot know
///     (such as whether the mod author implemented custom safe-removal or save-migration logic).
/// </summary>
public static class SaveSafetyAnalyzer
{
    private static readonly HashSet<string> PersistentDefTags = new(StringComparer.OrdinalIgnoreCase)
    {
        // Items, resources & gear saved in inventories / world
        "Item", "Resource", "Ingredient", "Food", "FoodQuality", "Ammunition", "Torpedo",
        "Explosive", "NavelMine", "MedKit", "Vitamins", "Bandage", "RepairKit", "Flare",
        "PortableChest", "Equipment", "Weapon", "DivingEquipment", "Barrel", "Pile",
        "MessageBottle", "CoinStrongbox", "ResearchBeacon", "Pod", "Raft", "Ballast", "Mineable",

        // Hull, devices & structures saved on vessels/bases
        "Hull", "HullCorner", "HullMaterial", "Wall", "Door", "Hatch", "Airlock", "DockingPort",
        "Ladder", "HullLadder", "Railing", "Pillar", "Pole", "AttachPoint", "Iceberg",
        "Propulsion", "SolidFuelEngine", "DieselEngine", "Reactor", "ManualGenerator", "Battery",
        "BallastTank", "FlotationTank", "DivingPlane", "Sail", "ManualHelm", "Helm", "Light",
        "TorchLantern", "Beam", "EscapePod", "WaterRemovalDevice", "WaterPump", "RaftLauncher",
        "BallastLauncher", "Winch", "ChainSegment", "WinchClamp", "Anchor", "CargoBasket", "Chest",
        "StowPoint", "Refrigerator", "TrashCan", "Bed", "ManufacturingDevice", "Stove",
        "BarrelCrackingBench", "FishingStation", "ExtinguisherStation", "FireExtinguisher",
        "FirstAidStation", "OxygenStation", "ChargingStation", "TetherStation", "VesselTerminal",
        "Radar", "Sonar", "TorpedoRack", "TorpedoTube", "DefenceTurret", "Sprinkler",
        "SprinklerPipe", "Pipe", "Cable", "NetworkedThing", "Checkpoint", "MiniSubHanger", "MiniSub", "Buoy",

        // Persistent characters, crew attributes, creatures & missions
        "Human", "Species", "Head", "Body", "Tail", "Fin", "HairStyle", "Underwear", "Wearable",
        "Condition", "Need", "Emotion", "Thought", "Trait", "Skill", "SkillRank", "WorkType",
        "CrewSchedule", "GuestKind", "HostileKind", "ResidentKind", "Cuffs", "Person",
        "Creature", "Shark", "Squid", "Kraken", "Whale", "Dolphin", "Jellyfish", "Lobster", "Crab", "ReefSquid",
        "Vessel", "Port", "PortStructure", "Base", "Wreck", "Scenery",
        "MissionDef", "ScenarioData", "LootTable",
    };

    private static readonly HashSet<string> WorldGenDefTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "WorldSettings", "WorldGenerationData", "TileGenerationData", "TileProfile",
        "Region", "DepthZone", "SeafloorPattern", "TerrainFeature", "PointOfInterest",
        "Cave", "BaseStyle", "BaseRoomKit", "BaseBlueprint", "BaseDepthBand", "HexWorldGenSettings",
    };

    // High-signal Torpedia save/world-generation type names (substring match on full type name)
    private static readonly string[] SaveSystemTypeKeywords =
    [
        "CompressedGameSave",
        "GameSave",
        "SaveManager",
        "TaskSaves",
        "FileManagement",
        "SaveData",
        "VesselSave",
        "WorldSave",
        "ThingSave",
        "StructureSave",
    ];

    private static readonly string[] WorldGenTypeKeywords =
    [
        "WorldGeneration",
        "TileGeneration",
        "WorldGenerator",
        "TerrainGenerator",
    ];

    public static SaveSafetyReport Analyze(ModInfo mod)
    {
        if (mod.IsCore)
            return SaveSafetyReport.LikelySafe("Built-in base game content.", "Base game pack.");

        var addedPersistent = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var removedPersistent = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var touchedWorldGen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var dllSaveRefs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var dllWorldGenRefs = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        bool dllReadFailed = false;

        // 1. Static XML <Defs> scan
        foreach (string relAsset in mod.Assets)
        {
            if (!relAsset.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                continue;

            string fullPath = Path.Combine(mod.DirectoryPath, relAsset.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
                continue;

            ScanXmlFile(fullPath, addedPersistent, removedPersistent, touchedWorldGen);
        }

        // 2. Static .NET DLL metadata scan (does NOT load or execute the DLL)
        foreach (string dllPath in mod.CodeAssemblyPaths)
        {
            if (!ScanDllMetadata(dllPath, dllSaveRefs, dllWorldGenRefs))
                dllReadFailed = true;
        }

        var findings = new List<string>();
        bool hasRemovalRisk = false;
        bool hasAddRisk = false;
        bool hasSaveLogicRisk = false;

        if (addedPersistent.Count > 0)
        {
            hasRemovalRisk = true;
            string sample = FormatTagCounts(addedPersistent);
            findings.Add($"Adds new persistent game content: {sample}. Existing saves that contain these objects may fail to load or lose data if this mod is removed.");
        }

        if (removedPersistent.Count > 0)
        {
            hasAddRisk = true;
            string sample = FormatTagCounts(removedPersistent);
            findings.Add($"Removes or replaces existing persistent definitions: {sample}. Adding this mid-save could break items, structures, or creatures already in your world.");
        }

        if (touchedWorldGen.Count > 0)
        {
            hasAddRisk = true;
            string sample = FormatTagCounts(touchedWorldGen);
            findings.Add($"Modifies world-generation definitions: {sample}. Changes may not appear in already-generated worlds, or may cause inconsistencies mid-save.");
        }

        if (dllSaveRefs.Count > 0)
        {
            hasSaveLogicRisk = true;
            findings.Add($"C# code references save/serialization internals: {string.Join(", ", dllSaveRefs.Take(6))}{(dllSaveRefs.Count > 6 ? ", ..." : "")}.");
        }

        if (dllWorldGenRefs.Count > 0)
        {
            hasAddRisk = true;
            findings.Add($"C# code references world-generation internals: {string.Join(", ", dllWorldGenRefs.Take(6))}{(dllWorldGenRefs.Count > 6 ? ", ..." : "")}.");
        }

        if (dllReadFailed)
        {
            findings.Add("One or more C# DLLs could not be inspected statically (corrupt, unreadable, or non-standard metadata).");
        }

        // Everything clean -> omit badge in UI
        if (findings.Count == 0)
        {
            return SaveSafetyReport.LikelySafe(
                "No persistent def additions, world-generation changes, or save-system hooks detected.",
                mod.HasCodeAssemblies
                    ? "Heuristic scan — static metadata found no save or world-gen references, though C# mods can still change state indirectly at runtime."
                    : "High confidence — mod only adjusts existing settings/values, UI, audio, textures, or shaders.");
        }

        // Build clear, honest risk classification and accuracy note
        SaveSafetyLevel level;
        string shortLabel;
        string summary;
        string confidence;
        string accuracyNote;

        if (hasRemovalRisk && hasSaveLogicRisk)
        {
            level = SaveSafetyLevel.HighRisk;
            shortLabel = "Caution: Save & Removal";
            summary = "Adds persistent content and references Torpedia save systems. Avoid removing (or changing) mid-save without a backup.";
            confidence = "Medium — Heuristic";
            accuracyNote = "Removing newly added definitions or save-data hooks is often unsafe, but this scanner cannot tell whether the mod author included custom safe-removal or save-migration logic.";
        }
        else if (hasRemovalRisk)
        {
            level = SaveSafetyLevel.HighRisk;
            shortLabel = "Caution: Removal";
            summary = "Adds new persistent game objects. Usually okay to add, but risky to remove from an existing save once those objects exist in the world.";
            confidence = "Medium-High (XML scan)";
            accuracyNote = "XML def additions are detected accurately; however, this scanner cannot verify whether the game or mod gracefully strips missing objects if you remove it later.";
        }
        else if (hasSaveLogicRisk)
        {
            level = SaveSafetyLevel.Caution;
            shortLabel = "Caution: Save Logic";
            summary = "C# code touches Torpedia save/serialization internals. Back up your save before adding or removing mid-campaign.";
            confidence = "Low-Medium — Heuristic";
            accuracyNote = "Detected by scanning referenced type names in the DLL without running it. Simply reading save metadata (read-only) can trigger this warning, so check the mod author's description too.";
        }
        else if (hasAddRisk)
        {
            level = SaveSafetyLevel.Caution;
            shortLabel = "Caution: World / Existing Save";
            summary = "Modifies world generation or replaces/removes existing content definitions. Best applied to a new save.";
            confidence = "Medium (static scan)";
            accuracyNote = "Flags XML tags and code references tied to world generation or core content removal; some tweaks may still be harmless mid-save if the author says so.";
        }
        else
        {
            level = SaveSafetyLevel.Caution;
            shortLabel = "Caution: Unverified DLL";
            summary = "A C# assembly could not be statically scanned. Back up your save before toggling mid-campaign.";
            confidence = "Low";
            accuracyNote = "Automated inspection could not read metadata from at least one DLL file.";
        }

        return new SaveSafetyReport
        {
            Level = level,
            ShortLabel = shortLabel,
            Summary = summary,
            Confidence = confidence,
            AccuracyNote = accuracyNote,
            Findings = findings,
        };
    }

    private static void ScanXmlFile(
        string path,
        Dictionary<string, int> addedPersistent,
        Dictionary<string, int> removedPersistent,
        Dictionary<string, int> touchedWorldGen)
    {
        try
        {
            XDocument doc = XDocument.Load(path);
            if (doc.Root == null || !doc.Root.Name.LocalName.Equals("Defs", StringComparison.OrdinalIgnoreCase))
                return;

            foreach (XElement elem in doc.Root.Elements())
            {
                string tag = elem.Name.LocalName;
                bool isAbstract = string.Equals((string?)elem.Attribute("Abstract"), "true", StringComparison.OrdinalIgnoreCase);
                if (isAbstract)
                    continue;

                string modify = ((string?)elem.Attribute("Modify"))?.Trim() ?? string.Empty;

                if (WorldGenDefTags.Contains(tag))
                {
                    Increment(touchedWorldGen, tag);
                }

                if (PersistentDefTags.Contains(tag))
                {
                    if (string.IsNullOrEmpty(modify))
                    {
                        Increment(addedPersistent, tag);
                    }
                    else if (modify.Equals("Remove", StringComparison.OrdinalIgnoreCase) ||
                             modify.Equals("RemoveIfExists", StringComparison.OrdinalIgnoreCase) ||
                             modify.Equals("Replace", StringComparison.OrdinalIgnoreCase) ||
                             modify.Equals("ReplaceIfExists", StringComparison.OrdinalIgnoreCase))
                    {
                        Increment(removedPersistent, tag);
                    }
                    // Modify="Patch" / "PatchIfExists" on persistent defs is intentionally treated as safe.
                }
            }
        }
        catch
        {
            // Malformed XML is reported elsewhere; don't crash save-safety scanning.
        }
    }

    private static bool ScanDllMetadata(
        string dllPath,
        SortedSet<string> saveRefs,
        SortedSet<string> worldGenRefs)
    {
        try
        {
            using var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var pe = new PEReader(fs);
            if (!pe.HasMetadata)
                return true; // Native C/C++ helper DLL — skip cleanly

            MetadataReader md = pe.GetMetadataReader();

            // Check referenced types (TypeReferences)
            foreach (TypeReferenceHandle trh in md.TypeReferences)
            {
                TypeReference tr = md.GetTypeReference(trh);
                string ns = md.GetString(tr.Namespace);
                string name = md.GetString(tr.Name);
                string full = string.IsNullOrEmpty(ns) ? name : $"{ns}.{name}";

                CheckTypeKeyword(full, saveRefs, worldGenRefs);
            }

            // Check HarmonyPatch string literal targets (e.g. [HarmonyPatch("Torpedia.SaveManager", "Save")])
            foreach (CustomAttributeHandle cah in md.CustomAttributes)
            {
                CustomAttribute ca = md.GetCustomAttribute(cah);
                if (ca.Constructor.Kind != HandleKind.MemberReference)
                    continue;

                MemberReference mr = md.GetMemberReference((MemberReferenceHandle)ca.Constructor);
                if (mr.Parent.Kind != HandleKind.TypeReference)
                    continue;

                TypeReference attrType = md.GetTypeReference((TypeReferenceHandle)mr.Parent);
                if (!md.GetString(attrType.Name).Equals("HarmonyPatch", StringComparison.Ordinal))
                    continue;

                // Read ASCII UTF-8 text from the custom attribute value blob to catch string-targeted [HarmonyPatch("...")]
                byte[] blob = md.GetBlobBytes(ca.Value);
                string ascii = System.Text.Encoding.UTF8.GetString(blob);
                foreach (string kw in SaveSystemTypeKeywords)
                {
                    if (ascii.Contains(kw, StringComparison.OrdinalIgnoreCase))
                        saveRefs.Add($"HarmonyPatch({kw})");
                }
                foreach (string kw in WorldGenTypeKeywords)
                {
                    if (ascii.Contains(kw, StringComparison.OrdinalIgnoreCase))
                        worldGenRefs.Add($"HarmonyPatch({kw})");
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CheckTypeKeyword(string fullTypeName, SortedSet<string> saveRefs, SortedSet<string> worldGenRefs)
    {
        if (!fullTypeName.StartsWith("Torpedia", StringComparison.OrdinalIgnoreCase) &&
            !fullTypeName.Contains("GameSave", StringComparison.OrdinalIgnoreCase) &&
            !fullTypeName.Contains("SaveManager", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (string kw in SaveSystemTypeKeywords)
        {
            if (fullTypeName.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                saveRefs.Add(fullTypeName);
                return;
            }
        }

        foreach (string kw in WorldGenTypeKeywords)
        {
            if (fullTypeName.Contains(kw, StringComparison.OrdinalIgnoreCase))
            {
                worldGenRefs.Add(fullTypeName);
                return;
            }
        }
    }

    private static void Increment(Dictionary<string, int> dict, string key)
    {
        dict.TryGetValue(key, out int count);
        dict[key] = count + 1;
    }

    private static string FormatTagCounts(Dictionary<string, int> counts)
    {
        var items = counts
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Take(6)
            .Select(kv => $"{kv.Value} <{kv.Key}>");
        string joined = string.Join(", ", items);
        return counts.Count > 6 ? $"{joined}, ..." : joined;
    }
}
