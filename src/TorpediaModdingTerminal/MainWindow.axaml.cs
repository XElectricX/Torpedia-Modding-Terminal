using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using TorpediaModdingTerminal.Core.Models;
using TorpediaModdingTerminal.Core.Services;

namespace TorpediaModdingTerminal;

public sealed partial class MainWindow : Window
{
    private readonly ObservableCollection<ModRowViewModel> _rows = new();
    private TerminalSettings _settings = new();
    private SemVersion? _gameVersion;
    private TorpedoLoaderState _loaderState = TorpedoLoaderState.NotInstalled;
    private bool _suppressAutoSave;

    public MainWindow()
    {
        InitializeComponent();

        ModsListBox.ItemsSource = _rows;
        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);

        _settings = TerminalPathsAndSettings.LoadOrCreate();
        AutoEnableCheck.IsChecked = _settings.AutoEnableOnInstall;

        RefreshAll();
    }

    private void RefreshAll(string? selectModId = null, string? statusMessage = null)
    {
        _suppressAutoSave = true;
        try
        {
            selectModId ??= (ModsListBox.SelectedItem as ModRowViewModel)?.Id;

            _gameVersion = GameVersionDetector.DetectGameVersion(_settings.GameDirectory);
            _loaderState = TerminalPathsAndSettings.DetectTorpedoLoaderState(_settings.GameDirectory);

            UpdateHeaderStatus();

            List<ManagedMod> mods = ModScannerAndManifest.ScanAll(
                _settings.GameDirectory,
                _settings.ModsDirectory,
                _settings.ManifestPath,
                _gameVersion,
                _loaderState);

            _rows.Clear();
            foreach (ManagedMod mod in mods)
            {
                _rows.Add(new ModRowViewModel(mod, OnRowEnabledChanged));
            }

            ModRowViewModel? toSelect = selectModId != null
                ? _rows.FirstOrDefault(r => r.Id.Equals(selectModId, StringComparison.OrdinalIgnoreCase))
                : null;
            ModsListBox.SelectedItem = toSelect ?? _rows.FirstOrDefault();

            UpdateActionButtons();
            UpdateCounts();
            UpdateInspector(ModsListBox.SelectedItem as ModRowViewModel);

            if (statusMessage != null)
                SetStatus(statusMessage);
            else if (string.IsNullOrWhiteSpace(_settings.GameDirectory))
                SetStatus("Tip: Click 'Game Folder...' to point to your Torpedia installation.");
            else
                SetStatus("Ready. Drag-and-drop any mod .zip onto this window to install it.");
        }
        finally
        {
            _suppressAutoSave = false;
        }
    }

    private void UpdateHeaderStatus()
    {
        GamePathSubtitle.Text = string.IsNullOrWhiteSpace(_settings.GameDirectory)
            ? "Game folder not set — click 'Game Folder...' below."
            : _settings.GameDirectory;

        GameVersionText.Text = _gameVersion is { } gv ? $"v{gv}" : "Unknown";

        (string label, string colorHex) = _loaderState switch
        {
            TorpedoLoaderState.InstalledAhwooIntegrated => ("Online (Ahwoo)", "#47C986"),
            TorpedoLoaderState.InstalledStandalone => ("Online (Standalone)", "#47C986"),
            TorpedoLoaderState.GameUpdateReset => ("Needs Re-install", "#E6AC3E"),
            _ => ("Not Installed", "#A3B9C2"),
        };
        LoaderStatusText.Text = label;
        LoaderLamp.Fill = Brush.Parse(colorHex);
    }

    private void OnRowEnabledChanged(ModRowViewModel row, bool enabled)
    {
        if (_suppressAutoSave)
            return;

        PersistAndRevalidate();
        SetStatus($"{(enabled ? "Enabled" : "Disabled")} '{row.Name}'.");
    }

    private void PersistAndRevalidate()
    {
        var ordered = _rows.Select(r => r.Model).ToList();
        ModScannerAndManifest.ReindexAndValidate(ordered, _gameVersion, _loaderState);
        ModScannerAndManifest.WriteManifest(_settings.ManifestPath, ordered);

        foreach (ModRowViewModel row in _rows)
            row.RefreshDisplay();

        UpdateCounts();
        UpdateInspector(ModsListBox.SelectedItem as ModRowViewModel);
        UpdateActionButtons();
    }

    private void UpdateCounts()
    {
        int total = _rows.Count;
        int enabled = _rows.Count(r => r.Enabled);
        int issues = _rows.Count(r => r.Model.HasErrors);
        ModCountText.Text = issues > 0
            ? $"{enabled} enabled / {total} total  |  {issues} error{(issues == 1 ? "" : "s")}"
            : $"{enabled} enabled / {total} total";
    }

    private void UpdateActionButtons()
    {
        int idx = ModsListBox.SelectedIndex;
        bool isUserMod = idx > 0 && idx < _rows.Count && !_rows[idx].IsCore;

        MoveUpBtn.IsEnabled = isUserMod && idx > 1;
        MoveTopBtn.IsEnabled = isUserMod && idx > 1;
        MoveDownBtn.IsEnabled = isUserMod && idx < _rows.Count - 1;
        DeleteBtn.IsEnabled = isUserMod;
    }

    private void OnModSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtons();
        UpdateInspector(ModsListBox.SelectedItem as ModRowViewModel);
    }

    private void UpdateInspector(ModRowViewModel? row)
    {
        if (row == null)
        {
            EmptySelectionText.IsVisible = true;
            DetailsContent.IsVisible = false;
            return;
        }

        EmptySelectionText.IsVisible = false;
        DetailsContent.IsVisible = true;

        ModInfo info = row.Model.Info;
        DetailName.Text = info.Name;
        DetailMeta.Text = $"ID: {info.Id}  •  v{info.Version}  •  By {(string.IsNullOrWhiteSpace(info.Author) ? "Unknown" : info.Author)}";
        DetailKind.Text = info.IsCore
            ? "Base Game Content"
            : info.HasCodeAssemblies
                ? $"C# Code Mod ({info.CodeAssemblyPaths.Count} {(info.CodeAssemblyPaths.Count == 1 ? "assembly" : "assemblies")}) — Requires Torpedo Loader"
                : $"Data Mod ({info.Assets.Count} XML asset{(info.Assets.Count == 1 ? "" : "s")})";

        DetailDescription.Text = string.IsNullOrWhiteSpace(info.Description)
            ? "No description provided in mod.toml."
            : info.Description;

        // Preview image (optional)
        PreviewBorder.IsVisible = false;
        PreviewImage.Source = null;
        if (!string.IsNullOrWhiteSpace(info.Preview) && !string.IsNullOrWhiteSpace(info.DirectoryPath))
        {
            try
            {
                string previewPath = Path.Combine(info.DirectoryPath, info.Preview.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(previewPath))
                {
                    using FileStream fs = File.OpenRead(previewPath);
                    PreviewImage.Source = new Bitmap(fs);
                    PreviewBorder.IsVisible = true;
                }
            }
            catch
            {
                PreviewBorder.IsVisible = false;
            }
        }

        // Issues & Prerequisite Alerts
        IssuesList.Children.Clear();
        if (row.Model.Issues.Count > 0)
        {
            IssuesBox.IsVisible = true;
            foreach (ModIssue issue in row.Model.Issues)
            {
                bool isErr = issue.Severity == IssueSeverity.Error;
                IssuesList.Children.Add(new TextBlock
                {
                    Text = $"{(isErr ? "●" : "▲")} {issue.Title} — {issue.Detail}",
                    Foreground = Brush.Parse(isErr ? "#FFD6CF" : "#FFE8B3"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }
        else
        {
            IssuesBox.IsVisible = false;
        }

        // Save-Safety Warning Inspection Box (OMITTED when safe!)
        SaveSafetyReport safety = row.Model.SaveSafety;
        if (safety.ShouldShowBadge)
        {
            SaveSafetyBox.IsVisible = true;
            bool highRisk = safety.Level == SaveSafetyLevel.HighRisk;
            SaveSafetyBox.Background = Brush.Parse(highRisk ? "#3D1E18" : "#3A2D15");
            SaveSafetyBox.BorderBrush = Brush.Parse(highRisk ? "#C96452" : "#C8963E");
            SaveSafetyTitle.Text = $"⚠ {safety.ShortLabel.ToUpperInvariant()}";
            SaveSafetyTitle.Foreground = Brush.Parse(highRisk ? "#FFD1C7" : "#FFE09C");
            SaveSafetyConfidence.Text = $"Confidence: {safety.Confidence}";
            SaveSafetySummary.Text = safety.Summary;

            SaveSafetyFindings.Children.Clear();
            foreach (string finding in safety.Findings)
            {
                SaveSafetyFindings.Children.Add(new TextBlock
                {
                    Text = $"• {finding}",
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 11.8,
                    Foreground = Brush.Parse("#F0E6D2"),
                });
            }

            SaveSafetyAccuracy.Text = $"Accuracy note: {safety.AccuracyNote}";
        }
        else
        {
            SaveSafetyBox.IsVisible = false;
        }

        // Relations section (required_game_version, requires, optional, incompatible)
        RelationsList.Children.Clear();
        bool anyRel = false;

        if (!info.RequiredGameVersion.IsEmpty)
        {
            anyRel = true;
            RelationsList.Children.Add(MakeRelationRow("Game Version", info.RequiredGameVersion.ToString(), "#A3B9C2"));
        }

        if (info.HasCodeAssemblies)
        {
            anyRel = true;
            string loaderColor = _loaderState is TorpedoLoaderState.InstalledStandalone or TorpedoLoaderState.InstalledAhwooIntegrated
                ? "#47C986"
                : "#DF5948";
            RelationsList.Children.Add(MakeRelationRow("Prerequisite", "Torpedo Loader (C# runtime)", loaderColor));
        }

        var byId = _rows.ToDictionary(r => r.Id, StringComparer.OrdinalIgnoreCase);

        foreach (ModRelation req in info.Requires)
        {
            anyRel = true;
            bool ok = byId.TryGetValue(req.ModId, out ModRowViewModel? target) && target.Enabled;
            RelationsList.Children.Add(MakeRelationRow("Requires", req.ToString(), ok ? "#47C986" : "#DF5948"));
        }

        foreach (ModRelation opt in info.Optional)
        {
            anyRel = true;
            RelationsList.Children.Add(MakeRelationRow("Optional", opt.ToString(), "#A3B9C2"));
        }

        foreach (ModRelation inc in info.Incompatible)
        {
            anyRel = true;
            bool conflict = byId.TryGetValue(inc.ModId, out ModRowViewModel? target) && row.Enabled && target.Enabled;
            RelationsList.Children.Add(MakeRelationRow("Incompatible", inc.ToString(), conflict ? "#DF5948" : "#A3B9C2"));
        }

        RelationsSection.IsVisible = anyRel;
    }

    private static TextBlock MakeRelationRow(string kind, string text, string colorHex) => new()
    {
        Text = $"{kind}: {text}",
        Foreground = Brush.Parse(colorHex),
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
    };

    private void OnMoveUpClicked(object? sender, RoutedEventArgs e) => MoveSelected(-1);
    private void OnMoveDownClicked(object? sender, RoutedEventArgs e) => MoveSelected(+1);

    private void OnMoveTopClicked(object? sender, RoutedEventArgs e)
    {
        int idx = ModsListBox.SelectedIndex;
        if (idx <= 1 || idx >= _rows.Count)
            return;

        ModRowViewModel item = _rows[idx];
        _rows.Move(idx, 1);
        ModsListBox.SelectedItem = item;
        PersistAndRevalidate();
        SetStatus($"Moved '{item.Name}' to top of user load order.");
    }

    private void MoveSelected(int delta)
    {
        int idx = ModsListBox.SelectedIndex;
        int target = idx + delta;
        if (idx <= 0 || target <= 0 || target >= _rows.Count)
            return;

        ModRowViewModel item = _rows[idx];
        _rows.Move(idx, target);
        ModsListBox.SelectedItem = item;
        PersistAndRevalidate();
        SetStatus($"Moved '{item.Name}' to position {target:D2}.");
    }

    private async void OnDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (ModsListBox.SelectedItem is not ModRowViewModel row || row.IsCore)
            return;

        string body =
            $"Remove '{row.Name}' from your Torpedia Mods folder?\n\n" +
            $"Deleted folder:\n{row.Model.Info.DirectoryPath}\n\n" +
            "Your original downloaded .zip archive will NOT be touched.";

        var dialog = new ConfirmDialog("Delete Installed Mod", body, "Delete Mod");
        await dialog.ShowDialog(this);
        if (!dialog.Confirmed)
            return;

        (bool ok, string msg) = ModInstallerService.DeleteInstalledMod(row.Model.Info, _settings.ModsDirectory);
        if (ok)
        {
            _rows.Remove(row);
            PersistAndRevalidate();
        }
        SetStatus(msg);
    }

    private async void OnInstallZipClicked(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select a Torpedia mod .zip archive",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Zip Archives") { Patterns = ["*.zip"] },
            ],
        });

        foreach (IStorageFile file in files)
        {
            string? path = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                InstallZipPath(path);
        }
    }

    private async void OnInstallFolderClicked(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select a mod folder (containing mod.toml)",
            AllowMultiple = false,
        });

        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            InstallFolderPath(path);
    }

    private async void OnSelectGameFolderClicked(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select your Torpedia game folder",
            AllowMultiple = false,
        });

        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            if (!TerminalPathsAndSettings.IsValidGameDirectory(path))
            {
                SetStatus("Selected folder does not appear to contain Torpedia.");
                return;
            }

            _settings.GameDirectory = path;
            TerminalPathsAndSettings.Save(_settings);
            RefreshAll(statusMessage: $"Game folder set to '{path}'.");
        }
    }

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnWindowDrop(object? sender, DragEventArgs e)
    {
        if (!e.Data.Contains(DataFormats.Files))
            return;

        IEnumerable<IStorageItem>? items = e.Data.GetFiles();
        if (items == null)
            return;

        foreach (IStorageItem item in items)
        {
            string? path = item.TryGetLocalPath();
            if (string.IsNullOrEmpty(path))
                continue;

            if (Directory.Exists(path))
                InstallFolderPath(path);
            else if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                InstallZipPath(path);
            else
                SetStatus($"Skipped unsupported file: '{Path.GetFileName(path)}' (drop a .zip or mod folder).");
        }
    }

    private void InstallZipPath(string zipPath)
    {
        InstallResult result = ModInstallerService.InstallFromZip(zipPath, _settings.ModsDirectory);
        ApplyInstallResult(result);
    }

    private void InstallFolderPath(string folderPath)
    {
        InstallResult result = ModInstallerService.InstallFromFolder(folderPath, _settings.ModsDirectory);
        ApplyInstallResult(result);
    }

    private void ApplyInstallResult(InstallResult result)
    {
        if (!result.Success || result.InstalledMod == null)
        {
            SetStatus($"Install failed: {result.Message}");
            return;
        }

        string id = result.InstalledMod.Id;
        RefreshAll(selectModId: id);

        if (_settings.AutoEnableOnInstall)
        {
            ModRowViewModel? added = _rows.FirstOrDefault(r => r.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (added != null && !added.Enabled && added.CanToggle)
            {
                added.Enabled = true;
                SetStatus($"{result.Message} (Auto-enabled)");
                return;
            }
        }

        SetStatus(result.Message);
    }

    private void OnAutoEnableChanged(object? sender, RoutedEventArgs e)
    {
        _settings.AutoEnableOnInstall = AutoEnableCheck.IsChecked == true;
        TerminalPathsAndSettings.Save(_settings);
    }

    private void OnRefreshClicked(object? sender, RoutedEventArgs e) =>
        RefreshAll(statusMessage: "Refreshed mods, dependencies, and Torpedo Loader status.");

    private void OnOpenModsFolderClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_settings.ModsDirectory);
            OpenInFileExplorer(_settings.ModsDirectory);
        }
        catch (Exception ex)
        {
            SetStatus($"Could not open Mods folder: {ex.Message}");
        }
    }

    private void OnOpenSelectedModFolderClicked(object? sender, RoutedEventArgs e)
    {
        if (ModsListBox.SelectedItem is ModRowViewModel row && Directory.Exists(row.Model.Info.DirectoryPath))
            OpenInFileExplorer(row.Model.Info.DirectoryPath);
    }

    private void OnLaunchClicked(object? sender, RoutedEventArgs e)
    {
        (bool ok, string msg) = GameLauncherService.Launch(_settings.GameDirectory, _loaderState);
        SetStatus(msg);
    }

    private void SetStatus(string message) => StatusTickerText.Text = message;

    private static void OpenInFileExplorer(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
        }
        else if (OperatingSystem.IsMacOS())
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "open",
                ArgumentList = { path },
                UseShellExecute = false,
            });
        }
        else
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "xdg-open",
                ArgumentList = { path },
                UseShellExecute = false,
            });
        }
    }
}
