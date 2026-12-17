using CommunityToolkit.Mvvm.ComponentModel;

namespace WinAdm.Presentation.ViewModels.Onboarding;

/// <summary>A row with a checkbox, used for groups and licenses in the template editor.</summary>
public sealed partial class SelectableItem(string id, string name, string? detail) : ObservableObject
{
    public string Id { get; } = id;

    public string Name { get; } = name;

    public string? Detail { get; } = detail;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
