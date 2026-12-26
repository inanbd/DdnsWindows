using System.Globalization;

namespace DdnsWindows.Core.Providers;

public static class Hostnames
{
    private static readonly IdnMapping Idn = new() { UseStd3AsciiRules = false };

    /// <summary>Lower-cases, trims, removes a trailing dot and converts international names to their ASCII form.</summary>
    public static string Normalize(string hostname)
    {
        var name = hostname.Trim().TrimEnd('.').ToLowerInvariant();
        if (name.Contains("://", StringComparison.Ordinal) || name.Contains('/'))
        {
            throw new FormatException("Enter only the hostname, without http:// or a path.");
        }

        if (!name.Contains('.'))
        {
            throw new FormatException("Enter the full hostname, such as home.example.com.");
        }

        var wildcard = name.StartsWith("*.", StringComparison.Ordinal);
        try
        {
            name = Idn.GetAscii(wildcard ? name[2..] : name);
        }
        catch (ArgumentException)
        {
            throw Invalid(hostname);
        }

        if (name.Length > 253 || name.Split('.').Any(label => !IsValidLabel(label)))
        {
            throw Invalid(hostname);
        }

        return wildcard ? "*." + name : name;
    }

    /// <summary>Finds the zone that contains a hostname, preferring the most specific one.</summary>
    public static T? FindZone<T>(string hostname, IEnumerable<T> zones, Func<T, string> zoneName) where T : class =>
        zones.Where(z => IsInZone(hostname, zoneName(z))).MaxBy(z => zoneName(z).Length);

    public static bool IsInZone(string hostname, string zone) =>
        zone.Length > 0
        && (hostname.Equals(zone, StringComparison.OrdinalIgnoreCase)
            || hostname.EndsWith("." + zone, StringComparison.OrdinalIgnoreCase));

    /// <summary>The part of a hostname before its zone, or "@" for the zone itself.</summary>
    public static string RelativeName(string hostname, string zone) =>
        hostname.Length == zone.Length ? "@" : hostname[..^(zone.Length + 1)];

    /// <summary>The inverse of <see cref="RelativeName"/>.</summary>
    public static string FullName(string relativeName, string zone) =>
        relativeName is "@" or "" ? zone : $"{relativeName}.{zone}";

    private static bool IsValidLabel(string label) =>
        label.Length is > 0 and <= 63
        && label[0] != '-' && label[^1] != '-'
        && label.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static FormatException Invalid(string hostname) => new($"\"{hostname.Trim()}\" is not a valid hostname.");
}
