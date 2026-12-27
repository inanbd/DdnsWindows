using System.Diagnostics.CodeAnalysis;

namespace DdnsWindows.Core.Updates;

/// <summary>A version such as 1.2.3 or 1.2.3-beta.1, ordered the way semantic versioning defines it.</summary>
public sealed record ReleaseVersion(int Major, int Minor, int Patch, string Prerelease = "") : IComparable<ReleaseVersion>
{
    /// <summary>Accepts tags too, so "v1.2.3" and "1.2.3" are the same.</summary>
    public static bool TryParse(string? text, [NotNullWhen(true)] out ReleaseVersion? version)
    {
        version = null;
        var value = (text ?? "").Trim().TrimStart('v', 'V').Split('+')[0];
        var parts = value.Split('-', 2);
        var numbers = parts[0].Split('.');
        if (numbers.Length is < 2 or > 3)
        {
            return false;
        }

        var parsed = new int[3];
        for (var i = 0; i < numbers.Length; i++)
        {
            if (!int.TryParse(numbers[i], System.Globalization.NumberStyles.None, null, out parsed[i]))
            {
                return false;
            }
        }

        version = new ReleaseVersion(parsed[0], parsed[1], parsed[2], parts.Length == 2 ? parts[1] : "");
        return true;
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var numbers = (Major, Minor, Patch).CompareTo((other.Major, other.Minor, other.Patch));
        return numbers != 0 ? numbers : ComparePrerelease(Prerelease, other.Prerelease);
    }

    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (Prerelease.Length == 0 ? "" : "-" + Prerelease);

    private static int ComparePrerelease(string left, string right)
    {
        // The finished version is newer than its previews.
        if (left.Length == 0 || right.Length == 0)
        {
            return right.Length.CompareTo(left.Length);
        }

        var a = left.Split('.');
        var b = right.Split('.');
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            var result = (int.TryParse(a[i], out var x), int.TryParse(b[i], out var y)) switch
            {
                (true, true) => x.CompareTo(y),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a[i], b[i]),
            };
            if (result != 0)
            {
                return result;
            }
        }

        return a.Length.CompareTo(b.Length);
    }
}
