using WinAdm.Core.Abstractions;

namespace WinAdm.Core.Onboarding;

/// <summary>
/// Creates one new employee from an <see cref="OnboardingPlan"/>: the account, its group memberships, licenses and mailbox settings.
/// If a later step fails the account is kept and the result lists what was done, so the admin can finish by hand.
/// </summary>
public sealed class CreateUserOperation(OnboardingPlan plan, IDirectoryWriter writer) : IOperation
{
    public OnboardingPlan Plan { get; } = plan;

    /// <summary>The new account's id, once <see cref="ExecuteAsync"/> has created it.</summary>
    public string? CreatedUserId { get; private set; }

    public string Name => $"Create user {Plan.User.UserPrincipalName} from template \"{Plan.Template.Name}\"";

    public Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<PlannedChange>>(BuildChanges());

    public async Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default)
    {
        if (!Plan.CanCreate)
        {
            return OperationResult.Failure(string.Join(" ", Plan.Errors));
        }

        if (CreatedUserId is not null)
        {
            return OperationResult.Failure("This user has already been created.");
        }

        var changes = BuildChanges();
        var applied = new List<PlannedChange>();
        var step = 0;
        var current = "Create account";

        try
        {
            CreatedUserId = await writer.CreateUserAsync(Plan.User, cancellationToken).ConfigureAwait(false);
            for (var count = AccountChanges().Count(); step < count; step++)
            {
                applied.Add(changes[step]);
            }

            foreach (var group in Plan.Template.Groups)
            {
                current = changes[step].What + " " + group.DisplayName;
                await writer.AddGroupMemberAsync(group.Id, CreatedUserId, cancellationToken).ConfigureAwait(false);
                applied.Add(changes[step++]);
            }

            foreach (var license in Plan.Template.Licenses)
            {
                current = changes[step].What + " " + license.Name;
                await writer.AssignLicenseAsync(CreatedUserId, license.SkuId, cancellationToken).ConfigureAwait(false);
                applied.Add(changes[step++]);
            }

            current = "Configure mailbox";
            await writer.ConfigureMailboxAsync(CreatedUserId, Plan.Mailbox, cancellationToken).ConfigureAwait(false);
            applied.AddRange(changes.Skip(step));
        }
        catch (OperationCanceledException) when (applied.Count == 0)
        {
            throw;
        }
        catch (Exception ex)
        {
            return OperationResult.Failure($"{current} failed: {ex.Message}", applied);
        }

        return OperationResult.Success(applied);
    }

    private IEnumerable<PlannedChange> AccountChanges()
    {
        var user = Plan.User;
        var target = user.UserPrincipalName;
        yield return new PlannedChange(target, Plan.Template.Home == AccountHome.ActiveDirectory ? "Create AD account" : "Create Entra ID account", null, user.DisplayName);
        if (user.OrganizationalUnit is not null)
        {
            yield return new PlannedChange(target, "OU", null, user.OrganizationalUnit);
        }

        yield return new PlannedChange(target, "User principal name", null, user.UserPrincipalName);
        if (user.SamAccountName is not null)
        {
            yield return new PlannedChange(target, "SAM account name", null, user.SamAccountName);
        }

        yield return new PlannedChange(target, "Mail", null, user.Mail);

        foreach (var (what, value) in new[]
                 {
                     ("Department", user.Department),
                     ("Job title", user.JobTitle),
                     ("Office", user.Office),
                     ("Mobile phone", user.MobilePhone),
                     ("Manager", Plan.ManagerName),
                     ("Usage location", user.UsageLocation),
                 })
        {
            if (value is not null)
            {
                yield return new PlannedChange(target, what, null, value);
            }
        }

        // The password itself never goes into a change: changes end up in the audit log.
        yield return new PlannedChange(target, "Initial password", null, user.MustChangePassword ? "Generated, must change at next sign-in" : "Generated");
    }

    private List<PlannedChange> BuildChanges()
    {
        var target = Plan.User.UserPrincipalName;
        var changes = AccountChanges().ToList();
        changes.AddRange(Plan.Template.Groups.Select(g => new PlannedChange(target, "Add to group", null, g.DisplayName)));
        changes.AddRange(Plan.Template.Licenses.Select(l => new PlannedChange(target, "Assign license", null, l.Name)));
        changes.AddRange(MailboxChanges());
        return changes;
    }

    private IEnumerable<PlannedChange> MailboxChanges()
    {
        var target = Plan.User.UserPrincipalName;
        var mailbox = Plan.Mailbox;
        foreach (var alias in mailbox.Aliases)
        {
            yield return new PlannedChange(target, "Mailbox alias", null, alias);
        }

        if (mailbox.Language is not null)
        {
            yield return new PlannedChange(target, "Mailbox language", null, mailbox.Language);
        }

        if (mailbox.TimeZone is not null)
        {
            yield return new PlannedChange(target, "Mailbox time zone", null, mailbox.TimeZone);
        }

        if (mailbox.ArchiveEnabled)
        {
            yield return new PlannedChange(target, "Online archive", null, "Enabled");
        }
    }
}
