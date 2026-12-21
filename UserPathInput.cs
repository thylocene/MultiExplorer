namespace MultiExplorer;

/// <summary>
/// Expands folder paths typed by the user: a leading <c>~</c> becomes the user's home
/// directory, then <c>%VARIABLE%</c> references are expanded.
/// </summary>
internal static class UserPathInput
{
    internal static string Expand(string input) =>
        Expand(input, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal static string Expand(string input, string homeDirectory)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(homeDirectory);
        return Environment.ExpandEnvironmentVariables(ExpandHome(input, homeDirectory));
    }

    // Only "~" on its own or followed by a separator refers to the home directory.
    // Names such as "~temp" or "~$report.docx" are valid Windows names and stay unchanged.
    private static string ExpandHome(string input, string homeDirectory)
    {
        ReadOnlySpan<char> text = input.AsSpan();
        if (homeDirectory.Length == 0 || text.Length == 0 || text[0] != '~'
            || (text.Length > 1 && text[1] is not ('\\' or '/')))
            return input;

        ReadOnlySpan<char> rest = text.Length > 1 ? text[2..] : [];
        return rest.IsEmpty
            ? Path.TrimEndingDirectorySeparator(homeDirectory)
            : Path.Join(homeDirectory.AsSpan(), rest);
    }
}
