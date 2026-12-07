using PlcOpenXml.Toolkit.Model;
using PlcOpenXml.Toolkit.Unity;

namespace PlcOpenXml.Toolkit.Audit;

public enum CrossCheckIssueKind
{
    MissingInPlc,
    DataTypeMismatch,
    AddressMismatch
}

public sealed record HmiTagRow(
    int LineNumber,
    string TagName,
    string? Address,
    string? DataType,
    string? Comment);

public sealed record CrossCheckIssue(
    CrossCheckIssueKind Kind,
    string HmiTagName,
    string Message,
    int HmiLineNumber);

public sealed record HmiCrossCheckReport(
    int HmiTagCount,
    int PlcSymbolCount,
    int MatchedCount,
    IReadOnlyList<CrossCheckIssue> Issues)
{
    public bool IsClean => Issues.Count == 0;
}

/// <summary>
/// Cross-checks an HMI/SCADA exported CSV/TSV tag table against a PLCopen XML document
/// or Schneider Unity symbol list to detect missing tags, data-type mismatches, and
/// address drift before plant commissioning.
/// </summary>
public static class HmiCsvCrossChecker
{
    public static IReadOnlyList<HmiTagRow> ParseHmiCsv(string csvContent)
    {
        if (string.IsNullOrWhiteSpace(csvContent))
            return [];

        var lines = csvContent.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        var nonEmpty = lines
            .Select((text, idx) => (LineNo: idx + 1, Text: text.TrimStart('\uFEFF')))
            .Where(x => !string.IsNullOrWhiteSpace(x.Text) && !x.Text.TrimStart().StartsWith('#'))
            .ToList();

        if (nonEmpty.Count == 0)
            return [];

        char delimiter = DetectDelimiter(nonEmpty[0].Text);
        var firstCols = SplitCsvLine(nonEmpty[0].Text, delimiter);

        int nameIdx = 0;
        int addrIdx = 1;
        int typeIdx = 2;
        int commentIdx = 3;
        int startRow = 0;

        if (LooksLikeHeader(firstCols))
        {
            startRow = 1;
            nameIdx = FindColumn(firstCols, ["tagname", "tag", "name", "symbol", "variable", "etiket"], 0);
            addrIdx = FindColumn(firstCols, ["address", "plcaddress", "addr", "register", "adres"], -1);
            typeIdx = FindColumn(firstCols, ["datatype", "type", "tip", "veritipi"], -1);
            commentIdx = FindColumn(firstCols, ["comment", "description", "aciklama", "remark"], -1);
        }

        var rows = new List<HmiTagRow>();
        for (int i = startRow; i < nonEmpty.Count; i++)
        {
            var cols = SplitCsvLine(nonEmpty[i].Text, delimiter);
            string tagName = GetCol(cols, nameIdx);
            if (string.IsNullOrWhiteSpace(tagName))
                continue;

            string? address = addrIdx >= 0 ? NullIfEmpty(GetCol(cols, addrIdx)) : null;
            string? dataType = typeIdx >= 0 ? NullIfEmpty(GetCol(cols, typeIdx)) : null;
            string? comment = commentIdx >= 0 ? NullIfEmpty(GetCol(cols, commentIdx)) : null;
            rows.Add(new HmiTagRow(nonEmpty[i].LineNo, tagName, address, dataType, comment));
        }

        return rows;
    }

    public static HmiCrossCheckReport CrossCheck(PlcOpenDocument document, IReadOnlyList<HmiTagRow> hmiTags)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(hmiTags);

        var plcSymbols = new List<(string Name, string QualifiedName, string DataType, string? Address)>();

        foreach (var gvl in document.GlobalVariableLists)
        {
            foreach (var v in gvl.Variables)
                plcSymbols.Add((v.Name, $"{gvl.Name}.{v.Name}", v.DataType, v.Address));
        }

        foreach (var pou in document.Pous)
        {
            foreach (var v in pou.Variables)
                plcSymbols.Add((v.Name, $"{pou.Name}.{v.Name}", v.DataType, v.Address));
        }

        return RunCrossCheck(plcSymbols, hmiTags);
    }

    public static HmiCrossCheckReport CrossCheck(IReadOnlyList<UnityVariable> unityVariables, IReadOnlyList<HmiTagRow> hmiTags)
    {
        ArgumentNullException.ThrowIfNull(unityVariables);
        ArgumentNullException.ThrowIfNull(hmiTags);

        var plcSymbols = unityVariables
            .Select(v => (v.Name, v.Name, v.DataType, v.Address))
            .ToList();

        return RunCrossCheck(plcSymbols, hmiTags);
    }

    private static HmiCrossCheckReport RunCrossCheck(
        List<(string Name, string QualifiedName, string DataType, string? Address)> plcSymbols,
        IReadOnlyList<HmiTagRow> hmiTags)
    {
        var byQualified = new Dictionary<string, (string Name, string QualifiedName, string DataType, string? Address)>(StringComparer.OrdinalIgnoreCase);
        var byShort = new Dictionary<string, (string Name, string QualifiedName, string DataType, string? Address)>(StringComparer.OrdinalIgnoreCase);
        var byAddress = new Dictionary<string, (string Name, string QualifiedName, string DataType, string? Address)>(StringComparer.OrdinalIgnoreCase);

        foreach (var sym in plcSymbols)
        {
            byQualified.TryAdd(sym.QualifiedName, sym);
            byShort.TryAdd(sym.Name, sym);
            if (!string.IsNullOrWhiteSpace(sym.Address))
                byAddress.TryAdd(NormalizeAddress(sym.Address), sym);
        }

        var issues = new List<CrossCheckIssue>();
        int matched = 0;

        foreach (var hmi in hmiTags)
        {
            bool found = byQualified.TryGetValue(hmi.TagName, out var plc)
                         || byShort.TryGetValue(hmi.TagName, out plc)
                         || (!string.IsNullOrWhiteSpace(hmi.Address) && byAddress.TryGetValue(NormalizeAddress(hmi.Address), out plc));

            if (!found)
            {
                issues.Add(new CrossCheckIssue(
                    CrossCheckIssueKind.MissingInPlc,
                    hmi.TagName,
                    $"HMI tag '{hmi.TagName}'{(hmi.Address is null ? "" : $" ({hmi.Address})")} was not found in PLC symbols.",
                    hmi.LineNumber));
                continue;
            }

            matched++;

            if (!string.IsNullOrWhiteSpace(hmi.DataType)
                && !AreCompatibleTypes(plc.DataType, hmi.DataType))
            {
                issues.Add(new CrossCheckIssue(
                    CrossCheckIssueKind.DataTypeMismatch,
                    hmi.TagName,
                    $"Type mismatch on '{hmi.TagName}': HMI expects '{hmi.DataType}', PLC defines '{plc.DataType}' ({plc.QualifiedName}).",
                    hmi.LineNumber));
            }

            if (!string.IsNullOrWhiteSpace(hmi.Address)
                && !string.IsNullOrWhiteSpace(plc.Address)
                && !string.Equals(NormalizeAddress(hmi.Address), NormalizeAddress(plc.Address), StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new CrossCheckIssue(
                    CrossCheckIssueKind.AddressMismatch,
                    hmi.TagName,
                    $"Address mismatch on '{hmi.TagName}': HMI points to '{hmi.Address}', PLC defines '{plc.Address}' ({plc.QualifiedName}).",
                    hmi.LineNumber));
            }
        }

        return new HmiCrossCheckReport(hmiTags.Count, plcSymbols.Count, matched, issues);
    }

    private static bool AreCompatibleTypes(string plcType, string hmiType)
    {
        string p = NormalizeType(plcType);
        string h = NormalizeType(hmiType);
        if (string.Equals(p, h, StringComparison.OrdinalIgnoreCase))
            return true;

        // Treat EBOOL/BOOL/BIT as compatible; INT16/INT, INT32/DINT, FLOAT/REAL as compatible
        return (p, h) switch
        {
            ("BOOL", "BIT") or ("BIT", "BOOL") => true,
            ("INT", "INT16") or ("INT16", "INT") => true,
            ("UINT", "UINT16") or ("UINT16", "UINT") => true,
            ("DINT", "INT32") or ("INT32", "DINT") => true,
            ("UDINT", "UINT32") or ("UINT32", "UDINT") => true,
            ("REAL", "FLOAT") or ("FLOAT", "REAL") => true,
            ("LREAL", "DOUBLE") or ("DOUBLE", "LREAL") => true,
            _ => false
        };
    }

    private static string NormalizeType(string type)
    {
        string t = type.Trim().ToUpperInvariant();
        if (t == "EBOOL") return "BOOL";
        if (t.StartsWith("STRING", StringComparison.Ordinal)) return "STRING";
        if (t.StartsWith("WSTRING", StringComparison.Ordinal)) return "WSTRING";
        return t;
    }

    private static string NormalizeAddress(string address) => address.Trim().ToUpperInvariant();

    private static char DetectDelimiter(string line)
    {
        if (line.Contains('\t')) return '\t';
        int semis = line.Count(c => c == ';');
        int commas = line.Count(c => c == ',');
        return semis >= commas && semis > 0 ? ';' : ',';
    }

    private static bool LooksLikeHeader(List<string> cols)
    {
        if (cols.Count == 0) return false;
        string first = cols[0].Trim().ToLowerInvariant().Replace("_", "").Replace(" ", "");
        return first is "name" or "tagname" or "tag" or "symbol" or "variable" or "etiket";
    }

    private static int FindColumn(List<string> headers, string[] candidates, int fallback)
    {
        for (int i = 0; i < headers.Count; i++)
        {
            string norm = headers[i].Trim().ToLowerInvariant().Replace("_", "").Replace(" ", "");
            if (candidates.Contains(norm))
                return i;
        }
        return fallback;
    }

    private static List<string> SplitCsvLine(string line, char delimiter)
    {
        var cols = new List<string>();
        bool inQuotes = false;
        var current = new System.Text.StringBuilder();

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == delimiter && !inQuotes)
            {
                cols.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        cols.Add(current.ToString().Trim());
        return cols;
    }

    private static string GetCol(List<string> cols, int index) =>
        index >= 0 && index < cols.Count ? cols[index] : string.Empty;

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s;
}
