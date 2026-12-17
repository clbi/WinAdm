using WinAdm.Core.Model;

namespace WinAdm.Presentation.ViewModels;

public sealed class SearchResultViewModel(DirectoryObject obj)
{
    public DirectoryObject Object { get; } = obj;

    public string Title => Object.DisplayName;

    public string Subtitle => Object switch
    {
        UserSummary u => string.Join(" · ", new[] { u.UserPrincipalName, u.Department, u.Enabled ? null : "Disabled" }.OfType<string>()),
        GroupSummary g => g.MemberCount is int n ? $"{g.Type} group · {n} members" : $"{g.Type} group",
        DeviceSummary d => string.Join(" · ", new[] { d.OperatingSystem, d.PrimaryUserUpn }.OfType<string>()),
        _ => string.Empty,
    };

    public string KindLabel => Object.Kind.ToString();

    public string SourceLabel => Formatting.Source(Object.Source);
}
