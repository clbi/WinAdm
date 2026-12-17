using WinAdm.Core.Model;

namespace WinAdm.Core.Search;

public sealed record SearchHit(DirectoryObject Object, int Score);

/// <summary>
/// In-memory quick search over users, groups and devices. Every word in the query must match
/// the start of some word in the object's name or terms. Name matches rank above other matches.
/// </summary>
public sealed class SearchIndex
{
    private readonly IReadOnlyList<Entry> _entries;

    public SearchIndex(IEnumerable<DirectoryObject> objects)
    {
        _entries = objects.Select(o => new Entry(o, Words(o.DisplayName), o.SearchTerms.SelectMany(Words).ToArray())).ToList();
    }

    public int Count => _entries.Count;

    public IReadOnlyList<SearchHit> Search(string query, int max = 50, DirectoryObjectKind? kind = null)
    {
        var tokens = Words(query);
        if (tokens.Length == 0)
        {
            return [];
        }

        var hits = new List<SearchHit>();
        foreach (var entry in _entries)
        {
            if (kind is not null && entry.Object.Kind != kind)
            {
                continue;
            }

            var score = Score(entry, tokens);
            if (score > 0)
            {
                hits.Add(new SearchHit(entry.Object, score));
            }
        }

        return hits
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.Object.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Take(max)
            .ToList();
    }

    private static int Score(Entry entry, string[] tokens)
    {
        var total = 0;
        foreach (var token in tokens)
        {
            var best = 0;
            foreach (var word in entry.NameWords)
            {
                if (word == token) { best = Math.Max(best, 4); }
                else if (word.StartsWith(token, StringComparison.Ordinal)) { best = Math.Max(best, 3); }
            }

            if (best == 0)
            {
                foreach (var word in entry.TermWords)
                {
                    if (word == token) { best = Math.Max(best, 2); }
                    else if (word.StartsWith(token, StringComparison.Ordinal)) { best = Math.Max(best, 1); }
                }
            }

            if (best == 0)
            {
                return 0;
            }

            total += best;
        }

        return total;
    }

    private static readonly char[] Separators = [' ', '.', '@', '-', '_', ',', '\\', '/', '(', ')'];

    internal static string[] Words(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : text.ToLowerInvariant().Split(Separators, StringSplitOptions.RemoveEmptyEntries);

    private sealed record Entry(DirectoryObject Object, string[] NameWords, string[] TermWords);
}
