using System.Text;
using WinAdm.Core.Abstractions;
using WinAdm.Core.Model;
using WinAdm.Core.Onboarding;
using WinAdm.Core.Onboarding.HrImport;
using WinAdm.Demo;
using WinAdm.Presentation.ViewModels.HrImport;

namespace WinAdm.Core.Tests.HrImport;

public sealed class HrImportTests : IDisposable
{
    private static readonly Session Session = new($"admin@{DemoData.Domain}", "Admin", DemoData.TenantName, DemoData.ForestName, ConnectionMode.Demo);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "winadm-hr-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DemoData _data = new();
    private readonly InMemoryAuditLog _log = new();

    public HrImportTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static OnboardingTemplate Sales => DemoTemplates.All.Single(t => t.Id == "demo-sales");

    private static HrTable Table(string csv) => HrTable.ReadCsv(new MemoryStream(Encoding.UTF8.GetBytes(csv)));

    private HrImportPlan Plan(string csv, OnboardingTemplate? fallback = null)
    {
        var counter = 0;
        return HrImportPlanner.Plan(Table(csv), DemoTemplates.All, fallback ?? Sales, [.. _data.Users, .. _data.Groups], () => $"Pass-{++counter}");
    }

    [Fact]
    public void Columns_are_found_by_english_or_swedish_headers()
    {
        var (map, ignored) = HrImportPlanner.MapColumns(["Förnamn", "EFTERNAMN", "Job title", "Närmaste chef", "Mall", "Personnummer", "Mobile phone"]);

        Assert.Equal(0, map[HrField.FirstName]);
        Assert.Equal(1, map[HrField.LastName]);
        Assert.Equal(2, map[HrField.JobTitle]);
        Assert.Equal(3, map[HrField.Manager]);
        Assert.Equal(4, map[HrField.Template]);
        Assert.Equal(6, map[HrField.MobilePhone]);
        Assert.Equal(["Personnummer"], ignored);
    }

    [Fact]
    public void Names_stay_unique_across_rows_of_the_same_file()
    {
        var operations = DemoTemplates.All.Single(t => t.Id == "demo-operations");
        var plan = Plan("First name;Last name\nMärta;Sjöström\nMärta;Sjöström\nMarta;Sjostrom\n", operations);

        Assert.True(plan.ReadyCount == 3, string.Join(" | ", plan.Rows.SelectMany(r => r.Errors)));
        Assert.Equal(
            ["marta.sjostrom@fabrikam.example", "marta.sjostrom2@fabrikam.example", "marta.sjostrom3@fabrikam.example"],
            plan.Rows.Select(r => r.Plan!.User.UserPrincipalName));
        Assert.Equal(3, plan.Rows.Select(r => r.Plan!.User.SamAccountName).Distinct().Count());
        Assert.Contains(plan.Rows[1].Warnings, w => w.Contains("also on row 2", StringComparison.Ordinal));
        Assert.Equal(3, plan.Rows.Select(r => r.Plan!.User.InitialPassword).Distinct().Count());
    }

    [Fact]
    public void Fixed_aliases_that_two_rows_would_share_are_an_error_on_the_second_row()
    {
        // Sales gives everyone {f}{last}@ as an alias; aliases get no number, so the second Märta must be fixed by hand.
        var plan = Plan("First name;Last name\nMärta;Sjöström\nMärta;Sjöström\n");

        Assert.True(plan.Rows[0].CanCreate);
        Assert.False(plan.Rows[1].CanCreate);
        Assert.Contains(plan.Rows[1].Errors, e => e.Contains("msjostrom@fabrikam.example is already in use", StringComparison.Ordinal));
    }

    [Fact]
    public void Each_row_can_name_its_template_and_falls_back_to_the_default()
    {
        var plan = Plan("First name;Last name;Template\nAnna;Nyström;Cloud-only contractor\nErik;Ekdahl;\nOla;Holm;Nope\n");

        Assert.Equal("Cloud-only contractor", plan.Rows[0].Template!.Name);
        Assert.Null(plan.Rows[0].Plan!.User.SamAccountName);
        Assert.Equal("Sales staff", plan.Rows[1].Template!.Name);
        Assert.False(plan.Rows[2].CanCreate);
        Assert.Contains("no template called \"Nope\"", plan.Rows[2].Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_without_a_template_are_errors_when_there_is_no_default()
    {
        var plan = HrImportPlanner.Plan(Table("First name;Last name\nAnna;Nyström\n"), DemoTemplates.All, null, _data.Users, () => "x");

        Assert.False(Assert.Single(plan.Rows).CanCreate);
    }

    [Fact]
    public void Managers_are_matched_by_upn_mail_or_unique_name()
    {
        var manager = _data.Users.First(u => u.Enabled && _data.Users.Count(o => o.DisplayName == u.DisplayName) == 1);
        var plan = Plan($"First name;Last name;Manager\nA;One;{manager.UserPrincipalName.ToUpperInvariant()}\nB;Two;{manager.DisplayName}\nC;Three;nobody@nowhere.example\n");

        Assert.Equal(manager.DisplayName, plan.Rows[0].Plan!.ManagerName);
        Assert.Equal(manager.Id, plan.Rows[1].Plan!.User.Manager);
        Assert.False(plan.Rows[2].CanCreate);
        Assert.Contains(plan.Rows[2].Errors, e => e.Contains("nobody@nowhere.example", StringComparison.Ordinal));
    }

    [Fact]
    public void File_values_override_template_defaults()
    {
        var row = Assert.Single(Plan("First name;Last name;Department;Job title;Office\nAnna;Nyström;Marketing;Designer;Malmö\n").Rows);

        Assert.Equal("Marketing", row.Plan!.User.Department);
        Assert.Equal("Designer", row.Plan.User.JobTitle);
        Assert.Equal("Malmö", row.Plan.User.Office);
    }

    [Fact]
    public void Missing_name_columns_are_a_file_error()
    {
        var plan = Plan("Name;Department\nAnna Berg;Sales\n");

        Assert.Empty(plan.Rows);
        Assert.Contains("First name", Assert.Single(plan.FileErrors), StringComparison.Ordinal);
    }

    [Fact]
    public void Existing_people_with_the_same_name_get_a_warning()
    {
        var existing = _data.Users.First();
        var parts = existing.DisplayName.Split(' ', 2);

        var row = Assert.Single(Plan($"First name;Last name\n{parts[0]};{parts[1]}\n").Rows);

        Assert.Contains(row.Warnings, w => w.Contains("already exists", StringComparison.Ordinal));
    }

    [Fact]
    public void Sample_file_is_understood_by_the_planner()
    {
        var plan = Plan(HrImportPlanner.SampleCsv(","));

        Assert.Empty(plan.FileErrors);
        Assert.Empty(plan.Rows.SelectMany(r => r.Errors));
        Assert.Equal(2, plan.ReadyCount);
        Assert.Equal(8, plan.Columns.Count);
    }

    private async Task<HrImportViewModel> ViewModel(IDirectoryWriter? writer = null)
    {
        var store = new JsonTemplateStore(Path.Combine(_dir, "templates"));
        await DemoTemplates.SeedAsync(store);
        var counter = 0;
        var vm = new HrImportViewModel(
            store,
            new DemoDirectoryProvider(_data, TimeSpan.Zero),
            writer ?? new DemoDirectoryWriter(_data, TimeProvider.System),
            new OperationRunner(_log, TimeProvider.System),
            Session,
            () => $"Demo!Passw0rd#{++counter}");
        await vm.LoadCommand.ExecuteAsync(null);
        vm.DefaultTemplate = vm.Templates.Single(t => t.Id == "demo-sales");
        return vm;
    }

    private string WriteFile(string content, string name = "people.csv")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content, new UTF8Encoding(true));
        return path;
    }

    [Fact]
    public async Task View_model_previews_then_creates_selected_rows_in_demo_mode()
    {
        var vm = await ViewModel();
        var raised = false;
        vm.UsersCreated += (_, _) => raised = true;
        var before = _data.Users.Count;

        vm.OpenFile(WriteFile("Förnamn;Efternamn;Mall\nHedda;Wikström;\nTove;Ahlgren;Operations frontline\nBo;Ek;Missing template\n"));

        Assert.True(vm.HasPreview);
        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal(2, vm.IncludedCount);
        Assert.Equal("Create 2 users", vm.CreateLabel);
        Assert.Equal("Error", vm.Rows[2].Status);
        Assert.False(vm.Rows[2].IsIncluded);
        Assert.Contains("First name ← Förnamn", vm.ColumnsText, StringComparison.Ordinal);
        Assert.Equal(before, _data.Users.Count);

        vm.Rows[1].IsIncluded = false;
        Assert.Equal("Create 1 user", vm.CreateLabel);
        vm.Rows[1].IsIncluded = true;

        await vm.CreateCommand.ExecuteAsync(null);

        Assert.True(vm.IsDone);
        Assert.True(raised);
        Assert.Equal(2, vm.Results.Count);
        Assert.All(vm.Results, r => Assert.True(r.Succeeded, r.Message));
        Assert.Equal(before + 2, _data.Users.Count);
        Assert.Contains(_data.Users, u => u.UserPrincipalName == "hedda.wikstrom@fabrikam.example" && u.Department == "Sales");
        Assert.Contains(_data.Users, u => u.DisplayName == "Tove Ahlgren" && u.Department == "Operations");
        Assert.False(vm.CreateCommand.CanExecute(null));

        var entries = await _log.QueryAsync(new AuditQuery());
        Assert.Equal(2, entries.Count(e => e.Operation.StartsWith("Create user", StringComparison.Ordinal)));
        Assert.DoesNotContain(entries.SelectMany(e => e.Changes), c => (c.After ?? string.Empty).Contains("Passw0rd", StringComparison.Ordinal));

        var csv = vm.ResultsCsv(";");
        Assert.StartsWith("Row;Display name;User principal name", csv, StringComparison.Ordinal);
        Assert.Contains("hedda.wikstrom@fabrikam.example", csv, StringComparison.Ordinal);
        Assert.Contains("Demo!Passw0rd#", csv, StringComparison.Ordinal);
        Assert.Contains(";Created;", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changing_the_default_template_replans_rows()
    {
        var vm = await ViewModel();
        vm.OpenFile(WriteFile("First name;Last name\nHedda;Wikström\n"));
        Assert.Equal("hedwik", vm.Rows[0].SamAccountName);

        vm.DefaultTemplate = vm.Templates.Single(t => t.Id == "demo-contractor");

        Assert.Equal("ext.hedda.wikstrom@fabrikam.example", vm.Rows[0].UserPrincipalName);
        Assert.Equal(string.Empty, vm.Rows[0].SamAccountName);
    }

    [Fact]
    public async Task Unreadable_files_show_a_message()
    {
        var vm = await ViewModel();

        vm.OpenFile(WriteFile("not a zip", "people.xlsx"));

        Assert.False(vm.HasPreview);
        Assert.Contains("Could not read people.xlsx", vm.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_person_does_not_stop_the_rest()
    {
        var writer = FailingWriter.Create(new DemoDirectoryWriter(_data, TimeProvider.System), "Bo");
        var vm = await ViewModel(writer);
        vm.OpenFile(WriteFile("First name;Last name\nBo;Ek\nHedda;Wikström\n"));

        await vm.CreateCommand.ExecuteAsync(null);

        Assert.False(vm.Results[0].Succeeded);
        Assert.Null(vm.Results[0].InitialPassword);
        Assert.Contains("Not created", vm.Results[0].Message, StringComparison.Ordinal);
        Assert.True(vm.Results[1].Succeeded);
        Assert.Contains("1 of 2 users created. 1 not created.", vm.ResultText, StringComparison.Ordinal);
    }

    /// <summary>Passes every call to the demo writer, except creating the user with the given first name. A proxy, so new writer methods need no change here.</summary>
    public class FailingWriter : System.Reflection.DispatchProxy
    {
        private IDirectoryWriter _inner = null!;
        private string _firstName = string.Empty;

        public static IDirectoryWriter Create(IDirectoryWriter inner, string firstName)
        {
            var proxy = Create<IDirectoryWriter, FailingWriter>();
            var self = (FailingWriter)(object)proxy;
            self._inner = inner;
            self._firstName = firstName;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IDirectoryWriter.CreateUserAsync) && args![0] is NewUser user && user.GivenName == _firstName)
            {
                return Task.FromException<string>(new InvalidOperationException("Directory said no."));
            }

            return targetMethod.Invoke(_inner, args);
        }
    }
}
