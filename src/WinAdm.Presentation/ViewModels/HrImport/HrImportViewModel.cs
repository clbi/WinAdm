using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Onboarding;
using WinAdm.Core.Onboarding.HrImport;
using WinAdm.Core.Operations;

namespace WinAdm.Presentation.ViewModels.HrImport;

/// <summary>One person in the preview grid. The admin can leave out rows they do not want to create now.</summary>
public sealed partial class HrImportRowViewModel(HrImportRow row) : ObservableObject
{
    public HrImportRow Row { get; } = row;

    public int RowNumber => Row.RowNumber;

    public string DisplayName => Row.DisplayName;

    public string UserPrincipalName => Row.Plan?.User.UserPrincipalName ?? string.Empty;

    public string SamAccountName => Row.Plan?.User.SamAccountName ?? string.Empty;

    public string Mail => Row.Plan?.User.Mail ?? string.Empty;

    public string TemplateName => Row.Template?.Name ?? string.Empty;

    public string Department => Row.Plan?.User.Department ?? string.Empty;

    public string Manager => Row.Plan?.ManagerName ?? string.Empty;

    public bool CanCreate => Row.CanCreate;

    public string Status => !Row.CanCreate ? "Error" : Row.Warnings.Count > 0 ? "Check" : "Ready";

    public string Issues => string.Join(" ", Row.Errors.Concat(Row.Warnings).Distinct());

    [ObservableProperty]
    public partial bool IsIncluded { get; set; } = row.CanCreate;
}

/// <summary>
/// HR import: open a CSV or Excel file from HR, see every account it would create (with the final UPN, SAM and mail),
/// leave out rows, then create them all through the same templates and operation as the new-user wizard.
/// </summary>
public sealed partial class HrImportViewModel : ObservableObject
{
    private readonly ITemplateStore _store;
    private readonly IDirectoryProvider _directory;
    private readonly HrImportExecutor _executor;
    private readonly Session _session;
    private readonly Func<string> _generatePassword;
    private IReadOnlyList<DirectoryObject> _objects = [];
    private HrTable? _table;

    public HrImportViewModel(
        ITemplateStore store,
        IDirectoryProvider directory,
        IDirectoryWriter writer,
        OperationRunner runner,
        Session session,
        Func<string>? generatePassword = null)
    {
        _store = store;
        _directory = directory;
        _executor = new HrImportExecutor(writer, runner);
        _session = session;
        _generatePassword = generatePassword ?? (() => PasswordGenerator.Generate());
    }

    /// <summary>Raised after at least one account has been created, so the main window can reload the directory.</summary>
    public event EventHandler? UsersCreated;

    public ObservableCollection<OnboardingTemplate> Templates { get; } = [];

    public ObservableCollection<HrImportRowViewModel> Rows { get; } = [];

    public ObservableCollection<HrImportResult> Results { get; } = [];

    [ObservableProperty]
    public partial OnboardingTemplate? DefaultTemplate { get; set; }

    [ObservableProperty]
    public partial string FilePath { get; private set; } = string.Empty;

    /// <summary>Which column was read as which field, for example "First name ← Förnamn".</summary>
    [ObservableProperty]
    public partial string ColumnsText { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial bool IsDone { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = "Open a CSV or Excel file from HR. The first row must hold column names.";

    [ObservableProperty]
    public partial string ResultText { get; private set; } = string.Empty;

    public bool HasPreview => Rows.Count > 0 && !IsDone;

    public int IncludedCount => Rows.Count(r => r.IsIncluded && r.CanCreate);

    public string CreateLabel => IncludedCount == 1 ? "Create 1 user" : $"Create {IncludedCount} users";

    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            Templates.Clear();
            foreach (var t in await _store.ListAsync(cancellationToken))
            {
                Templates.Add(t);
            }

            _objects = await _directory.LoadAllAsync(cancellationToken);
            DefaultTemplate ??= Templates.FirstOrDefault();
            if (Templates.Count == 0)
            {
                StatusText = "There are no templates yet. Create one under Templates first.";
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusText = $"Could not load: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Reads the file and plans every row. Nothing is written.</summary>
    public void OpenFile(string path)
    {
        try
        {
            _table = HrTable.Load(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            _table = null;
            Rows.Clear();
            OnPropertyChanged(nameof(HasPreview));
            StatusText = $"Could not read {Path.GetFileName(path)}: {ex.Message}";
            return;
        }

        FilePath = path;
        IsDone = false;
        Results.Clear();
        ResultText = string.Empty;
        Replan();
    }

    partial void OnDefaultTemplateChanged(OnboardingTemplate? value) => Replan();

    private void Replan()
    {
        if (_table is null || IsDone)
        {
            return;
        }

        var plan = HrImportPlanner.Plan(_table, Templates, DefaultTemplate, _objects, _generatePassword);
        foreach (var row in Rows)
        {
            row.PropertyChanged -= OnRowChanged;
        }

        Rows.Clear();
        foreach (var row in plan.Rows)
        {
            var vm = new HrImportRowViewModel(row);
            vm.PropertyChanged += OnRowChanged;
            Rows.Add(vm);
        }

        ColumnsText = string.Join(", ", plan.Columns.Select(c => $"{Label(c.Key)} ← {c.Value}"))
            + (plan.IgnoredColumns.Count > 0 ? $". Not used: {string.Join(", ", plan.IgnoredColumns)}." : string.Empty);
        var errors = plan.Rows.Count(r => !r.CanCreate);
        StatusText = plan.FileErrors.Count > 0
            ? string.Join(" ", plan.FileErrors)
            : $"{plan.Rows.Count} people in the file: {plan.ReadyCount} ready" + (errors > 0 ? $", {errors} with errors that are left out." : ".");
        RowsChanged();
    }

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HrImportRowViewModel.IsIncluded))
        {
            RowsChanged();
        }
    }

    private void RowsChanged()
    {
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(IncludedCount));
        OnPropertyChanged(nameof(CreateLabel));
        CreateCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync(CancellationToken cancellationToken)
    {
        var selected = Rows.Where(r => r.IsIncluded && r.CanCreate).Select(r => r.Row).ToList();
        IsBusy = true;
        try
        {
            var progress = new Progress<int>(done => StatusText = $"Created {done} of {selected.Count}…");
            var results = await _executor.RunAsync(selected, _session, progress, cancellationToken);
            Results.Clear();
            foreach (var r in results)
            {
                Results.Add(r);
            }

            var created = results.Count(r => r.Succeeded);
            var partly = results.Count(r => !r.Succeeded && r.CreatedUserId is not null);
            var failed = results.Count(r => r.CreatedUserId is null);
            ResultText = $"{created} of {results.Count} users created."
                + (partly > 0 ? $" {partly} created but not finished." : string.Empty)
                + (failed > 0 ? $" {failed} not created." : string.Empty)
                + " Save the results to hand over the initial passwords; they are not shown again.";
            StatusText = string.Empty;
            IsDone = true;
            if (results.Any(r => r.CreatedUserId is not null))
            {
                UsersCreated?.Invoke(this, EventArgs.Empty);
                _objects = await _directory.LoadAllAsync(CancellationToken.None);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanCreate() => !IsBusy && !IsDone && IncludedCount > 0;

    /// <summary>The results with passwords, for the admin to save.</summary>
    public string ResultsCsv(string? separator = null) => HrImportExecutor.ToCsv(Results, separator);

    private static string Label(HrField field) => field switch
    {
        HrField.FirstName => "First name",
        HrField.LastName => "Last name",
        HrField.JobTitle => "Job title",
        HrField.MobilePhone => "Mobile phone",
        HrField.UserPrincipalName => "UPN",
        HrField.SamAccountName => "SAM account name",
        _ => field.ToString(),
    };
}
