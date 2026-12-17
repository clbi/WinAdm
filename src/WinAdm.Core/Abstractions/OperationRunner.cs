namespace WinAdm.Core.Abstractions;

/// <summary>Runs an operation and records the outcome in the audit log, whether it succeeded or threw.</summary>
public sealed class OperationRunner(IAuditLog auditLog, TimeProvider clock)
{
    public async Task<OperationResult> RunAsync(IOperation operation, Session session, CancellationToken cancellationToken = default)
    {
        OperationResult result;
        try
        {
            result = await operation.ExecuteAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            result = OperationResult.Failure(ex.Message);
        }

        await auditLog.AppendAsync(
            new AuditEntry(clock.GetUtcNow(), session.AdminUpn, session.TenantName, operation.Name, result.Succeeded, result.Applied, result.Error),
            cancellationToken).ConfigureAwait(false);

        return result;
    }
}
