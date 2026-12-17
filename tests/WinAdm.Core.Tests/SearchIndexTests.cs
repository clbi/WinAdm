using WinAdm.Core.Model;
using WinAdm.Core.Search;

namespace WinAdm.Core.Tests;

public class SearchIndexTests
{
    private static UserSummary User(string id, string name, string upn, string? dept = null) =>
        new(id, name, DirectorySource.Hybrid, upn, null, upn, dept, null, true);

    private static readonly SearchIndex Index = new(new DirectoryObject[]
    {
        User("1", "Anna Svensson", "anna.svensson@fab.example", "Finance"),
        User("2", "Anders Berg", "anders.berg@fab.example", "IT"),
        User("3", "Sara Annander", "sara.annander@fab.example", "HR"),
        new GroupSummary("g1", "SG-Finance", DirectorySource.ActiveDirectory, GroupType.Security, null, "All staff in Finance", 3),
        new DeviceSummary("d1", "FAB-PC-0001", DirectorySource.EntraId, "Windows 11", "anna.svensson@fab.example", true, null),
    });

    [Fact]
    public void Empty_query_returns_nothing() => Assert.Empty(Index.Search("   "));

    [Fact]
    public void Name_prefix_matches_and_ranks_exact_word_first()
    {
        var hits = Index.Search("ann");

        Assert.Equal(["Anna Svensson", "Sara Annander"], hits.Where(h => h.Object is UserSummary).Select(h => h.Object.DisplayName));
    }

    [Fact]
    public void Every_word_must_match()
    {
        var hits = Index.Search("anna berg");

        Assert.Empty(hits);
    }

    [Fact]
    public void Name_matches_rank_above_term_matches()
    {
        var hits = Index.Search("finance");

        Assert.Equal("SG-Finance", hits[0].Object.DisplayName);
        Assert.Contains(hits, h => h.Object.DisplayName == "Anna Svensson");
    }

    [Fact]
    public void Matches_on_upn()
    {
        var hits = Index.Search("anna.svensson@fab");

        Assert.Contains(hits, h => h.Object.Id == "1");
        Assert.Contains(hits, h => h.Object.Id == "d1");
    }

    [Fact]
    public void Can_filter_by_kind()
    {
        var hits = Index.Search("anna", kind: DirectoryObjectKind.Device);

        Assert.Equal("d1", Assert.Single(hits).Object.Id);
    }

    [Fact]
    public void Is_case_insensitive() => Assert.NotEmpty(Index.Search("ANDERS"));
}
