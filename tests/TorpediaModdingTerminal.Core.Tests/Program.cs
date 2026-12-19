using System.IO.Compression;
using System.Text;
using TorpediaModdingTerminal.Core.Models;
using TorpediaModdingTerminal.Core.Services;

int passed = 0;
void Assert(bool cond, string msg)
{
    if (!cond) throw new Exception($"ASSERT FAILED: {msg}");
    passed++;
    Console.WriteLine($"  [PASS] {msg}");
}

string tempRoot = Path.Combine(Path.GetTempPath(), "TmtCoreTests_" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);

try
{
    Console.WriteLine("=== 1. Version & Relation Parsing ===");
    Assert(SemVersion.TryParse("0.1.6082", out SemVersion vGame) && vGame.Patch == 6082, "Parse SemVersion 0.1.6082");
    Assert(VersionRange.TryParse(">= 0.1.6021 < 0.2.0", out VersionRange vr), "Parse VersionRange >= 0.1.6021 < 0.2.0");
    Assert(vr.IsSatisfiedBy(vGame), "0.1.6082 satisfies >= 0.1.6021 < 0.2.0");
    Assert(!vr.IsSatisfiedBy(new SemVersion(0, 2, 0)), "0.2.0 rejected by < 0.2.0");
    Assert(ModRelation.TryParse("base_lib >= 1.0.0", out ModRelation rel) && rel.ModId == "base_lib", "Parse ModRelation");

    Console.WriteLine("\n=== 2. Synthetic Game Version & Loader Detection ===");
    string mockGameDir = Path.Combine(tempRoot, "MockTorpedia");
    string mockCoreDir = Path.Combine(mockGameDir, "Content", "Core");
    Directory.CreateDirectory(mockCoreDir);
    File.WriteAllText(Path.Combine(mockCoreDir, "mod.toml"),
        """
        id = "core"
        name = "Core"
        version = "0.1.6082"
        author = "RocketWerkz"
        assets = []
        """);

    string mockMainExe = Path.Combine(mockGameDir, "Torpedia.exe");
    string mockOrigExe = Path.Combine(mockGameDir, "Torpedia.orig.exe");
    string mockModdedExe = Path.Combine(mockGameDir, "TorpediaModded.exe");
    string mockLoaderDir = Path.Combine(mockGameDir, "ModLoader");
    string mockLoaderDll = Path.Combine(mockLoaderDir, "TorpediaModLoader.dll");
    byte[] fakeLauncher = Encoding.ASCII.GetBytes("MZ_FAKE_LAUNCHER_TORPEDO_LOADER_LAUNCHER_SIGNATURE_V1");

    File.WriteAllBytes(mockMainExe, [0x4D, 0x5A, 0x00, 0x00]);
    Assert(TerminalPathsAndSettings.IsValidGameDirectory(mockGameDir), "Valid synthetic game directory recognized");
    Assert(GameVersionDetector.DetectGameVersion(mockGameDir) == new SemVersion(0, 1, 6082),
        "Detected version from Content/Core/mod.toml fallback");
    Assert(TerminalPathsAndSettings.DetectTorpedoLoaderState(mockGameDir) == TorpedoLoaderState.NotInstalled,
        "Loader state NotInstalled when ModLoader/ missing");

    Directory.CreateDirectory(mockLoaderDir);
    File.WriteAllBytes(mockLoaderDll, [0x4D, 0x5A, 0x00, 0x00]);
    File.WriteAllBytes(mockModdedExe, fakeLauncher);
    Assert(TerminalPathsAndSettings.DetectTorpedoLoaderState(mockGameDir) == TorpedoLoaderState.InstalledStandalone,
        "Loader state InstalledStandalone detected");

    File.WriteAllBytes(mockOrigExe, [0x4D, 0x5A, 0x00, 0x00]);
    File.WriteAllBytes(mockMainExe, fakeLauncher);
    Assert(TerminalPathsAndSettings.DetectTorpedoLoaderState(mockGameDir) == TorpedoLoaderState.InstalledAhwooIntegrated,
        "Loader state InstalledAhwooIntegrated detected");

    File.WriteAllBytes(mockMainExe, [0x4D, 0x5A, 0x01, 0x02]);
    Assert(TerminalPathsAndSettings.DetectTorpedoLoaderState(mockGameDir) == TorpedoLoaderState.GameUpdateReset,
        "Loader state GameUpdateReset detected after Torpedia.exe overwrite");

    // Optional live game check when TORPEDIA_TEST_GAME_DIR is explicitly set
    string? envGameDir = Environment.GetEnvironmentVariable("TORPEDIA_TEST_GAME_DIR");
    if (!string.IsNullOrWhiteSpace(envGameDir) && Directory.Exists(envGameDir))
    {
        SemVersion? detectedVer = GameVersionDetector.DetectGameVersion(envGameDir);
        Assert(detectedVer != null, $"[Optional] Detected real game version: v{detectedVer}");
        TorpedoLoaderState liveLoader = TerminalPathsAndSettings.DetectTorpedoLoaderState(envGameDir);
        Console.WriteLine($"  [INFO] Live loader state: {liveLoader}");
    }

    Console.WriteLine("\n=== 3. Nested Zip Install, Zip-Slip Guard & Clean Deletion ===");
    string modsDir = Path.Combine(tempRoot, "Mods");
    string manifestPath = Path.Combine(tempRoot, "ModManifest.toml");
    Directory.CreateDirectory(modsDir);

    // Create a zip with double wrapper folders: OuterWrapper/Inner/sample_patch/mod.toml
    string zipPath = Path.Combine(tempRoot, "SamplePatch-v1.0.0.zip");
    using (ZipArchive z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
    {
        void AddEntry(string name, string content)
        {
            var e = z.CreateEntry(name);
            using var w = new StreamWriter(e.Open());
            w.Write(content);
        }

        AddEntry("OuterWrapper/Inner/sample_patch/mod.toml",
            """
            id = "sample_patch"
            name = "Sample Balance Patch"
            version = "1.0.0"
            author = "Tester"
            required_game_version = ">= 0.1.6021"
            assets = ["Data/Tweak.xml"]
            """);
        AddEntry("OuterWrapper/Inner/sample_patch/Data/Tweak.xml",
            """
            <Defs>
              <Resource Id="Uranium" Modify="Patch" Price="55" />
            </Defs>
            """);
    }

    InstallResult inst = ModInstallerService.InstallFromZip(zipPath, modsDir);
    Assert(inst.Success && inst.InstalledMod?.Id == "sample_patch", "Installed nested zip cleanly to Mods/sample_patch");
    Assert(File.Exists(Path.Combine(modsDir, "sample_patch", "mod.toml")), "mod.toml placed at top level of Mods/sample_patch");
    Assert(inst.InstalledMod != null && SaveSafetyAnalyzer.Analyze(inst.InstalledMod).Level == SaveSafetyLevel.Safe,
        "Patch-only XML mod rated Safe (badge omitted)");

    // Zip created with Windows-style backslashes should extract cleanly on every OS
    string winZipPath = Path.Combine(tempRoot, "WindowsSlashes.zip");
    using (ZipArchive z = ZipFile.Open(winZipPath, ZipArchiveMode.Create))
    {
        void AddWinEntry(string name, string content)
        {
            var e = z.CreateEntry(name);
            using var w = new StreamWriter(e.Open());
            w.Write(content);
        }

        AddWinEntry(@"win_mod\mod.toml",
            """
            id = "win_mod"
            name = "Windows Zip Mod"
            version = "1.0.0"
            assets = ["Data/Note.xml"]
            """);
        AddWinEntry(@"win_mod\Data\Note.xml", "<Defs />");
    }
    InstallResult winInst = ModInstallerService.InstallFromZip(winZipPath, modsDir);
    Assert(winInst.Success && File.Exists(Path.Combine(modsDir, "win_mod", "Data", "Note.xml")),
        "Windows-style backslash zip extracted cleanly");
    ModInstallerService.DeleteInstalledMod(winInst.InstalledMod!, modsDir);

    // Zip-Slip path traversal rejection
    string badZip = Path.Combine(tempRoot, "BadZip.zip");
    using (ZipArchive z = ZipFile.Open(badZip, ZipArchiveMode.Create))
    {
        var e = z.CreateEntry("../../escape.txt");
        using var w = new StreamWriter(e.Open());
        w.Write("nope");
    }
    InstallResult badInst = ModInstallerService.InstallFromZip(badZip, modsDir);
    Assert(!badInst.Success, "Zip-Slip traversal archive rejected");

    // Clean delete preserves original zip archive
    (bool delOk, _) = ModInstallerService.DeleteInstalledMod(inst.InstalledMod!, modsDir);
    Assert(delOk, "DeleteInstalledMod succeeded");
    Assert(!Directory.Exists(Path.Combine(modsDir, "sample_patch")), "Installed mod folder removed");
    Assert(File.Exists(zipPath), "Original source .zip archive was NOT touched");

    Console.WriteLine("\n=== 4. Save-Safety Analyzer (Risky Synthetic Mods) ===");

    // Persistent <Item> addition -> HighRisk (Caution: Removal)
    string itemModDir = Path.Combine(modsDir, "new_items_mod");
    Directory.CreateDirectory(Path.Combine(itemModDir, "Data"));
    File.WriteAllText(Path.Combine(itemModDir, "mod.toml"),
        """
        id = "new_items_mod"
        name = "New Items Mod"
        version = "1.0.0"
        requires = ["missing_lib >= 1.0.0"]
        required_game_version = ">= 9.9.9"
        assets = ["Data/Items.xml"]
        """);
    File.WriteAllText(Path.Combine(itemModDir, "Data", "Items.xml"),
        """
        <Defs>
          <Item Id="CustomGadget" />
          <Resource Id="CustomOre" />
        </Defs>
        """);

    // WorldGen modification -> Caution (World / Existing Save)
    string wgModDir = Path.Combine(modsDir, "wg_mod");
    Directory.CreateDirectory(Path.Combine(wgModDir, "Data"));
    File.WriteAllText(Path.Combine(wgModDir, "mod.toml"),
        """
        id = "wg_mod"
        name = "World Gen Tweaker"
        version = "1.0.0"
        incompatible = ["new_items_mod"]
        assets = ["Data/World.xml"]
        """);
    File.WriteAllText(Path.Combine(wgModDir, "Data", "World.xml"),
        """
        <Defs>
          <WorldGenerationData Id="Default" Modify="Patch" />
        </Defs>
        """);

    // C# mod placeholder without Torpedo Loader
    string csModDir = Path.Combine(modsDir, "cs_mod");
    Directory.CreateDirectory(Path.Combine(csModDir, "Assemblies"));
    File.WriteAllText(Path.Combine(csModDir, "mod.toml"),
        """
        id = "cs_mod"
        name = "Dummy Code Mod"
        version = "1.0.0"
        assets = []
        """);
    File.WriteAllBytes(Path.Combine(csModDir, "Assemblies", "Dummy.dll"), [0x4D, 0x5A, 0x00, 0x00]);

    Console.WriteLine("\n=== 5. Manifest Round-Trip & Prerequisite Validation ===");
    var scanned = ModScannerAndManifest.ScanAll(
        mockGameDir, modsDir, manifestPath, new SemVersion(0, 1, 6082), TorpedoLoaderState.NotInstalled);

    ManagedMod itemMod = scanned.First(m => m.Info.Id == "new_items_mod");
    ManagedMod wgMod = scanned.First(m => m.Info.Id == "wg_mod");
    ManagedMod csMod = scanned.First(m => m.Info.Id == "cs_mod");

    Assert(itemMod.SaveSafety.Level == SaveSafetyLevel.HighRisk && itemMod.SaveSafety.ShouldShowBadge,
        "New <Item>/<Resource> mod flagged HighRisk");
    Assert(!string.IsNullOrWhiteSpace(itemMod.SaveSafety.AccuracyNote),
        "HighRisk report includes transparent accuracy note");
    Assert(wgMod.SaveSafety.Level == SaveSafetyLevel.Caution && wgMod.SaveSafety.ShortLabel.Contains("World"),
        "WorldGenerationData mod flagged Caution: World");
    Assert(itemMod.Issues.Any(i => i.Title.Contains("Missing required mod: missing_lib")),
        "Missing prerequisite 'missing_lib' flagged");
    Assert(itemMod.Issues.Any(i => i.Title.Contains("Game version mismatch")),
        "Game version mismatch flagged");
    Assert(csMod.Issues.Any(i => i.Title.Contains("Requires Torpedo Loader")),
        "C# mod without Torpedo Loader flagged");
    Assert(csMod.SaveSafety.Level == SaveSafetyLevel.Caution && csMod.SaveSafety.ShortLabel.Contains("Unverified DLL"),
        "Unreadable DLL flagged Caution: Unverified DLL");

    // Re-installing an already-installed folder onto itself must NOT delete it
    InstallResult selfInst = ModInstallerService.InstallFromFolder(itemModDir, modsDir);
    Assert(selfInst.Success && File.Exists(Path.Combine(itemModDir, "mod.toml")),
        "Installing an already-installed mod folder preserves files");

    // Enable conflicting mods and persist ModManifest.toml
    itemMod.Enabled = true;
    wgMod.Enabled = true;
    ModScannerAndManifest.ReindexAndValidate(scanned, new SemVersion(0, 1, 6082), TorpedoLoaderState.InstalledStandalone);
    Assert(wgMod.Issues.Any(i => i.Title.Contains("Conflict with New Items Mod")),
        "Incompatible conflict flagged when both enabled");
    Assert(!csMod.Issues.Any(i => i.Title.Contains("Requires Torpedo Loader")),
        "Torpedo Loader warning cleared when InstalledStandalone");

    ModScannerAndManifest.WriteManifest(manifestPath, scanned);
    var roundTripped = ModScannerAndManifest.ReadManifest(manifestPath);
    Assert(roundTripped[0].Id == "core" && roundTripped[0].Enabled, "core pinned at index 0 and enabled in ModManifest.toml");
    Assert(roundTripped.Any(e => e.Id == "new_items_mod" && e.Enabled), "Enabled state persisted in ModManifest.toml");

    // Core deletion blocked
    ManagedMod coreMod = scanned.First(m => m.Info.IsCore);
    (bool coreDelOk, _) = ModInstallerService.DeleteInstalledMod(coreMod.Info, modsDir);
    Assert(!coreDelOk, "Core pack deletion refused");

    Console.WriteLine($"\nALL {passed} CORE TESTS PASSED!");
    return 0;
}
finally
{
    if (Directory.Exists(tempRoot))
        Directory.Delete(tempRoot, recursive: true);
}
