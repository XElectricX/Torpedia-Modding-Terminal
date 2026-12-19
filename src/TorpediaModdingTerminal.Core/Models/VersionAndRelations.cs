using System.Text.RegularExpressions;

namespace TorpediaModdingTerminal.Core.Models;

/// <summary>
/// Represents a simple MAJOR.MINOR.PATCH version matching Torpedia's VersionInfo format.
/// </summary>
public readonly partial record struct SemVersion(int Major, int Minor, int Patch) : IComparable<SemVersion>
{
    [GeneratedRegex(@"^\s*v?(\d+)\.(\d+)\.(\d+)(?:[-+][^\s]*)?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionRegex();

    public static bool TryParse(string? text, out SemVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        Match m = VersionRegex().Match(text);
        if (!m.Success)
            return false;

        if (!int.TryParse(m.Groups[1].Value, out int major) ||
            !int.TryParse(m.Groups[2].Value, out int minor) ||
            !int.TryParse(m.Groups[3].Value, out int patch))
            return false;

        version = new SemVersion(major, minor, patch);
        return true;
    }

    public int CompareTo(SemVersion other)
    {
        int c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        return Patch.CompareTo(other.Patch);
    }

    public static bool operator <(SemVersion a, SemVersion b) => a.CompareTo(b) < 0;
    public static bool operator <=(SemVersion a, SemVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >(SemVersion a, SemVersion b) => a.CompareTo(b) > 0;
    public static bool operator >=(SemVersion a, SemVersion b) => a.CompareTo(b) >= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

/// <summary>
/// Represents Torpedia's mod.toml version range syntax:
/// ">= X.Y.Z", "&lt; X.Y.Z", or ">= X.Y.Z &lt; X.Y.Z".
/// </summary>
public sealed class VersionRange
{
    public SemVersion? MinInclusive { get; init; }
    public SemVersion? MaxExclusive { get; init; }
    public string Raw { get; init; } = string.Empty;

    public bool IsEmpty => MinInclusive is null && MaxExclusive is null;

    public bool IsSatisfiedBy(SemVersion version)
    {
        if (MinInclusive is { } min && version < min)
            return false;
        if (MaxExclusive is { } max && version >= max)
            return false;
        return true;
    }

    public static bool TryParse(string? text, out VersionRange range)
    {
        range = new VersionRange { Raw = text?.Trim() ?? string.Empty };
        if (string.IsNullOrWhiteSpace(text))
            return true;

        string[] tokens = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        SemVersion? minInc = null;
        SemVersion? maxExc = null;

        for (int i = 0; i < tokens.Length; i++)
        {
            string op = tokens[i];
            if (op == ">=" && i + 1 < tokens.Length && SemVersion.TryParse(tokens[++i], out SemVersion vMin))
            {
                if (minInc is not null) return false;
                minInc = vMin;
            }
            else if (op == "<" && i + 1 < tokens.Length && SemVersion.TryParse(tokens[++i], out SemVersion vMax))
            {
                if (maxExc is not null) return false;
                maxExc = vMax;
            }
            else
            {
                return false;
            }
        }

        range = new VersionRange
        {
            MinInclusive = minInc,
            MaxExclusive = maxExc,
            Raw = text.Trim(),
        };
        return true;
    }

    public override string ToString()
    {
        if (!string.IsNullOrWhiteSpace(Raw))
            return Raw;
        if (MinInclusive is { } min && MaxExclusive is { } max)
            return $">= {min} < {max}";
        if (MinInclusive is { } lo)
            return $">= {lo}";
        if (MaxExclusive is { } hi)
            return $"< {hi}";
        return "any version";
    }
}

/// <summary>
/// Represents a single entry in mod.toml's requires, optional, or incompatible arrays.
/// </summary>
public sealed class ModRelation
{
    public string ModId { get; init; } = string.Empty;
    public VersionRange Range { get; init; } = new();
    public string Raw { get; init; } = string.Empty;

    public static bool TryParse(string? text, out ModRelation relation)
    {
        relation = new ModRelation { Raw = text?.Trim() ?? string.Empty };
        if (string.IsNullOrWhiteSpace(text))
            return false;

        string trimmed = text.Trim();
        int spaceIdx = trimmed.IndexOf(' ');
        if (spaceIdx < 0)
        {
            relation = new ModRelation { ModId = trimmed, Range = new VersionRange(), Raw = trimmed };
            return true;
        }

        string id = trimmed[..spaceIdx].Trim();
        string rangePart = trimmed[(spaceIdx + 1)..].Trim();
        if (string.IsNullOrEmpty(id) || !VersionRange.TryParse(rangePart, out VersionRange range))
            return false;

        relation = new ModRelation { ModId = id, Range = range, Raw = trimmed };
        return true;
    }

    public override string ToString() => Range.IsEmpty ? ModId : $"{ModId} ({Range})";
}
