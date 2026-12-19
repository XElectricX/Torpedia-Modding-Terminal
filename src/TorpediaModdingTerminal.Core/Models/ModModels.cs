namespace TorpediaModdingTerminal.Core.Models;

public enum IssueSeverity
{
    Warning,
    Error,
}

public sealed record ModIssue(IssueSeverity Severity, string Title, string Detail);

public enum SaveSafetyLevel
{
    /// <summary>
    /// Highly likely safe to add or remove mid-save. The UI omits the warning badge entirely.
    /// </summary>
    Safe,

    /// <summary>
    /// May cause issues when adding or removing mid-save. The UI shows an inspectable warning badge.
    /// </summary>
    Caution,

    /// <summary>
    /// Strong static indicator of mid-save risk (e.g., new persistent defs or save-file hooks).
    /// </summary>
    HighRisk,
}

public sealed class SaveSafetyReport
{
    public SaveSafetyLevel Level { get; init; } = SaveSafetyLevel.Safe;
    public string ShortLabel { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string Confidence { get; init; } = "High";
    public string AccuracyNote { get; init; } = string.Empty;
    public IReadOnlyList<string> Findings { get; init; } = Array.Empty<string>();

    public bool ShouldShowBadge => Level != SaveSafetyLevel.Safe;

    public static SaveSafetyReport LikelySafe(string summary, string accuracyNote) => new()
    {
        Level = SaveSafetyLevel.Safe,
        Summary = summary,
        Confidence = "High",
        AccuracyNote = accuracyNote,
    };
}

public enum TorpedoLoaderState
{
    NotInstalled,
    InstalledStandalone,
    InstalledAhwooIntegrated,
    GameUpdateReset,
}

public sealed class ModInfo
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Version { get; init; } = "0.0.0";
    public string Author { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Preview { get; init; } = string.Empty;
    public string RequiredGameVersionRaw { get; init; } = string.Empty;
    public VersionRange RequiredGameVersion { get; init; } = new();
    public IReadOnlyList<ModRelation> Requires { get; init; } = Array.Empty<ModRelation>();
    public IReadOnlyList<ModRelation> Optional { get; init; } = Array.Empty<ModRelation>();
    public IReadOnlyList<ModRelation> Incompatible { get; init; } = Array.Empty<ModRelation>();
    public IReadOnlyList<string> Assets { get; init; } = Array.Empty<string>();
    public string DirectoryPath { get; init; } = string.Empty;
    public bool IsCore => string.Equals(Id, "core", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the mod folder contains one or more C# DLLs under Assemblies/.
    /// Such mods require Torpedo Loader in order for their code to run.
    /// </summary>
    public bool HasCodeAssemblies { get; init; }
    public IReadOnlyList<string> CodeAssemblyPaths { get; init; } = Array.Empty<string>();
}

public sealed class ModManifestEntry
{
    public string Id { get; set; } = string.Empty;
    public bool Enabled { get; set; }
}

public sealed class ManagedMod
{
    public ModInfo Info { get; init; } = new();
    public bool Enabled { get; set; }
    public int LoadIndex { get; set; }
    public SaveSafetyReport SaveSafety { get; set; } = SaveSafetyReport.LikelySafe("", "");
    public List<ModIssue> Issues { get; } = new();

    public bool HasErrors => Issues.Any(i => i.Severity == IssueSeverity.Error);
    public bool HasWarnings => Issues.Any(i => i.Severity == IssueSeverity.Warning);
}

public sealed class InstallResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public ModInfo? InstalledMod { get; init; }
    public bool ReplacedExisting { get; init; }
}
