using System.Text;
using System.Text.RegularExpressions;

namespace GreedyUSB.Core;

/// <summary>
/// .gitignore-style matcher. Paths are relative to the drive root and use '/' separators.
/// Supported: comments (#), negation (!), directory-only (trailing /), anchoring (leading or
/// inner /), *, ?, [abc], [!abc], **/, /**, /**/. Matching is case-insensitive.
/// Difference from git: '\' is treated as a path separator (Windows-friendly), not an escape,
/// except for a leading "\#" or "\!".
/// </summary>
public sealed class IgnoreMatcher
{
    private sealed record Rule(Regex Regex, bool Negate, bool DirOnly);

    private readonly Rule[] _rules;

    public static IgnoreMatcher Empty { get; } = new([]);

    public IgnoreMatcher(IEnumerable<string> patterns)
    {
        var rules = new List<Rule>();
        foreach (var line in patterns)
        {
            var rule = Parse(line);
            if (rule is not null)
                rules.Add(rule);
        }
        _rules = rules.ToArray();
    }

    public int RuleCount => _rules.Length;

    public static bool TryValidate(string line, out string? error)
    {
        try
        {
            Parse(line);
            error = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Evaluates the rules against this path only (not its parents). Use when walking a tree
    /// top-down and pruning excluded directories, which is how git applies the rules.
    /// </summary>
    public bool IsSelfExcluded(string relativePath, bool isDirectory)
    {
        // Last matching rule wins, so scan backwards and stop at the first hit.
        for (int i = _rules.Length - 1; i >= 0; i--)
        {
            var rule = _rules[i];
            if (rule.DirOnly && !isDirectory)
                continue;
            if (rule.Regex.IsMatch(relativePath))
                return !rule.Negate;
        }
        return false;
    }

    /// <summary>Full check: a path is excluded if it or any parent directory is excluded.</summary>
    public bool IsExcluded(string relativePath, bool isDirectory)
    {
        var path = Normalize(relativePath);
        int idx = -1;
        while ((idx = path.IndexOf('/', idx + 1)) >= 0)
        {
            if (IsSelfExcluded(path[..idx], isDirectory: true))
                return true;
        }
        return IsSelfExcluded(path, isDirectory);
    }

    public static string Normalize(string relativePath) =>
        relativePath.Replace('\\', '/').Trim('/');

    private static Rule? Parse(string raw)
    {
        var line = (raw ?? "").Trim();
        if (line.Length == 0 || line[0] == '#')
            return null;

        bool negate = false;
        if (line[0] == '!')
        {
            negate = true;
            line = line[1..];
        }
        else if (line.StartsWith(@"\#", StringComparison.Ordinal) || line.StartsWith(@"\!", StringComparison.Ordinal))
        {
            line = line[1..];
        }

        line = line.Replace('\\', '/');
        bool dirOnly = line.EndsWith('/');
        line = line.TrimEnd('/');
        if (line.Length == 0)
            return null;

        // A slash anywhere except the end anchors the pattern to the root.
        bool anchored = line.Contains('/');
        line = line.TrimStart('/');
        if (line.Length == 0)
            return null;

        var regex = new Regex(ToRegex(line, anchored),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return new Rule(regex, negate, dirOnly);
    }

    internal static string ToRegex(string pattern, bool anchored)
    {
        var sb = new StringBuilder("^");
        if (!anchored)
            sb.Append("(?:.*/)?");

        int i = 0;
        while (i < pattern.Length)
        {
            char c = pattern[i];
            if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                int end = i + 2;
                while (end < pattern.Length && pattern[end] == '*')
                    end++;
                bool segStart = i == 0 || pattern[i - 1] == '/';
                bool segEnd = end == pattern.Length || pattern[end] == '/';
                if (segStart && segEnd)
                {
                    if (end == pattern.Length)
                    {
                        sb.Append(".*");            // "foo/**" or "**"
                        i = end;
                    }
                    else
                    {
                        sb.Append("(?:.*/)?");      // "**/" — zero or more directories
                        i = end + 1;
                    }
                    continue;
                }
                sb.Append("[^/]*");                 // "a**b" behaves like "a*b"
                i = end;
                continue;
            }

            switch (c)
            {
                case '*':
                    sb.Append("[^/]*");
                    i++;
                    break;
                case '?':
                    sb.Append("[^/]");
                    i++;
                    break;
                case '[':
                    i = AppendCharClass(pattern, i, sb);
                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    i++;
                    break;
            }
        }

        sb.Append('$');
        return sb.ToString();
    }

    private static int AppendCharClass(string pattern, int start, StringBuilder sb)
    {
        int j = start + 1;
        if (j < pattern.Length && (pattern[j] == '!' || pattern[j] == '^'))
            j++;
        if (j < pattern.Length && pattern[j] == ']')
            j++;                                    // literal ']' as first member
        while (j < pattern.Length && pattern[j] != ']')
            j++;

        if (j >= pattern.Length)
        {
            sb.Append(@"\[");                       // unterminated: treat '[' literally
            return start + 1;
        }

        var body = pattern.Substring(start + 1, j - start - 1);
        bool negated = body.Length > 0 && (body[0] == '!' || body[0] == '^');
        if (negated)
            body = body[1..];

        sb.Append('[');
        if (negated)
            sb.Append('^');
        foreach (var ch in body)
        {
            if (ch is '\\' or '[' or ']' or '^')
                sb.Append('\\');
            sb.Append(ch);
        }
        if (negated)
            sb.Append('/');                         // never match a separator
        sb.Append(']');
        return j + 1;
    }
}
