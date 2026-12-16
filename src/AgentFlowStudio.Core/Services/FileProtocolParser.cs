using System.Text.RegularExpressions;

namespace AgentFlowStudio.Core.Services;

public enum ParsedTestVerdict
{
    Unknown,
    Pass,
    FixedNeedsRetest,
    Fail
}

public sealed record ParsedFileBlock(string RelativePath, string Content);

public static partial class FileProtocolParser
{
    [GeneratedRegex(@"<<<FILE:(?<path>[^\r\n>]+)>>>\r?\n(?<content>[\s\S]*?)<<<END_FILE>>>", RegexOptions.Compiled)]
    private static partial Regex ExplicitFileRegex();

    [GeneratedRegex(@"(?:^|\r?\n)(?:#{1,6}\s*(?:File|文件)\s*[:：]\s*`?(?<p1>[^`\r\n]+)`?|\*\*(?:File|文件)?\s*[:：]?\s*`?(?<p2>[^`\r\n]+)`?\*\*)\r?\n```[^\r\n]*\r?\n(?<content>[\s\S]*?)\r?\n```", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownFileRegex();

    [GeneratedRegex(@"```[a-zA-Z0-9_+-]+:(?<path>[^\r\n\s`]+)\r?\n(?<content>[\s\S]*?)\r?\n```", RegexOptions.Compiled)]
    private static partial Regex FencedHeaderFileRegex();

    [GeneratedRegex(@"<<<VERDICT:(?<verdict>[A-Z_]+)>>>", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex VerdictTagRegex();

    public static List<ParsedFileBlock> ParseFileBlocks(string text)
    {
        var results = new List<ParsedFileBlock>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return results;
        }

        foreach (Match match in ExplicitFileRegex().Matches(text))
        {
            var rawPath = match.Groups["path"].Value.Trim();
            var content = match.Groups["content"].Value;
            if (TryNormalizeSafeRelativePath(rawPath, out var safePath))
            {
                results.Add(new ParsedFileBlock(safePath, content));
            }
        }

        if (results.Count > 0)
        {
            return DeduplicateKeepLast(results);
        }

        foreach (Match match in FencedHeaderFileRegex().Matches(text))
        {
            var rawPath = match.Groups["path"].Value.Trim();
            var content = match.Groups["content"].Value;
            if (TryNormalizeSafeRelativePath(rawPath, out var safePath))
            {
                results.Add(new ParsedFileBlock(safePath, content));
            }
        }

        if (results.Count > 0)
        {
            return DeduplicateKeepLast(results);
        }

        foreach (Match match in MarkdownFileRegex().Matches(text))
        {
            var rawPath = !string.IsNullOrWhiteSpace(match.Groups["p1"].Value)
                ? match.Groups["p1"].Value.Trim()
                : match.Groups["p2"].Value.Trim();
            var content = match.Groups["content"].Value;
            if (LooksLikeFilePath(rawPath) && TryNormalizeSafeRelativePath(rawPath, out var safePath))
            {
                results.Add(new ParsedFileBlock(safePath, content));
            }
        }

        return DeduplicateKeepLast(results);
    }

    public static async Task<List<string>> ApplyFileBlocksAsync(
        string workspacePath,
        IReadOnlyList<ParsedFileBlock> blocks,
        CancellationToken cancellationToken)
    {
        var written = new List<string>();
        var fullWorkspaceRoot = Path.GetFullPath(workspacePath);
        if (!fullWorkspaceRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullWorkspaceRoot += Path.DirectorySeparatorChar;
        }

        foreach (var block in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryNormalizeSafeRelativePath(block.RelativePath, out var safeRelative))
            {
                continue;
            }

            var targetFullPath = Path.GetFullPath(Path.Combine(fullWorkspaceRoot, safeRelative));
            if (!targetFullPath.StartsWith(fullWorkspaceRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var dir = Path.GetDirectoryName(targetFullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            await File.WriteAllTextAsync(targetFullPath, block.Content, cancellationToken);
            written.Add(safeRelative.Replace('\\', '/'));
        }

        return written;
    }

    public static ParsedTestVerdict ParseVerdict(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ParsedTestVerdict.Unknown;
        }

        var matches = VerdictTagRegex().Matches(text);
        if (matches.Count > 0)
        {
            var last = matches[^1].Groups["verdict"].Value.Trim().ToUpperInvariant();
            return last switch
            {
                "PASS" or "PASSED" or "OK" or "NO_BUGS" => ParsedTestVerdict.Pass,
                "FIXED_RETEST" or "RETEST" or "FIXED" => ParsedTestVerdict.FixedNeedsRetest,
                "FAIL" or "FAILED" or "BUGS_FOUND" => ParsedTestVerdict.Fail,
                _ => ParsedTestVerdict.Unknown
            };
        }

        if (Regex.IsMatch(text, @"\bSTATUS\s*:\s*PASS\b", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(text, @"""passed""\s*:\s*true", RegexOptions.IgnoreCase))
        {
            return ParsedTestVerdict.Pass;
        }

        if (Regex.IsMatch(text, @"\bSTATUS\s*:\s*FAIL\b", RegexOptions.IgnoreCase) ||
            Regex.IsMatch(text, @"""passed""\s*:\s*false", RegexOptions.IgnoreCase))
        {
            return ParsedTestVerdict.Fail;
        }

        return ParsedTestVerdict.Unknown;
    }

    public static bool TryNormalizeSafeRelativePath(string rawPath, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        var cleaned = rawPath.Trim().Trim('"', '\'', '`');
        cleaned = cleaned.Replace('\\', '/');
        while (cleaned.StartsWith("./", StringComparison.Ordinal))
        {
            cleaned = cleaned[2..];
        }

        if (string.IsNullOrWhiteSpace(cleaned) ||
            cleaned.StartsWith('/') ||
            cleaned.Contains(':') ||
            cleaned.Contains('\0'))
        {
            return false;
        }

        var segments = cleaned.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s is "." or ".."))
        {
            return false;
        }

        if (segments[0].Equals(".agentflow", StringComparison.OrdinalIgnoreCase) ||
            segments[0].Equals("agent_sessions", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        normalized = Path.Combine(segments);
        return true;
    }

    private static bool LooksLikeFilePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 || value.Contains(' '))
        {
            return false;
        }

        return value.Contains('.') || value.Contains('/') || value.Contains('\\');
    }

    private static List<ParsedFileBlock> DeduplicateKeepLast(List<ParsedFileBlock> list)
    {
        var map = new Dictionary<string, ParsedFileBlock>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var item in list)
        {
            if (!map.ContainsKey(item.RelativePath))
            {
                order.Add(item.RelativePath);
            }

            map[item.RelativePath] = item;
        }

        return order.Select(k => map[k]).ToList();
    }
}
