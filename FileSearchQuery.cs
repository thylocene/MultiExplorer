using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace MultiExplorer;

internal sealed class FileNameSearchExpression
{
    private readonly Pattern[][] _includes;
    private readonly Pattern[] _excludes;

    internal FileNameSearchExpression(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (expression.Length > 8192)
            throw new ArgumentException("The file name expression is too long.");
        string[] parts = Regex.Split(expression.Trim(), @"(?:^|;)\s*NOT\s*:",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (parts.Length > 2)
            throw new ArgumentException("Use one NOT: followed by the excluded names, separated by semicolons.");
        _includes = parts[0].Split(':', StringSplitOptions.TrimEntries)
            .Where(part => part.Length > 0).Select(SplitPatterns).ToArray();
        _excludes = parts.Length == 2 ? SplitPatterns(parts[1]) : [];
        if (parts.Length == 2 && _excludes.Length == 0)
            throw new ArgumentException("Enter at least one file name expression after NOT:.");
    }

    private static Pattern[] SplitPatterns(string value) => value.Split(';',
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(pattern => new Pattern(pattern.IndexOfAny(['*', '?']) >= 0
            ? FileSystemName.TranslateWin32Expression(pattern.ToUpperInvariant()) : pattern,
            pattern.IndexOfAny(['*', '?']) >= 0)).ToArray();

    internal bool Matches(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        // This runs for every enumerated file. Avoid allocating captured LINQ
        // predicates for each name and each group of alternative patterns.
        foreach (Pattern[] group in _includes)
        {
            bool matched = false;
            foreach (Pattern pattern in group)
            {
                if (!pattern.Matches(name)) continue;
                matched = true;
                break;
            }
            if (!matched) return false;
        }
        foreach (Pattern pattern in _excludes)
            if (pattern.Matches(name)) return false;
        return true;
    }

    private sealed record Pattern(string Value, bool Wildcard)
    {
        internal bool Matches(string name) => Wildcard
            ? FileSystemName.MatchesWin32Expression(Value, name, ignoreCase: true)
            : name.Contains(Value, StringComparison.OrdinalIgnoreCase);
    }
}

internal static class SearchFolders
{
    internal static string[] Normalize(string input, bool recursive)
    {
        ArgumentNullException.ThrowIfNull(input);
        string[] paths = Split(input)
            .Select(Environment.ExpandEnvironmentVariables)
            .Select(path => Path.IsPathFullyQualified(path)
                ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path))
                : throw new ArgumentException($"Use a full folder path: {path}"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length == 0)
            throw new ArgumentException("Choose at least one folder in Look in.");
        return recursive
            ? paths.Where(path => !paths.Any(parent =>
                !path.Equals(parent, StringComparison.OrdinalIgnoreCase)
                && path.StartsWith(Path.EndsInDirectorySeparator(parent)
                    ? parent : parent + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))).ToArray()
            : paths;
    }

    internal static string Format(IEnumerable<string> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return string.Join(";", folders.Select(path =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (path.Contains('"'))
                throw new ArgumentException("A folder path cannot contain a double quote.", nameof(folders));
            return path.Contains(';') || path.AsSpan().Trim().Length != path.Length
                ? $"\"{path}\"" : path;
        }));
    }

    private static IEnumerable<string> Split(string input)
    {
        int position = 0;
        while (position < input.Length)
        {
            while (position < input.Length && (char.IsWhiteSpace(input[position]) || input[position] == ';'))
                position++;
            if (position == input.Length) yield break;

            string path;
            if (input[position] == '"')
            {
                int start = ++position;
                int end = input.IndexOf('"', start);
                if (end < 0)
                    throw new ArgumentException("Close the quoted folder path in Look in.", nameof(input));
                path = input[start..end];
                position = end + 1;
                while (position < input.Length && char.IsWhiteSpace(input[position])) position++;
                if (position < input.Length && input[position] != ';')
                    throw new ArgumentException("Separate folder paths with a semicolon after the closing quote.", nameof(input));
            }
            else
            {
                int start = position;
                while (position < input.Length && input[position] != ';')
                {
                    if (input[position] == '"')
                        throw new ArgumentException("Put double quotes around the whole folder path.", nameof(input));
                    position++;
                }
                path = input[start..position].Trim();
            }
            if (path.Length > 0) yield return path;
        }
    }
}

/// <summary>Whole-file Boolean matching, or a regular expression with line anchors.</summary>
internal sealed class TextSearchExpression
{
    private abstract record Node
    {
        internal abstract bool Evaluate(long[] counts);
        internal abstract void CollectPositive(HashSet<int> terms, bool negated);
    }
    private sealed record Term(int Index) : Node
    {
        internal override bool Evaluate(long[] counts) => counts[Index] > 0;
        internal override void CollectPositive(HashSet<int> terms, bool negated)
        {
            if (!negated) terms.Add(Index);
        }
    }
    private sealed record Negation(Node Child) : Node
    {
        internal override bool Evaluate(long[] counts) => !Child.Evaluate(counts);
        internal override void CollectPositive(HashSet<int> terms, bool negated) =>
            Child.CollectPositive(terms, !negated);
    }
    private sealed record Binary(Node Left, Node Right, bool IsOr) : Node
    {
        internal override bool Evaluate(long[] counts) => IsOr
            ? Left.Evaluate(counts) || Right.Evaluate(counts)
            : Left.Evaluate(counts) && Right.Evaluate(counts);
        internal override void CollectPositive(HashSet<int> terms, bool negated)
        {
            Left.CollectPositive(terms, negated);
            Right.CollectPositive(terms, negated);
        }
    }
    private enum Kind { Word, And, Or, Not, Open, Close, End }
    private readonly record struct Token(Kind Kind, string Text);
    private readonly List<Token> _tokens = [];
    private readonly List<string> _terms = [];
    private readonly Node _root;
    private int _position;
    private int _depth;
    internal IReadOnlyList<string> Terms => _terms;
    internal HashSet<int> PositiveTerms { get; } = [];
    internal bool MatchCase { get; }
    internal Regex? RegularExpression { get; }

    internal TextSearchExpression(string expression, bool matchCase, bool useRegex = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        if (expression.Length > 8192)
            throw new ArgumentException("The containing text expression is too long (maximum 8,192 characters).");
        MatchCase = matchCase;
        if (useRegex)
        {
            // Compiled once per search expression and then reused for every file
            // in the run; the compile cost is repaid after the first match.
            RegularExpression = new Regex(expression,
                RegexOptions.Multiline | RegexOptions.CultureInvariant
                | RegexOptions.Compiled
                | (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase),
                TimeSpan.FromSeconds(1));
            _terms.Add(expression);
            _root = new Term(0);
            PositiveTerms.Add(0);
            return;
        }
        Tokenize(expression);
        _root = ParseOr();
        if (Current.Kind != Kind.End)
            throw new ArgumentException($"Unexpected '{Current.Text}' in Containing text.");
        _root.CollectPositive(PositiveTerms, negated: false);
    }

    internal bool Matches(long[] counts) => _root.Evaluate(counts);
    private Token Current => _tokens[_position];

    private void Tokenize(string expression)
    {
        for (int index = 0; index < expression.Length;)
        {
            char c = expression[index];
            if (char.IsWhiteSpace(c)) { index++; continue; }
            if (c is '(' or ')')
            {
                _tokens.Add(new(c == '(' ? Kind.Open : Kind.Close, c.ToString()));
                index++;
                continue;
            }
            if (c == '"')
            {
                int start = ++index;
                while (index < expression.Length && expression[index] != '"') index++;
                if (index == expression.Length)
                    throw new ArgumentException("Close the quoted phrase in Containing text.");
                string phrase = expression[start..index++];
                if (phrase.Length == 0) throw new ArgumentException("A quoted phrase cannot be empty.");
                _tokens.Add(new(Kind.Word, phrase));
                continue;
            }
            int wordStart = index;
            while (index < expression.Length && !char.IsWhiteSpace(expression[index])
                   && expression[index] is not ('(' or ')' or '"')) index++;
            string word = expression[wordStart..index];
            Kind kind = word.ToUpperInvariant() switch
            {
                "AND" => Kind.And, "OR" => Kind.Or, "NOT" => Kind.Not, _ => Kind.Word,
            };
            _tokens.Add(new(kind, word));
        }
        if (_tokens.Count > 512)
            throw new ArgumentException("The containing text expression has too many terms.");
        _tokens.Add(new(Kind.End, "end of expression"));
    }

    private Node ParseOr()
    {
        Node left = ParseAnd();
        while (Current.Kind == Kind.Or) { _position++; left = new Binary(left, ParseAnd(), true); }
        return left;
    }

    private Node ParseAnd()
    {
        Node left = ParseUnary();
        while (Current.Kind is Kind.And or Kind.Word or Kind.Not or Kind.Open)
        {
            if (Current.Kind == Kind.And) _position++;
            left = new Binary(left, ParseUnary(), false);
        }
        return left;
    }

    private Node ParseUnary()
    {
        if (++_depth > 64) throw new ArgumentException("Containing text has too many nested expressions.");
        try
        {
            Token token = Current;
            _position++;
            if (token.Kind == Kind.Not) return new Negation(ParseUnary());
            if (token.Kind == Kind.Open)
            {
                Node node = ParseOr();
                if (Current.Kind != Kind.Close)
                    throw new ArgumentException("Close the parentheses in Containing text.");
                _position++;
                return node;
            }
            if (token.Kind != Kind.Word)
                throw new ArgumentException($"Expected a word or phrase before '{token.Text}'.");
            StringComparison comparison = MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            int index = _terms.FindIndex(term => term.Equals(token.Text, comparison));
            if (index < 0) { index = _terms.Count; _terms.Add(token.Text); }
            return new Term(index);
        }
        finally { _depth--; }
    }
}
