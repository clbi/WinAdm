using WinAdm.Core.Model;

namespace WinAdm.Presentation.ViewModels;

public sealed record LabeledValue(string Label, string Value);

public sealed record GroupItem(GroupSummary Group, string Label);

/// <summary>Read-only user card: everything about one person on one screen.</summary>
public sealed class UserCardViewModel(UserDetails details, TimeProvider clock)
{
    public UserDetails Details { get; } = details;

    public string DisplayName => Details.Summary.DisplayName;

    public string Headline => string.Join(" · ", new[] { Details.Summary.JobTitle, Details.Summary.Department }.OfType<string>());

    public string Initials => string.Concat(DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => p[0]));

    public IReadOnlyList<string> Badges =>
        new[]
        {
            Details.Summary.Enabled ? null : "Disabled",
            Details.LockedOut ? "Locked out" : null,
            Details.MfaMethods.Count == 0 ? "No MFA" : null,
            Details.SyncStatus == SyncStatus.SyncError ? "Sync error" : null,
        }.OfType<string>().ToList();

    public IReadOnlyList<LabeledValue> Identity =>
    [
        new("UPN", Details.Summary.UserPrincipalName),
        new("SAM account", Details.Summary.SamAccountName ?? "—"),
        new("Source", Formatting.Source(Details.Summary.Source)),
        new("Sync", Details.SyncStatus.ToString()),
        new("Distinguished name", Details.DistinguishedName ?? "—"),
        new("Office", Details.Office ?? "—"),
        new("Mobile", Details.MobilePhone ?? "—"),
    ];

    public IReadOnlyList<LabeledValue> Security =>
    [
        new("Last sign-in", Formatting.Ago(Details.LastSignIn, clock)),
        new("Password set", Formatting.Ago(Details.PasswordLastSet, clock)),
        new("MFA methods", Details.MfaMethods.Count == 0 ? "None registered" : string.Join(", ", Details.MfaMethods.Select(m => m.Detail is null ? m.Type : $"{m.Type} ({m.Detail})"))),
    ];

    public IReadOnlyList<string> Licenses => Details.Licenses.Select(l => l.Name).ToList();

    public IReadOnlyList<string> Groups => GroupItems.Select(g => g.Label).ToList();

    public IReadOnlyList<GroupItem> GroupItems => Details.Groups.Select(g => new GroupItem(g, $"{g.DisplayName}  ({g.Type}, {Formatting.Source(g.Source)})")).ToList();

    public IReadOnlyList<string> Devices => Details.Devices.Select(d => $"{d.DisplayName} · {d.OperatingSystem} · {(d.Compliant ? "Compliant" : "Not compliant")}").ToList();

    public string Mailbox => Details.Mailbox is null
        ? "No mailbox"
        : $"{Details.Mailbox.PrimarySmtpAddress} · {Details.Mailbox.Type}{(Details.Mailbox.AutoReplyEnabled ? " · Auto-reply on" : "")}";
}
