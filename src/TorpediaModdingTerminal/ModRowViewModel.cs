using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using TorpediaModdingTerminal.Core.Models;

namespace TorpediaModdingTerminal;

/// <summary>
/// Lightweight UI wrapper around <see cref="ManagedMod"/> supporting live checkbox toggling,
/// load-order index updates, issue lamps, and save-safety badge visibility.
/// </summary>
public sealed class ModRowViewModel : INotifyPropertyChanged
{
    public ManagedMod Model { get; }
    private readonly Action<ModRowViewModel, bool> _onEnabledChanged;

    public ModRowViewModel(ManagedMod model, Action<ModRowViewModel, bool> onEnabledChanged)
    {
        Model = model;
        _onEnabledChanged = onEnabledChanged;
    }

    public string Id => Model.Info.Id;
    public string Name => Model.Info.Name;
    public string VersionText => $"v{Model.Info.Version}";
    public string AuthorText => string.IsNullOrWhiteSpace(Model.Info.Author) ? "Unknown author" : Model.Info.Author;
    public bool IsCore => Model.Info.IsCore;
    public bool CanToggle => !Model.Info.IsCore;
    public bool IsCodeMod => Model.Info.HasCodeAssemblies;
    public string IndexText => Model.LoadIndex.ToString("D2");

    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Info.IsCore || Model.Enabled == value)
                return;
            Model.Enabled = value;
            OnPropertyChanged();
            _onEnabledChanged(this, value);
        }
    }

    // Status indicator lamp (shown only when there is an error or warning)
    public bool ShowIssueLamp => Model.HasErrors || Model.HasWarnings;
    public IBrush IssueLampBrush => Model.HasErrors
        ? Brush.Parse("#DF5948")
        : Brush.Parse("#E6AC3E");
    public string IssueTooltip => Model.Issues.Count == 0
        ? string.Empty
        : string.Join("\n", Model.Issues.Select(i => $"• {i.Title}: {i.Detail}"));

    // Save-safety badge: OMITTED entirely when Level == SaveSafetyLevel.Safe!
    public bool ShowSaveSafetyBadge => Model.SaveSafety.ShouldShowBadge;
    public string SaveSafetyBadgeText => $"⚠ {Model.SaveSafety.ShortLabel}";
    public IBrush SaveSafetyBadgeBg => Model.SaveSafety.Level == SaveSafetyLevel.HighRisk
        ? Brush.Parse("#4D231C")
        : Brush.Parse("#473517");
    public IBrush SaveSafetyBadgeBorder => Model.SaveSafety.Level == SaveSafetyLevel.HighRisk
        ? Brush.Parse("#C96452")
        : Brush.Parse("#C9973E");
    public IBrush SaveSafetyBadgeFg => Model.SaveSafety.Level == SaveSafetyLevel.HighRisk
        ? Brush.Parse("#FFD5CD")
        : Brush.Parse("#FFE4A3");

    public void RefreshDisplay()
    {
        OnPropertyChanged(nameof(IndexText));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(ShowIssueLamp));
        OnPropertyChanged(nameof(IssueLampBrush));
        OnPropertyChanged(nameof(IssueTooltip));
        OnPropertyChanged(nameof(ShowSaveSafetyBadge));
        OnPropertyChanged(nameof(SaveSafetyBadgeText));
        OnPropertyChanged(nameof(SaveSafetyBadgeBg));
        OnPropertyChanged(nameof(SaveSafetyBadgeBorder));
        OnPropertyChanged(nameof(SaveSafetyBadgeFg));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));
}
