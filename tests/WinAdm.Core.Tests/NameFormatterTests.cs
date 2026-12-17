using WinAdm.Core.Onboarding;

namespace WinAdm.Core.Tests;

public class NameFormatterTests
{
    [Theory]
    [InlineData("{first}.{last}", "Anna", "Berg", "anna.berg")]
    [InlineData("{f}{last}", "Anna", "Berg", "aberg")]
    [InlineData("{first:3}{last:3}", "Åsa", "Öberg", "asaobe")]
    [InlineData("{first}.{last}", "Åsa-Märta", "Ågren Øst", "asa-marta.agrenost")]
    [InlineData("{first}.{last}", "José", "Müller-Lüdenscheidt", "jose.muller-ludenscheidt")]
    [InlineData("{first}.{last}", "Jürgen", "Weiß", "jurgen.weiss")]
    [InlineData("{first:3}{last:3}", "Bo", "af Klint", "boafk")]
    [InlineData("{first}.{last}", "Anna", "O'Brien", "anna.obrien")]
    public void Identifiers_are_lower_case_ascii(string format, string first, string last, string expected) =>
        Assert.Equal(expected, NameFormatter.FormatIdentifier(format, first, last));

    [Theory]
    [InlineData("{First} {Last}", "Åsa", "af Klint", "Åsa af Klint")]
    [InlineData("{Last}, {First}", "Anna", "Berg", "Berg, Anna")]
    [InlineData("{First} {L}.", "Anna", "Berg", "Anna B.")]
    public void Display_names_keep_the_name_as_typed(string format, string first, string last, string expected) =>
        Assert.Equal(expected, NameFormatter.FormatDisplayName(format, first, last));

    [Fact]
    public void Address_formats_keep_their_domain() =>
        Assert.Equal("aberg@sales.contoso.com", NameFormatter.FormatAddress("{f}{last}@Sales.Contoso.com", "Anna", "Berg"));

    [Theory]
    [InlineData("{first}.{last}", null)]
    [InlineData("{givenname}", "Unknown token {givenname}")]
    [InlineData("{first", "Unmatched")]
    [InlineData("static", "at least one name token")]
    public void Format_errors_are_explained(string format, string? expectedStart)
    {
        var error = NameFormatter.FindError(format);
        if (expectedStart is null)
        {
            Assert.Null(error);
        }
        else
        {
            Assert.Contains(expectedStart, error);
        }
    }
}
