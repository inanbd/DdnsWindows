using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DdnsWindows.Core.Ipc;
using DdnsWindows.Core.Models;

namespace DdnsWindows.App.ViewModels;

/// <summary>One of the two address cards at the top of the window.</summary>
public sealed partial class AddressCard(string label) : ObservableObject
{
    public string Label { get; } = label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAddress))]
    [NotifyCanExecuteChangedFor(nameof(CopyCommand))]
    public partial string? Address { get; private set; }

    [ObservableProperty]
    public partial string Text { get; private set; } = "Checking…";

    [ObservableProperty]
    public partial string Detail { get; private set; } = "";

    public bool HasAddress => Address is not null;

    public void Update(AddressStatus? status)
    {
        Address = status?.Address;
        Text = status?.Address ?? (status is null ? "Unknown" : status.Error is null ? "Checking…" : "Not available");
        Detail = status switch
        {
            { Address: not null, Error: { } error } => $"{error} This is the last known address.",
            { Address: not null, ChangedAt: { } changed } => $"Since {changed.LocalDateTime:g}",
            { Error: { } error } => error,
            _ => "",
        };
    }

    [RelayCommand(CanExecute = nameof(HasAddress))]
    private void Copy()
    {
        try
        {
            Clipboard.SetText(Address!);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Another program is holding the clipboard.
        }
    }
}

public sealed partial class RecordRow(Guid id) : ObservableObject
{
    public Guid Id { get; } = id;

    [ObservableProperty]
    public partial string Hostname { get; private set; } = "";

    [ObservableProperty]
    public partial string Account { get; private set; } = "";

    [ObservableProperty]
    public partial Tone Tone { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<RecordTypeRow> Types { get; private set; } = [];

    public void Update(RecordStatus status)
    {
        Hostname = status.Hostname;
        Account = status.AccountName == status.ProviderName ? status.ProviderName : $"{status.AccountName} ({status.ProviderName})";

        // Replacing the list only when it differs keeps screen readers and tooltips from being interrupted.
        var types = status.Types.Select(t => new RecordTypeRow(Display.Family(t.Type), t.Address ?? "", Display.Describe(t), Display.Tone(t.Health))).ToList();
        if (!Types.SequenceEqual(types))
        {
            Types = types;
        }

        Tone = types.Count == 0 ? Tone.Neutral : types.Max(t => t.Tone);
    }

    public override string ToString() => $"{Hostname}, {string.Join(", ", Types.Select(t => $"{t.Family} {t.Address} {t.Status}"))}";
}

public sealed record RecordTypeRow(string Family, string Address, string Status, Tone Tone);

public sealed record AccountRow(AccountView Account, string ProviderName, int RecordCount)
{
    public string Name => Account.Name;

    public string Detail => $"{ProviderName}, {(RecordCount == 0 ? "not used yet" : Display.Count(RecordCount, "record"))}";

    public override string ToString() => $"{Name}, {Detail}";
}

public sealed record ActivityRow(string Time, string Message, Tone Tone)
{
    public override string ToString() => $"{Time} {Message}";
}

public sealed record Choice<T>(T Value, string Text)
{
    public override string ToString() => Text;
}
