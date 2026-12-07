namespace PlcOpenXml.Toolkit.PlcOpen;

public enum LineDiffKind
{
    Context,
    Added,
    Removed
}

public sealed record LineDiffEntry(
    LineDiffKind Kind,
    int? OldLineNumber,
    int? NewLineNumber,
    string Text);

public sealed record LineDiffHunk(
    int OldStart,
    int OldCount,
    int NewStart,
    int NewCount,
    IReadOnlyList<LineDiffEntry> Lines);

/// <summary>
/// Dependency-free LCS line differ for Structured Text (ST) and IEC textual bodies,
/// producing standard unified diff hunks.
/// </summary>
public static class StructuredTextLineDiffer
{
    public static IReadOnlyList<LineDiffHunk> ComputeHunks(
        string baselineText,
        string targetText,
        int contextLines = 3,
        bool ignoreTrailingWhitespace = true)
    {
        var oldLines = SplitLines(baselineText);
        var newLines = SplitLines(targetText);

        var ops = ComputeDiffEntries(oldLines, newLines, ignoreTrailingWhitespace);
        if (ops.All(o => o.Kind == LineDiffKind.Context))
            return [];

        return BuildHunks(ops, Math.Max(0, contextLines));
    }

    private static string[] SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        return PlcOpenXmlParser.NormalizeLineEndings(text).Split('\n');
    }

    private static List<LineDiffEntry> ComputeDiffEntries(
        string[] oldLines,
        string[] newLines,
        bool ignoreTrailingWhitespace)
    {
        bool Equal(string a, string b) =>
            ignoreTrailingWhitespace
                ? string.Equals(a.TrimEnd(), b.TrimEnd(), StringComparison.Ordinal)
                : string.Equals(a, b, StringComparison.Ordinal);

        // Trim common prefix and suffix to keep DP table compact on large POUs
        int prefix = 0;
        int maxPrefix = Math.Min(oldLines.Length, newLines.Length);
        while (prefix < maxPrefix && Equal(oldLines[prefix], newLines[prefix]))
            prefix++;

        int suffix = 0;
        while (suffix < oldLines.Length - prefix
               && suffix < newLines.Length - prefix
               && Equal(oldLines[oldLines.Length - 1 - suffix], newLines[newLines.Length - 1 - suffix]))
            suffix++;

        var result = new List<LineDiffEntry>(oldLines.Length + newLines.Length);
        for (int i = 0; i < prefix; i++)
            result.Add(new LineDiffEntry(LineDiffKind.Context, i + 1, i + 1, newLines[i]));

        int oldMidLen = oldLines.Length - prefix - suffix;
        int newMidLen = newLines.Length - prefix - suffix;

        if (oldMidLen > 0 || newMidLen > 0)
        {
            var dp = new int[oldMidLen + 1, newMidLen + 1];
            for (int i = oldMidLen - 1; i >= 0; i--)
            {
                for (int j = newMidLen - 1; j >= 0; j--)
                {
                    dp[i, j] = Equal(oldLines[prefix + i], newLines[prefix + j])
                        ? dp[i + 1, j + 1] + 1
                        : Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }

            int x = 0, y = 0;
            while (x < oldMidLen && y < newMidLen)
            {
                if (Equal(oldLines[prefix + x], newLines[prefix + y]))
                {
                    result.Add(new LineDiffEntry(LineDiffKind.Context, prefix + x + 1, prefix + y + 1, newLines[prefix + y]));
                    x++;
                    y++;
                }
                else if (dp[x + 1, y] >= dp[x, y + 1])
                {
                    result.Add(new LineDiffEntry(LineDiffKind.Removed, prefix + x + 1, null, oldLines[prefix + x]));
                    x++;
                }
                else
                {
                    result.Add(new LineDiffEntry(LineDiffKind.Added, null, prefix + y + 1, newLines[prefix + y]));
                    y++;
                }
            }

            while (x < oldMidLen)
            {
                result.Add(new LineDiffEntry(LineDiffKind.Removed, prefix + x + 1, null, oldLines[prefix + x]));
                x++;
            }

            while (y < newMidLen)
            {
                result.Add(new LineDiffEntry(LineDiffKind.Added, null, prefix + y + 1, newLines[prefix + y]));
                y++;
            }
        }

        for (int i = 0; i < suffix; i++)
        {
            int oldIdx = oldLines.Length - suffix + i;
            int newIdx = newLines.Length - suffix + i;
            result.Add(new LineDiffEntry(LineDiffKind.Context, oldIdx + 1, newIdx + 1, newLines[newIdx]));
        }

        return result;
    }

    private static List<LineDiffHunk> BuildHunks(List<LineDiffEntry> entries, int contextLines)
    {
        var changeIndices = new List<int>();
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].Kind != LineDiffKind.Context)
                changeIndices.Add(i);
        }

        if (changeIndices.Count == 0)
            return [];

        var hunks = new List<LineDiffHunk>();
        int rangeStart = Math.Max(0, changeIndices[0] - contextLines);
        int rangeEnd = Math.Min(entries.Count - 1, changeIndices[0] + contextLines);

        for (int c = 1; c < changeIndices.Count; c++)
        {
            int nextStart = Math.Max(0, changeIndices[c] - contextLines);
            int nextEnd = Math.Min(entries.Count - 1, changeIndices[c] + contextLines);

            if (nextStart <= rangeEnd + 1)
            {
                rangeEnd = Math.Max(rangeEnd, nextEnd);
            }
            else
            {
                hunks.Add(CreateHunk(entries, rangeStart, rangeEnd));
                rangeStart = nextStart;
                rangeEnd = nextEnd;
            }
        }

        hunks.Add(CreateHunk(entries, rangeStart, rangeEnd));
        return hunks;
    }

    private static LineDiffHunk CreateHunk(List<LineDiffEntry> entries, int start, int end)
    {
        var slice = entries.GetRange(start, end - start + 1);
        int oldStart = slice.FirstOrDefault(l => l.OldLineNumber.HasValue)?.OldLineNumber ?? 0;
        int newStart = slice.FirstOrDefault(l => l.NewLineNumber.HasValue)?.NewLineNumber ?? 0;
        int oldCount = slice.Count(l => l.Kind != LineDiffKind.Added);
        int newCount = slice.Count(l => l.Kind != LineDiffKind.Removed);
        return new LineDiffHunk(oldStart, oldCount, newStart, newCount, slice);
    }
}
