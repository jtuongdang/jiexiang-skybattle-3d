using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace SkyBattle3D.Network;

/// <summary>Semantic release ordering shared by the API and exported game.</summary>
public sealed record ReleaseVersion(Version Core, string[] Prerelease) : IComparable<ReleaseVersion>
{
    private static readonly Regex Pattern = new(
        @"\Av?(?<core>(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?:-(?<pre>[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*))?\z",
        RegexOptions.CultureInvariant);

    public static ReleaseVersion? Parse(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 100) return null;
        var match = Pattern.Match(value);
        if (!match.Success || !Version.TryParse(match.Groups["core"].Value, out var core)) return null;
        string[] identifiers = match.Groups["pre"].Success ? match.Groups["pre"].Value.Split('.') : Array.Empty<string>();
        return identifiers.Any(id => id.Length > 1 && id[0] == '0' && id.All(char.IsAsciiDigit))
            ? null : new(core, identifiers);
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other == null) return 1;
        int order = Core.CompareTo(other.Core);
        if (order != 0) return order;
        if (Prerelease.Length == 0 || other.Prerelease.Length == 0)
            return (Prerelease.Length == 0).CompareTo(other.Prerelease.Length == 0);
        for (int i = 0; i < Math.Min(Prerelease.Length, other.Prerelease.Length); i++)
        {
            string left = Prerelease[i], right = other.Prerelease[i];
            bool numericLeft = left.All(char.IsAsciiDigit), numericRight = right.All(char.IsAsciiDigit);
            if (numericLeft != numericRight) return numericLeft ? -1 : 1;
            if (numericLeft && left.Length != right.Length) return left.Length.CompareTo(right.Length);
            order = string.CompareOrdinal(left, right);
            if (order != 0) return order;
        }
        return Prerelease.Length.CompareTo(other.Prerelease.Length);
    }
}
