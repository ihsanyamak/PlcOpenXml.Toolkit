using PlcOpenXml.Toolkit.Model;
using PlcOpenXml.Toolkit.Unity;

namespace PlcOpenXml.Toolkit.Audit;

public enum MemoryAuditSeverity
{
    Warning,
    Error
}

public enum MemoryAuditKind
{
    InvalidAddressSyntax,
    ExactDuplicateAddress,
    PartialMemoryOverlap,
    TypeWidthMismatch
}

public sealed record AddressedSymbol(
    string Container,
    string Name,
    string DataType,
    string RawAddress,
    string? Documentation = null);

public sealed record MemoryAuditFinding(
    MemoryAuditSeverity Severity,
    MemoryAuditKind Kind,
    string Message,
    AddressedSymbol PrimarySymbol,
    AddressedSymbol? ConflictingSymbol = null);

public sealed record MemoryAuditReport(
    IecAddressingProfile Profile,
    int AnalyzedSymbolCount,
    IReadOnlyList<MemoryAuditFinding> Findings)
{
    public bool HasErrors => Findings.Any(f => f.Severity == MemoryAuditSeverity.Error);
    public int ErrorCount => Findings.Count(f => f.Severity == MemoryAuditSeverity.Error);
    public int WarningCount => Findings.Count(f => f.Severity == MemoryAuditSeverity.Warning);
}

/// <summary>
/// Audits IEC 61131-3 / Schneider Modicon direct memory addresses across a PLCopen XML
/// document or Unity Pro symbol table for duplicate addresses, silent overlapping memory
/// ranges (e.g. %MW0 vs %MX1.0 in CODESYS, or %MD100 vs %MW101 in Modicon), and
/// data-type width mismatches.
/// </summary>
public static class IecMemoryOverlapAnalyzer
{
    public static MemoryAuditReport Analyze(
        PlcOpenDocument document,
        IecAddressingProfile profile = IecAddressingProfile.CodesysByteAddressed)
    {
        ArgumentNullException.ThrowIfNull(document);

        var symbols = document.EnumerateAllAddressedVariables()
            .Select(x => new AddressedSymbol(
                x.ContainerName,
                x.Variable.Name,
                x.Variable.DataType,
                x.Variable.Address!,
                x.Variable.Documentation))
            .ToList();

        return Analyze(symbols, profile);
    }

    public static MemoryAuditReport Analyze(
        IEnumerable<UnityVariable> unityVariables,
        IecAddressingProfile profile = IecAddressingProfile.ModiconWordAddressed)
    {
        ArgumentNullException.ThrowIfNull(unityVariables);

        var symbols = unityVariables
            .Where(v => !string.IsNullOrWhiteSpace(v.Address))
            .Select(v => new AddressedSymbol("Unity", v.Name, v.DataType, v.Address!, v.Comment))
            .ToList();

        return Analyze(symbols, profile);
    }

    public static MemoryAuditReport Analyze(
        IReadOnlyList<AddressedSymbol> symbols,
        IecAddressingProfile profile = IecAddressingProfile.CodesysByteAddressed)
    {
        ArgumentNullException.ThrowIfNull(symbols);

        var findings = new List<MemoryAuditFinding>();
        var parsedEntries = new List<(AddressedSymbol Symbol, ParsedIecAddress Address)>(symbols.Count);

        foreach (var sym in symbols)
        {
            if (!IecAddressParser.TryParse(sym.RawAddress, profile, out var addr) || addr is null)
            {
                findings.Add(new MemoryAuditFinding(
                    MemoryAuditSeverity.Error,
                    MemoryAuditKind.InvalidAddressSyntax,
                    $"Invalid IEC/Modicon direct address '{sym.RawAddress}' on {sym.Container}.{sym.Name}.",
                    sym));
                continue;
            }

            CheckTypeWidth(sym, addr, findings);
            parsedEntries.Add((sym, addr));
        }

        // Pairwise check within same (Area, MemoryBank) sorted by StartBit for O(n log n) sweep
        var grouped = parsedEntries.GroupBy(e => (e.Address.Area, e.Address.MemoryBank, e.Address.IsTopologicalIo));
        foreach (var group in grouped)
        {
            var ordered = group
                .OrderBy(e => e.Address.StartBit)
                .ThenBy(e => e.Address.EndBitExclusive)
                .ToList();

            for (int i = 0; i < ordered.Count; i++)
            {
                var (symA, addrA) = ordered[i];
                for (int j = i + 1; j < ordered.Count; j++)
                {
                    var (symB, addrB) = ordered[j];
                    if (!addrA.IsTopologicalIo && addrB.StartBit >= addrA.EndBitExclusive)
                        break;

                    if (!addrA.Overlaps(addrB))
                        continue;

                    if (addrA.IsExactSameLocation(addrB))
                    {
                        findings.Add(new MemoryAuditFinding(
                            MemoryAuditSeverity.Error,
                            MemoryAuditKind.ExactDuplicateAddress,
                            $"Duplicate address '{symA.RawAddress}': {symA.Container}.{symA.Name} ({symA.DataType}) and {symB.Container}.{symB.Name} ({symB.DataType}) map to the exact same memory location.",
                            symA,
                            symB));
                    }
                    else
                    {
                        findings.Add(new MemoryAuditFinding(
                            MemoryAuditSeverity.Error,
                            MemoryAuditKind.PartialMemoryOverlap,
                            $"Memory overlap ({profile}): {symA.Container}.{symA.Name} at {symA.RawAddress} ({addrA.BitWidth}-bit) overlaps {symB.Container}.{symB.Name} at {symB.RawAddress} ({addrB.BitWidth}-bit).",
                            symA,
                            symB));
                    }
                }
            }
        }

        return new MemoryAuditReport(profile, symbols.Count, findings);
    }

    private static void CheckTypeWidth(
        AddressedSymbol symbol,
        ParsedIecAddress address,
        List<MemoryAuditFinding> findings)
    {
        int? expectedBits = GetExpectedTypeBitWidth(symbol.DataType);
        if (expectedBits is null)
            return;

        if (expectedBits.Value == 1 && address.Size != IecAddressSize.Bit)
        {
            findings.Add(new MemoryAuditFinding(
                MemoryAuditSeverity.Warning,
                MemoryAuditKind.TypeWidthMismatch,
                $"{symbol.Container}.{symbol.Name} has type {symbol.DataType} (1-bit) but is bound to {address.Size} address '{symbol.RawAddress}'.",
                symbol));
        }
        else if (expectedBits.Value > 1 && (int)address.Size < expectedBits.Value)
        {
            findings.Add(new MemoryAuditFinding(
                MemoryAuditSeverity.Warning,
                MemoryAuditKind.TypeWidthMismatch,
                $"{symbol.Container}.{symbol.Name} has type {symbol.DataType} ({expectedBits.Value}-bit) but is bound to smaller {address.Size} ({(int)address.Size}-bit) address '{symbol.RawAddress}'.",
                symbol));
        }
    }

    internal static int? GetExpectedTypeBitWidth(string dataType)
    {
        if (string.IsNullOrWhiteSpace(dataType))
            return null;

        return dataType.Trim().ToUpperInvariant() switch
        {
            "BOOL" or "EBOOL" => 1,
            "BYTE" or "SINT" or "USINT" => 8,
            "WORD" or "INT" or "UINT" => 16,
            "DWORD" or "DINT" or "UDINT" or "REAL" or "TIME" => 32,
            "LWORD" or "LINT" or "ULINT" or "LREAL" or "LTIME" => 64,
            _ => null
        };
    }
}
