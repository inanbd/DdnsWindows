using DdnsWindows.Core.Models;

namespace DdnsWindows.App.ViewModels;

public enum Tone
{
    Neutral,
    Good,
    Warning,
    Bad,
}

/// <summary>Turns service data into words.</summary>
internal static class Display
{
    public static string Family(RecordType type) => type == RecordType.A ? "IPv4" : "IPv6";

    public static string Ago(DateTimeOffset time)
    {
        var elapsed = DateTimeOffset.Now - time;
        return elapsed.TotalMinutes < 1 ? "just now"
            : elapsed.TotalHours < 1 ? Count((int)elapsed.TotalMinutes, "minute") + " ago"
            : elapsed.TotalDays < 1 ? Count((int)elapsed.TotalHours, "hour") + " ago"
            : elapsed.TotalDays < 30 ? Count((int)elapsed.TotalDays, "day") + " ago"
            : "on " + time.LocalDateTime.ToShortDateString();
    }

    public static string Until(DateTimeOffset time)
    {
        var remaining = time - DateTimeOffset.Now;
        return remaining.TotalSeconds < 45 ? "in a few seconds"
            : remaining.TotalMinutes < 60 ? "in " + Count((int)Math.Round(remaining.TotalMinutes, MidpointRounding.AwayFromZero), "minute")
            : "in " + Count((int)Math.Round(remaining.TotalHours, MidpointRounding.AwayFromZero), "hour");
    }

    public static string Count(int number, string noun) => number == 1 ? $"1 {noun}" : $"{number} {noun}s";

    public static Tone Tone(RecordHealth health) => health switch
    {
        RecordHealth.Ok => ViewModels.Tone.Good,
        RecordHealth.Error or RecordHealth.Blocked => ViewModels.Tone.Bad,
        RecordHealth.Pending => ViewModels.Tone.Warning,
        _ => ViewModels.Tone.Neutral,
    };

    public static string Describe(RecordTypeStatus status) => status.Health switch
    {
        RecordHealth.Ok => status.ChangedAt is { } changed ? $"Up to date, last changed {Ago(changed)}" : "Up to date",
        RecordHealth.Error => status.RetryAt is { } retry ? $"{status.Error} Trying again {Until(retry)}." : status.Error ?? "",
        RecordHealth.Blocked => $"{status.Error} Updates are paused until you fix this or choose Update now.",
        RecordHealth.Pending => "Waiting for the first update",
        _ => "Turned off",
    };
}
