namespace WinAdm.Core.Onboarding;

/// <summary>What the admin types in for one new employee. Empty optional fields fall back to the template.</summary>
public sealed record NewUserRequest(
    string FirstName,
    string LastName,
    string? Department = null,
    string? JobTitle = null,
    string? Office = null,
    string? MobilePhone = null,
    string? ManagerId = null,
    string? UserPrincipalNameOverride = null,
    string? SamAccountNameOverride = null,
    string? MailOverride = null);
