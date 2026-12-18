using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Scripts;

namespace WinAdm.Presentation.ViewModels.Automation;

/// <summary>The script library: list, create, edit, save and delete custom PowerShell scripts.</summary>
public sealed partial class ScriptsViewModel(IScriptStore store) : ObservableObject
{
    private bool _loading;

    public ObservableCollection<CustomScript> Scripts { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DeleteCommand))]
    public partial CustomScript? SelectedScript { get; set; }

    public bool HasSelection => SelectedScript is not null;

    [ObservableProperty] public partial string Name { get; set; } = string.Empty;
    [ObservableProperty] public partial string Description { get; set; } = string.Empty;
    [ObservableProperty] public partial string Content { get; set; } = string.Empty;
    [ObservableProperty] public partial int TimeoutSeconds { get; set; } = CustomScript.DefaultTimeoutSeconds;

    [ObservableProperty] public partial bool IsDirty { get; private set; }
    [ObservableProperty] public partial string StatusText { get; private set; } = string.Empty;

    public IReadOnlyList<string> Errors => SelectedScript is null ? [] : ToScript().Validate();

    /// <summary>How a script reads the user it runs for. Shown next to the editor.</summary>
    public string VariablesHelp =>
        "$WinAdm.UserPrincipalName, $WinAdm.DisplayName, $WinAdm.Mail, $WinAdm.SamAccountName, $WinAdm.UserId and " +
        "$WinAdm.Trigger (Onboarding, Offboarding or Scheduled). Write-Output is shown as the result. " +
        "Throw or exit with a non-zero code to fail the step. Scripts run in PowerShell as you, on this computer.";

    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var scripts = await store.ListAsync(cancellationToken);
            Scripts.Clear();
            foreach (var s in scripts)
            {
                Scripts.Add(s);
            }

            SelectedScript = Scripts.FirstOrDefault();
            StatusText = Scripts.Count == 0 ? "No scripts yet. Create one to get started." : $"{Scripts.Count} scripts";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusText = $"Could not load scripts: {ex.Message}";
        }
    }

    [RelayCommand]
    private void New()
    {
        var script = CustomScript.CreateNew("New script");
        Scripts.Add(script);
        SelectedScript = script;
        IsDirty = true;
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        var script = ToScript();
        var errors = script.Validate();
        if (errors.Count > 0)
        {
            StatusText = "Not saved: " + string.Join(" ", errors);
            return;
        }

        await store.SaveAsync(script, cancellationToken);
        var index = Scripts.IndexOf(Scripts.First(s => s.Id == script.Id));
        _loading = true;
        try
        {
            Scripts[index] = script;
            SelectedScript = script;
        }
        finally
        {
            _loading = false;
        }

        IsDirty = false;
        StatusText = $"Saved \"{script.Name}\"";
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task DeleteAsync(CancellationToken cancellationToken)
    {
        var script = SelectedScript!;
        await store.DeleteAsync(script.Id, cancellationToken);
        Scripts.Remove(script);
        SelectedScript = Scripts.FirstOrDefault();
        StatusText = $"Deleted \"{script.Name}\". Templates and schedules that use it will report it as missing.";
    }

    public CustomScript ToScript() => (SelectedScript ?? CustomScript.CreateNew(Name)) with
    {
        Name = Name.Trim(),
        Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim(),
        Content = Content,
        TimeoutSeconds = TimeoutSeconds,
    };

    partial void OnSelectedScriptChanged(CustomScript? value)
    {
        if (_loading)
        {
            return;
        }

        _loading = true;
        try
        {
            Name = value?.Name ?? string.Empty;
            Description = value?.Description ?? string.Empty;
            Content = value?.Content ?? string.Empty;
            TimeoutSeconds = value?.TimeoutSeconds ?? CustomScript.DefaultTimeoutSeconds;
        }
        finally
        {
            _loading = false;
        }

        IsDirty = false;
        OnPropertyChanged(nameof(Errors));
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!_loading && e.PropertyName is nameof(Name) or nameof(Description) or nameof(Content) or nameof(TimeoutSeconds))
        {
            IsDirty = true;
            OnPropertyChanged(nameof(Errors));
        }
    }
}
