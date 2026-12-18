using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Onboarding;
using WinAdm.Core.Scripts;

namespace WinAdm.Presentation.ViewModels.Onboarding;

/// <summary>The template manager: list, create, copy, edit, save and delete onboarding templates.</summary>
/// <param name="scripts">Custom scripts a template can run. Without a store, templates offer no scripts.</param>
public sealed partial class TemplatesViewModel(ITemplateStore store, IOnboardingCatalog catalog, IDirectoryProvider directory, IScriptStore? scripts = null) : ObservableObject
{
    private IReadOnlyList<CustomScript> _scripts = [];
    private IReadOnlyList<GroupSummary> _groups = [];
    private IReadOnlyList<AvailableLicense> _licenses = [];

    public ObservableCollection<OnboardingTemplate> Templates { get; } = [];

    public ObservableCollection<string> OrganizationalUnits { get; } = [];

    public ObservableCollection<string> Domains { get; } = [];

    [ObservableProperty]
    public partial OnboardingTemplate? SelectedTemplate { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(DeleteCommand), nameof(DuplicateCommand))]
    public partial TemplateEditorViewModel? Editor { get; private set; }

    [ObservableProperty]
    public partial string StatusText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; private set; }

    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            var objects = await directory.LoadAllAsync(cancellationToken);
            _groups = objects.OfType<GroupSummary>().ToList();
            _licenses = await catalog.ListLicensesAsync(cancellationToken);
            Reset(OrganizationalUnits, await catalog.ListOrganizationalUnitsAsync(cancellationToken));
            Reset(Domains, await catalog.ListDomainsAsync(cancellationToken));
            _scripts = scripts is null ? [] : await scripts.ListAsync(cancellationToken);
            Reset(Templates, await store.ListAsync(cancellationToken));
            SelectedTemplate = Templates.FirstOrDefault();
            StatusText = Templates.Count == 0 ? "No templates yet. Create one to get started." : $"{Templates.Count} templates";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusText = $"Could not load templates: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    partial void OnSelectedTemplateChanged(OnboardingTemplate? value) =>
        Editor = value is null ? null : new TemplateEditorViewModel(value, _groups, _licenses, _scripts);

    [RelayCommand]
    private void New()
    {
        var template = OnboardingTemplate.CreateNew("New template", Domains.FirstOrDefault() ?? string.Empty);
        Templates.Add(template);
        SelectedTemplate = template;
        Editor!.Touch();
    }

    [RelayCommand(CanExecute = nameof(HasEditor))]
    private void Duplicate()
    {
        var copy = Editor!.ToTemplate() with { Id = Guid.NewGuid().ToString("N"), Name = $"{Editor.Name} (copy)" };
        Templates.Add(copy);
        SelectedTemplate = copy;
        Editor!.Touch();
    }

    [RelayCommand(CanExecute = nameof(HasEditor))]
    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        var editor = Editor!;
        var errors = editor.Errors;
        if (errors.Count > 0)
        {
            StatusText = "Not saved: " + string.Join(" ", errors);
            return;
        }

        var template = editor.ToTemplate();
        await store.SaveAsync(template, cancellationToken);
        var index = Templates.IndexOf(Templates.First(t => t.Id == template.Id));

        // Replacing the item would re-select it and rebuild the editor; keep the one the admin is looking at.
        Templates[index] = template;
        SetSelectedWithoutRebuild(template, editor);
        editor.MarkSaved();
        StatusText = $"Saved \"{template.Name}\"";
    }

    [RelayCommand(CanExecute = nameof(HasEditor))]
    private async Task DeleteAsync(CancellationToken cancellationToken)
    {
        var template = Templates.First(t => t.Id == Editor!.Id);
        await store.DeleteAsync(template.Id, cancellationToken);
        Templates.Remove(template);
        SelectedTemplate = Templates.FirstOrDefault();
        StatusText = $"Deleted \"{template.Name}\"";
    }

    /// <summary>Writes the saved templates to one JSON file for source control or another machine. Unsaved edits are not included.</summary>
    public async Task ExportAsync(string path, CancellationToken cancellationToken = default)
    {
        var templates = await store.ListAsync(cancellationToken);
        await File.WriteAllTextAsync(path, TemplateExchange.Export(templates, DateTimeOffset.UtcNow), cancellationToken);
        StatusText = $"Exported {templates.Count} templates to {Path.GetFileName(path)}";
    }

    /// <summary>Reads an export file and shows what importing it would change. Nothing is saved yet.</summary>
    public async Task<TemplateImportPreview> PreviewImportAsync(string path, CancellationToken cancellationToken = default)
    {
        string json;
        try
        {
            json = await File.ReadAllTextAsync(path, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new TemplateImportPreview([], [$"Could not read {Path.GetFileName(path)}: {ex.Message}"]);
        }

        var preview = TemplateExchange.Preview(
            json,
            await store.ListAsync(cancellationToken),
            _groups.Count > 0 ? _groups.Select(g => g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase) : null,
            _licenses.Count > 0 ? _licenses.Select(l => l.SkuId).ToHashSet(StringComparer.OrdinalIgnoreCase) : null);
        StatusText = preview.Summary;
        return preview;
    }

    /// <summary>Saves the new and changed templates from a preview and reloads the list.</summary>
    public async Task ApplyImportAsync(TemplateImportPreview preview, CancellationToken cancellationToken = default)
    {
        var saved = await TemplateExchange.ApplyAsync(preview, store, cancellationToken);
        var selectedId = SelectedTemplate?.Id;
        Reset(Templates, await store.ListAsync(cancellationToken));
        SelectedTemplate = Templates.FirstOrDefault(t => t.Id == selectedId) ?? Templates.FirstOrDefault();
        StatusText = saved == 1 ? "Imported 1 template" : $"Imported {saved} templates";
    }

    private bool HasEditor() => Editor is not null;

    private void SetSelectedWithoutRebuild(OnboardingTemplate template, TemplateEditorViewModel editor)
    {
        SelectedTemplate = template;
        Editor = editor;
    }

    private static void Reset<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
