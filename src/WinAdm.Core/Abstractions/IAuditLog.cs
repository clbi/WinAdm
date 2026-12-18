namespace WinAdm.Core.Abstractions;

public sealed record AuditEntry(
    DateTimeOffset Timestamp,
    string Actor,
    string Tenant,
    string Operation,
    bool Succeeded,
    IReadOnlyList<PlannedChange> Changes,
    string? Error);

public enum AuditOutcome
{
    Any,
    Succeeded,
    Failed,
}

/// <summary>
/// A filter for reading the audit log. <see cref="Since"/> is inclusive and <see cref="Until"/> exclusive.
/// <see cref="Text"/> is split into terms (words, or "quoted phrases"); every term must match, ignoring case,
/// the actor, tenant, operation, error, or any change's target, attribute or values.
/// <see cref="Actor"/> and <see cref="Operation"/> match the whole value, ignoring case.
/// </summary>
public sealed record AuditQuery(
    DateTimeOffset? Since = null,
    DateTimeOffset? Until = null,
    string? Text = null,
    AuditOutcome Outcome = AuditOutcome.Any,
    int Max = 500,
    string? Actor = null,
    string? Operation = null)
{
    /// <summary>No limit on the number of entries, for exports.</summary>
    public const int Unlimited = int.MaxValue;

    /// <summary>The search terms in <see cref="Text"/>.</summary>
    public IReadOnlyList<string> Terms => ParseTerms(Text);

    /// <summary>The reference semantics of a query. Every <see cref="IAuditLog"/> must return the same entries as this.</summary>
    public bool Matches(AuditEntry entry)
    {
        if (Since is { } since && entry.Timestamp < since)
        {
            return false;
        }

        if (Until is { } until && entry.Timestamp >= until)
        {
            return false;
        }

        if (Outcome == AuditOutcome.Succeeded && !entry.Succeeded || Outcome == AuditOutcome.Failed && entry.Succeeded)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(Actor) && !string.Equals(entry.Actor, Actor.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(Operation) && !string.Equals(entry.Operation, Operation.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Terms.All(term => MatchesTerm(entry, term));
    }

    private static bool MatchesTerm(AuditEntry entry, string text) =>
        Contains(entry.Actor, text) || Contains(entry.Tenant, text) || Contains(entry.Operation, text) || Contains(entry.Error, text)
        || entry.Changes.Any(c => Contains(c.Target, text) || Contains(c.What, text) || Contains(c.Before, text) || Contains(c.After, text));

    public static bool Contains(string? value, string text) => value is not null && value.Contains(text, StringComparison.OrdinalIgnoreCase);

    /// <summary>Splits search text into terms: words separated by spaces, or phrases in double quotes. An unclosed quote runs to the end.</summary>
    public static IReadOnlyList<string> ParseTerms(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var terms = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                i++;
                continue;
            }

            int end;
            string term;
            if (text[i] == '"')
            {
                end = text.IndexOf('"', i + 1);
                if (end < 0)
                {
                    end = text.Length;
                }

                term = text[(i + 1)..end].Trim();
                i = end + 1;
            }
            else
            {
                end = i;
                while (end < text.Length && !char.IsWhiteSpace(text[end]))
                {
                    end++;
                }

                term = text[i..end];
                i = end;
            }

            if (term.Length > 0 && !terms.Contains(term, StringComparer.OrdinalIgnoreCase))
            {
                terms.Add(term);
            }
        }

        return terms;
    }
}

/// <summary>The distinct admins and operations in the log, for filter pickers. Sorted, ignoring case.</summary>
public sealed record AuditFacets(IReadOnlyList<string> Actors, IReadOnlyList<string> Operations)
{
    public static AuditFacets From(IEnumerable<AuditEntry> entries)
    {
        var list = entries as IReadOnlyCollection<AuditEntry> ?? entries.ToList();
        return new AuditFacets(Distinct(list.Select(e => e.Actor)), Distinct(list.Select(e => e.Operation)));
    }

    /// <summary>Distinct values, ignoring case, sorted ignoring case.</summary>
    public static IReadOnlyList<string> Distinct(IEnumerable<string> values) =>
        values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>Append-only log of everything WinAdm changed. Stored locally at the customer. Nothing in the app can edit or delete entries.</summary>
public interface IAuditLog
{
    Task AppendAsync(AuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Entries matching the query, newest first, at most <see cref="AuditQuery.Max"/>.</summary>
    Task<IReadOnlyList<AuditEntry>> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AuditEntry>> ReadAsync(DateTimeOffset? since = null, int max = 500, CancellationToken cancellationToken = default) =>
        QueryAsync(new AuditQuery(Since: since, Max: max), cancellationToken);

    /// <summary>The admins and operations that appear in the log.</summary>
    async Task<AuditFacets> GetFacetsAsync(CancellationToken cancellationToken = default) =>
        AuditFacets.From(await QueryAsync(new AuditQuery(Max: AuditQuery.Unlimited), cancellationToken).ConfigureAwait(false));
}

/// <param name="IsIntact">True when every entry still matches the hash chain written when it was appended.</param>
/// <param name="EntriesChecked">How many entries were checked.</param>
/// <param name="Problem">What was wrong, and at which entry, when <paramref name="IsIntact"/> is false.</param>
public sealed record AuditIntegrityResult(bool IsIntact, int EntriesChecked, string? Problem = null);

/// <summary>An audit log that can prove its entries were not changed or removed outside the app.</summary>
public interface IVerifiableAuditLog : IAuditLog
{
    Task<AuditIntegrityResult> VerifyAsync(CancellationToken cancellationToken = default);
}
