using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Reports;

namespace WinAdm.Presentation.ViewModels.Reports;

public sealed record MfaGapRow(string DisplayName, string UserPrincipalName, string Department, string Source, string LastSignIn);

public sealed record InactiveRow(string DisplayName, string UserPrincipalName, string Department, string Source, string LastSignIn, int? DaysSinceSignIn);

public sealed record PrivilegedRow(string PrincipalName, string Upn, string PrincipalType, string Role, string Assignment, string Mfa, bool HighlyPrivileged, bool NeedsAttention, string Note);

public sealed record PasswordRow(string DisplayName, string UserPrincipalName, string Source, string PasswordLastSet, int AgeDays);

public sealed record RiskyRow(string When, string DisplayName, string UserPrincipalName, string Level, string RiskType, string Location, string IpAddress, string State);

/// <summary>
/// The security overview window: accounts without MFA, inactive accounts, privileged roles, expired passwords and
/// risky sign-ins. Read-only; it never changes the directory.
/// </summary>
public sealed partial class SecurityOverviewViewModel(ISecurityReportSource source, TimeProvider clock) : ObservableObject
{
    private SecurityData? _data;

    public ObservableCollection<MfaGapRow> WithoutMfa { get; } = [];

    public ObservableCollection<InactiveRow> Inactive { get; } = [];

    public ObservableCollection<PrivilegedRow> Privileged { get; } = [];

    public ObservableCollection<PasswordRow> ExpiredPasswords { get; } = [];

    public ObservableCollection<RiskyRow> RiskySignIns { get; } = [];

    /// <summary>Sections the technician may not read, with what is missing.</summary>
    public ObservableCollection<string> Warnings { get; } = [];

    [ObservableProperty]
    public partial int InactiveAfterDays { get; set; } = SecurityPolicy.Default.InactiveAfterDays;

    [ObservableProperty]
    public partial int PasswordMaxAgeDays { get; set; } = SecurityPolicy.Default.PasswordMaxAgeDays;

    [ObservableProperty]
    public partial SecurityOverview? Overview { get; private set; }

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    public string MfaCoverageText => Overview?.MfaCoverage is { } c ? $"{c:P0}" : "—";

    public string WithoutMfaText => Count(SecuritySection.Mfa, Overview?.WithoutMfa.Count);

    public string InactiveText => Count(SecuritySection.Inactive, Overview?.Inactive.Count);

    public string PrivilegedText => Overview is null || IsUnavailable(SecuritySection.PrivilegedRoles)
        ? "—"
        : $"{Overview.Privileged.Count} ({Overview.Privileged.Count(p => p.NeedsAttention)} need attention)";

    public string ExpiredPasswordsText => Overview?.ExpiredPasswords.Count.ToString() ?? "—";

    public string RiskySignInsText => Overview is null || IsUnavailable(SecuritySection.RiskySignIns)
        ? "—"
        : $"{Overview.RiskySignIns.Count} ({Overview.RiskySignIns.Count(r => r.Level == RiskLevel.High)} high)";

    public bool HasWarnings => Warnings.Count > 0;

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        IsBusy = true;
        StatusText = "Reading the directory…";
        try
        {
            _data = await source.GetSecurityDataAsync(cancellationToken);
            Apply();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Cancelled";
        }
        catch (Exception ex)
        {
            StatusText = $"Could not build the overview: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnInactiveAfterDaysChanged(int value) => Apply();

    partial void OnPasswordMaxAgeDaysChanged(int value) => Apply();

    /// <summary>Recomputes findings from the last read, so changing a threshold needs no new Graph calls.</summary>
    private void Apply()
    {
        if (_data is null)
        {
            return;
        }

        var now = _data.AsOf ?? clock.GetUtcNow();
        var policy = new SecurityPolicy(Math.Max(1, InactiveAfterDays), Math.Max(1, PasswordMaxAgeDays));
        var overview = SecurityOverviewAnalyzer.Analyze(_data, policy, now);

        Fill(WithoutMfa, overview.WithoutMfa.Select(a => new MfaGapRow(
            a.User.DisplayName, a.User.UserPrincipalName, a.User.Department ?? string.Empty, Formatting.Source(a.User.Source), Date(a.LastSignIn))));
        Fill(Inactive, overview.Inactive.Select(a => new InactiveRow(
            a.User.DisplayName, a.User.UserPrincipalName, a.User.Department ?? string.Empty, Formatting.Source(a.User.Source), Date(a.LastSignIn), a.DaysSinceSignIn)));
        Fill(Privileged, overview.Privileged.Select(p => new PrivilegedRow(
            p.Assignment.PrincipalName,
            p.Assignment.PrincipalUpn ?? string.Empty,
            p.Assignment.PrincipalType,
            p.Assignment.RoleName,
            p.Assignment.Type == RoleAssignmentType.Eligible ? "Eligible (PIM)" : "Active",
            p.Assignment.PrincipalType != "User" ? "n/a" : p.HasMfa switch { true => "Yes", false => "No", null => "Unknown" },
            p.HighlyPrivileged,
            p.NeedsAttention,
            Note(p))));
        Fill(ExpiredPasswords, overview.ExpiredPasswords.Select(e => new PasswordRow(
            e.User.DisplayName, e.User.UserPrincipalName, Formatting.Source(e.User.Source), Date(e.PasswordLastSet), e.AgeDays)));
        Fill(RiskySignIns, overview.RiskySignIns.Select(r => new RiskyRow(
            Date(r.DetectedAt, withTime: true), r.UserDisplayName, r.UserPrincipalName, r.Level.ToString(), r.RiskType, r.Location ?? string.Empty, r.IpAddress ?? string.Empty, r.RiskState)));
        Fill(Warnings, overview.Unavailable.Select(u => u.Reason));

        Overview = overview;
        StatusText = $"{overview.EnabledAccounts} enabled accounts checked" + (_data.AsOf is { } asOf ? $" · demo data as of {asOf:yyyy-MM-dd}" : string.Empty);
        OnPropertyChanged(nameof(MfaCoverageText));
        OnPropertyChanged(nameof(WithoutMfaText));
        OnPropertyChanged(nameof(InactiveText));
        OnPropertyChanged(nameof(PrivilegedText));
        OnPropertyChanged(nameof(ExpiredPasswordsText));
        OnPropertyChanged(nameof(RiskySignInsText));
        OnPropertyChanged(nameof(HasWarnings));
    }

    /// <summary>All findings in one CSV, one row per finding, for a ticket or a spreadsheet.</summary>
    public string ExportCsv()
    {
        var rows = new List<object?[]>();
        rows.AddRange(WithoutMfa.Select(r => new object?[] { "No MFA", r.DisplayName, r.UserPrincipalName, null, $"Last sign-in {r.LastSignIn}" }));
        rows.AddRange(Inactive.Select(r => new object?[] { "Inactive", r.DisplayName, r.UserPrincipalName, null, $"Last sign-in {r.LastSignIn}" }));
        rows.AddRange(Privileged.Select(r => new object?[] { "Privileged role", r.PrincipalName, r.Upn, r.Role, $"{r.Assignment}; MFA {r.Mfa}; {r.Note}".TrimEnd(' ', ';') }));
        rows.AddRange(ExpiredPasswords.Select(r => new object?[] { "Expired password", r.DisplayName, r.UserPrincipalName, null, $"{r.AgeDays} days old" }));
        rows.AddRange(RiskySignIns.Select(r => new object?[] { "Risky sign-in", r.DisplayName, r.UserPrincipalName, r.Level, $"{r.When} {r.RiskType} from {r.Location} ({r.IpAddress}), {r.State}" }));
        return Csv.Write(["Finding", "Name", "UPN", "Detail", "Notes"], rows);
    }

    private static string Note(PrivilegedAssignment p) => (p.HasMfa, p.Inactive) switch
    {
        (false, true) => "No MFA and inactive",
        (false, _) => "No MFA",
        (_, true) => "Inactive",
        _ => string.Empty,
    };

    private string Count(SecuritySection section, int? count) => count is null || IsUnavailable(section) ? "—" : count.Value.ToString();

    private bool IsUnavailable(SecuritySection section) => Overview?.Unavailable.Any(u => u.Section == section) == true;

    private static string Date(DateTimeOffset? value, bool withTime = false) =>
        value is { } v ? v.ToLocalTime().ToString(withTime ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd") : "Never";

    private static void Fill<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
