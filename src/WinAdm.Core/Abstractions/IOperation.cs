namespace WinAdm.Core.Abstractions;

/// <summary>One attribute or membership change that an operation will make. Shown to the admin before anything runs.</summary>
public sealed record PlannedChange(string Target, string What, string? Before, string? After);

public sealed record OperationResult(bool Succeeded, IReadOnlyList<PlannedChange> Applied, string? Error = null)
{
    public static OperationResult Success(IReadOnlyList<PlannedChange> applied) => new(true, applied);

    public static OperationResult Failure(string error, IReadOnlyList<PlannedChange>? applied = null) => new(false, applied ?? [], error);
}

/// <summary>
/// Every write in WinAdm (quick actions, onboarding templates, offboarding) is an operation:
/// preview first, then execute. The runner writes the audit entry, so operations never log themselves.
/// </summary>
public interface IOperation
{
    string Name { get; }

    Task<IReadOnlyList<PlannedChange>> PreviewAsync(CancellationToken cancellationToken = default);

    Task<OperationResult> ExecuteAsync(CancellationToken cancellationToken = default);
}
