namespace WinAdm.Core.Onboarding;

/// <summary>Where onboarding templates are kept. Templates belong to one tenant, since they name its groups and licenses.</summary>
public interface ITemplateStore
{
    Task<IReadOnlyList<OnboardingTemplate>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Adds the template, or replaces the one with the same id.</summary>
    Task SaveAsync(OnboardingTemplate template, CancellationToken cancellationToken = default);

    Task DeleteAsync(string templateId, CancellationToken cancellationToken = default);
}
