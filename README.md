# Torpedia Modding Terminal

A lightweight, cross-platform mod manager for **Torpedia** (Windows, Linux, and macOS).

- **Easy install:** Click **+ Install Mod (.zip)**, **Install Folder**, or drag and drop mods right onto the window.
- **Simple load order:** Turn mods on/off and move them **Up**, **Down**, or to **Top**. Changes save automatically.
- **Safety & compatibility checks:** Flags missing requirements, conflicts, game-version mismatches, and mods that need **Torpedo Loader** — plus an optional warning badge when a mod may affect existing saves (safe mods stay clutter-free).
- **Clean & portable:** Delete removes only the installed mod folder (never your downloaded `.zip` or base game files). Everything lives in one folder — delete the folder to uninstall.

---

## Running

1. Download the release for your platform from **Releases** and extract it anywhere.
2. Run **`TorpediaModdingTerminal.exe`** (Windows) or **`TorpediaModdingTerminal`** (Linux/macOS).
3. If your game isn't detected automatically, click **Game Folder...** and choose your Torpedia folder.
4. Click **Launch Torpedia** to play.

> Settings are stored in `settings.json` next to the app (see [`settings.example.json`](settings.example.json) for defaults). To uninstall, delete the app folder — your game, saves, and mods are unaffected.

---

## Developer Info

Built with **Avalonia 11.2.3** (`.NET 8`, `RollForward=LatestMajor`). Requires the **.NET 8 SDK** (or newer) to build from source.

### Technical Highlights
- **Save-safety analyzer (`SaveSafetyAnalyzer.cs`)**: Purely static XML `<Defs>` + `System.Reflection.Metadata` DLL inspection (never executes mod DLLs). Omits badges for likely-safe mods (UI/input QoL, audio, textures, shaders, XML `Modify="Patch"` tweaks); otherwise reports exact findings, confidence level, and an accuracy note.
- **Safe installation (`ModInstallerService.cs`)**: Automatically unwraps nested `mod.toml` folders, normalizes Windows backslash paths inside `.zip` archives on Linux/macOS, guards against Zip-Slip path traversal, and protects against self-overwrite or deleting `core`.
- **Cross-platform game detection & launching**: Streaming bundle signature scan in `GameVersionDetector.cs`, OS-native file explorer integration (`UseShellExecute` / `xdg-open` / `open`), and `DOTNET_STARTUP_HOOKS` / `DOTNET_ReadyToRun=0` launch support.

### Build & Run Tests
```powershell
dotnet build "src/TorpediaModdingTerminal/TorpediaModdingTerminal.csproj" -c Release
dotnet run --project "tests/TorpediaModdingTerminal.Core.Tests/TorpediaModdingTerminal.Core.Tests.csproj" -c Release
```

Optional environment variable for an extra live-install check during tests:
- `TORPEDIA_TEST_GAME_DIR` — path to a real Torpedia folder

### Publish Self-Contained Releases
```bash
# Windows x64
dotnet publish src/TorpediaModdingTerminal/TorpediaModdingTerminal.csproj -c Release -r win-x64 --self-contained true -o dist/TorpediaModdingTerminal-win-x64

# Linux x64
dotnet publish src/TorpediaModdingTerminal/TorpediaModdingTerminal.csproj -c Release -r linux-x64 --self-contained true -o dist/TorpediaModdingTerminal-linux-x64

# macOS Apple Silicon (arm64)
dotnet publish src/TorpediaModdingTerminal/TorpediaModdingTerminal.csproj -c Release -r osx-arm64 --self-contained true -o dist/TorpediaModdingTerminal-osx-arm64
```

### Project Layout
```text
Torpedia-Modding-Terminal/
├── src/
│   ├── TorpediaModdingTerminal.Core/        # UI-agnostic scanning, install, version, loader & save-safety services
│   └── TorpediaModdingTerminal/             # Avalonia 11 desktop UI & Nautical theme
├── tests/
│   └── TorpediaModdingTerminal.Core.Tests/  # Self-contained Core verification suite
├── .github/workflows/release.yml            # Manual cross-platform release workflow
├── third_party/
│   └── SKIA_HARFBUZZ_THIRD_PARTY_NOTICES.txt # Native Skia/HarfBuzz subcomponent notices
├── settings.example.json                    # Default portable settings template
├── THIRD_PARTY_NOTICES.md                   # Complete third-party license notices & texts
├── LICENSE                                  # PolyForm Noncommercial License 1.0.0
└── README.md
```

---

## License

Licensed under the [PolyForm Noncommercial License 1.0.0](LICENSE).
Third-party notices are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
