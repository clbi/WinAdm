using WinAdm.Core.Model;
using WinAdm.Core.Search;
using WinAdm.Demo;

namespace WinAdm.Core.Tests;

public class DemoDataTests
{
    [Fact]
    public void Same_seed_gives_same_directory()
    {
        var a = new DemoData();
        var b = new DemoData();

        Assert.Equal(a.Users.Select(u => u.UserPrincipalName), b.Users.Select(u => u.UserPrincipalName));
    }

    [Fact]
    public void Upns_and_sam_names_are_unique()
    {
        var data = new DemoData(userCount: 500);

        Assert.Equal(data.Users.Count, data.Users.Select(u => u.UserPrincipalName).Distinct().Count());
        var sams = data.Users.Select(u => u.SamAccountName).OfType<string>().ToList();
        Assert.Equal(sams.Count, sams.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void Every_user_has_details()
    {
        var data = new DemoData();

        Assert.All(data.Users, u => Assert.NotNull(data.GetDetails(u.Id)));
    }

    [Fact]
    public void Group_member_counts_match_user_memberships()
    {
        var data = new DemoData();
        var memberships = data.Users.SelectMany(u => data.GetDetails(u.Id)!.Groups).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.Count());

        Assert.All(data.Groups, g => Assert.Equal(memberships.GetValueOrDefault(g.Id), g.MemberCount));
    }

    [Fact]
    public async Task Provider_feeds_search_index()
    {
        var provider = new DemoDirectoryProvider(new DemoData(), TimeSpan.Zero);

        var index = new SearchIndex(await provider.LoadAllAsync());

        Assert.NotEmpty(index.Search("finance", kind: DirectoryObjectKind.User));
        Assert.NotEmpty(index.Search("FAB-PC", kind: DirectoryObjectKind.Device));
    }
}
