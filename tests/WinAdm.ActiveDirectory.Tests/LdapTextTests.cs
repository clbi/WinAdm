namespace WinAdm.ActiveDirectory.Tests;

public class LdapTextTests
{
    [Theory]
    [InlineData("S-1-5-21-3623811015-3361044348-30300820-1013")]
    [InlineData("S-1-5-32-544")]
    public void Sid_round_trips(string sid) => Assert.Equal(sid, LdapText.SidToString(LdapText.SidToBytes(sid)));

    [Fact]
    public void Known_binary_sid_is_decoded()
    {
        // BUILTIN\Administrators
        byte[] bytes = [1, 2, 0, 0, 0, 0, 0, 5, 32, 0, 0, 0, 32, 2, 0, 0];
        Assert.Equal("S-1-5-32-544", LdapText.SidToString(bytes));
    }

    [Theory]
    [InlineData("Anna Andersson", "Anna Andersson")]
    [InlineData("Berg, Bo", @"Berg\, Bo")]
    [InlineData("#1 fan ", @"\#1 fan\ ")]
    [InlineData("a+b=c<d>;\"e\\", @"a\+b\=c\<d\>\;\""e\\")]
    public void Rdn_values_are_escaped(string value, string expected) => Assert.Equal(expected, LdapText.EscapeRdnValue(value));

    [Fact]
    public void Rdn_and_parent_respect_escaped_commas()
    {
        const string dn = @"CN=Berg\, Bo,OU=Users,DC=corp,DC=example";
        Assert.Equal(@"CN=Berg\, Bo", LdapText.FirstRdn(dn));
        Assert.Equal("OU=Users,DC=corp,DC=example", LdapText.Parent(dn));
    }
}
