namespace MultiExplorer.Tests;

public sealed class OptionalTestEnvironmentTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData(" ", true)]
    [InlineData("0", false)]
    [InlineData("fixture.docx", false)]
    public void MissingFixtureProducesASkipReason(string? value, bool skipped) =>
        Assert.Equal(skipped, OptionalTestEnvironment.GetSkipReason(["FIXTURE"], _ => value) is not null);

    [Theory]
    [InlineData(null, true)]
    [InlineData("0", true)]
    [InlineData("true", true)]
    [InlineData("1", false)]
    public void BenchmarkRequiresItsExplicitOptInValue(string? value, bool skipped) =>
        Assert.Equal(skipped, OptionalTestEnvironment.GetSkipReason(["BENCHMARK=1"], _ => value) is not null);

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("designated-root", null, true)]
    [InlineData(null, "1", true)]
    [InlineData("designated-root", "1", false)]
    public void AllPrerequisitesMustBePresent(string? root, string? benchmark, bool skipped)
    {
        string? reason = OptionalTestEnvironment.GetSkipReason(["ROOT", "BENCHMARK=1"],
            name => name == "ROOT" ? root : benchmark);
        Assert.Equal(skipped, reason is not null);
        if (root is null) Assert.Contains("ROOT", reason);
        if (benchmark != "1") Assert.Contains("BENCHMARK=1", reason);
    }
}
