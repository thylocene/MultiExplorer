namespace MultiExplorer.Tests;

/// <summary>Reports unavailable opt-in diagnostics as skipped during discovery.</summary>
internal sealed class OptionalFactAttribute(params string[] requirements) : FactAttribute
{
    public override string? Skip { get; set; } = OptionalTestEnvironment.GetSkipReason(requirements,
        Environment.GetEnvironmentVariable);
}

internal static class OptionalTestEnvironment
{
    internal static string? GetSkipReason(IReadOnlyList<string> requirements, Func<string, string?> readEnvironment)
    {
        ArgumentNullException.ThrowIfNull(requirements);
        ArgumentNullException.ThrowIfNull(readEnvironment);
        string[] missing = requirements.Where(requirement =>
        {
            int separator = requirement.IndexOf('=');
            string name = separator < 0 ? requirement : requirement[..separator];
            string? value = readEnvironment(name);
            return separator < 0 ? string.IsNullOrWhiteSpace(value)
                : !string.Equals(value, requirement[(separator + 1)..], StringComparison.Ordinal);
        }).ToArray();
        return missing.Length == 0 ? null : "Optional test requires " + string.Join(", ", missing)
            + "; set prerequisites before test discovery.";
    }

    internal static string Require(string name, string? expected = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string requirement = expected is null ? name : name + "=" + expected;
        string? reason = GetSkipReason([requirement], Environment.GetEnvironmentVariable);
        if (reason is not null) throw new InvalidOperationException("Prerequisites changed after discovery. " + reason);
        return Environment.GetEnvironmentVariable(name)!;
    }
}
