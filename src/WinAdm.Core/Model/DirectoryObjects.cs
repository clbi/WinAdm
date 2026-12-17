namespace WinAdm.Core.Model;

/// <summary>Where an object lives. Hybrid objects exist in both on-prem AD and Entra ID.</summary>
[Flags]
public enum DirectorySource
{
    None = 0,
    ActiveDirectory = 1,
    EntraId = 2,
    Hybrid = ActiveDirectory | EntraId,
}

public enum DirectoryObjectKind
{
    User,
    Group,
    Device,
}

/// <summary>Lightweight row used by search and lists. Kept small so the whole directory fits in memory.</summary>
public abstract record DirectoryObject(string Id, string DisplayName, DirectorySource Source)
{
    public abstract DirectoryObjectKind Kind { get; }

    /// <summary>All strings the quick search should match against, besides <see cref="DisplayName"/>.</summary>
    public abstract IEnumerable<string> SearchTerms { get; }
}

public sealed record UserSummary(
    string Id,
    string DisplayName,
    DirectorySource Source,
    string UserPrincipalName,
    string? SamAccountName,
    string? Mail,
    string? Department,
    string? JobTitle,
    bool Enabled) : DirectoryObject(Id, DisplayName, Source)
{
    public override DirectoryObjectKind Kind => DirectoryObjectKind.User;

    public override IEnumerable<string> SearchTerms =>
        new[] { UserPrincipalName, SamAccountName, Mail, Department, JobTitle }.OfType<string>();
}

public enum GroupType
{
    Security,
    Microsoft365,
    Distribution,
}

public sealed record GroupSummary(
    string Id,
    string DisplayName,
    DirectorySource Source,
    GroupType Type,
    string? Mail,
    string? Description,
    int? MemberCount) : DirectoryObject(Id, DisplayName, Source)
{
    public override DirectoryObjectKind Kind => DirectoryObjectKind.Group;

    public override IEnumerable<string> SearchTerms => new[] { Mail, Description }.OfType<string>();
}

public sealed record DeviceSummary(
    string Id,
    string DisplayName,
    DirectorySource Source,
    string OperatingSystem,
    string? PrimaryUserUpn,
    bool Compliant,
    DateTimeOffset? LastSeen) : DirectoryObject(Id, DisplayName, Source)
{
    public override DirectoryObjectKind Kind => DirectoryObjectKind.Device;

    public override IEnumerable<string> SearchTerms => new[] { OperatingSystem, PrimaryUserUpn }.OfType<string>();
}

public sealed record License(string SkuId, string Name);

public sealed record MfaMethod(string Type, string? Detail);

public sealed record MailboxInfo(string PrimarySmtpAddress, IReadOnlyList<string> Aliases, string Type, bool AutoReplyEnabled, string? ForwardingAddress);

public enum SyncStatus
{
    CloudOnly,
    OnPremOnly,
    InSync,
    PendingSync,
    SyncError,
}

/// <summary>Everything the user card shows about one person, merged from AD, Entra and Exchange.</summary>
public sealed record UserDetails(
    UserSummary Summary,
    string? DistinguishedName,
    string? Manager,
    string? Office,
    string? MobilePhone,
    bool LockedOut,
    DateTimeOffset? PasswordLastSet,
    DateTimeOffset? LastSignIn,
    SyncStatus SyncStatus,
    IReadOnlyList<GroupSummary> Groups,
    IReadOnlyList<License> Licenses,
    IReadOnlyList<MfaMethod> MfaMethods,
    MailboxInfo? Mailbox,
    IReadOnlyList<DeviceSummary> Devices);
