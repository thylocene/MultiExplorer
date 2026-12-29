namespace MultiExplorer.Tests;

public sealed class UserPathInputTests
{
    private const string Home = @"C:\Users\Example";

    [Theory]
    [InlineData("~", Home)]
    [InlineData(@"~\", Home)]
    [InlineData("~/", Home)]
    [InlineData(@"~\Documents", @"C:\Users\Example\Documents")]
    [InlineData("~/Documents", @"C:\Users\Example\Documents")]
    [InlineData(@"~\Documents\Reports", @"C:\Users\Example\Documents\Reports")]
    [InlineData("~temp", "~temp")]
    [InlineData("~$report.docx", "~$report.docx")]
    [InlineData(@"C:\Data\~", @"C:\Data\~")]
    [InlineData(@"C:\Data\~\Child", @"C:\Data\~\Child")]
    [InlineData(@"\\server\share", @"\\server\share")]
    [InlineData("", "")]
    public void ExpandsOnlyALeadingHomeReference(string input, string expected) =>
        Assert.Equal(expected, UserPathInput.Expand(input, Home));

    [Fact]
    public void TrailingSeparatorOnTheHomeDirectoryIsNotDuplicated() =>
        Assert.Equal(@"C:\Users\Example\Documents", UserPathInput.Expand(@"~\Documents", Home + @"\"));

    [Fact]
    public void EnvironmentVariablesAreStillExpanded()
    {
        string expected = Environment.ExpandEnvironmentVariables(@"%TEMP%\Folder");
        Assert.Equal(expected, UserPathInput.Expand(@"%TEMP%\Folder", Home));
    }

    [Fact]
    public void DefaultExpansionUsesTheUserProfileDirectory()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(home, UserPathInput.Expand("~"));
        Assert.Equal(Path.Combine(home, "Desktop"), UserPathInput.Expand(@"~\Desktop"));
    }

    [Fact]
    public void SearchLookInAcceptsTheHomeReference()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal([Path.Combine(home, "Documents")], SearchFolders.Normalize(@"~\Documents", recursive: false));
    }
}
