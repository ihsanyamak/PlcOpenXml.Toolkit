using PlcOpenXml.Toolkit.Audit;
using PlcOpenXml.Toolkit.Unity;
using Xunit;

namespace PlcOpenXml.Toolkit.Tests;

public sealed class IecMemoryAndHmiAuditTests
{
    [Fact]
    public void CodesysProfile_DetectsByteWordAndDwordOverlaps()
    {
        // In CODESYS byte addressing: %MW0 spans bytes 0..1 (%MX0.0..%MX1.7),
        // %MD0 spans bytes 0..3 (%MW0 + %MW1).
        var symbols = new[]
        {
            new AddressedSymbol("GVL", "wStatus", "WORD", "%MW0"),
            new AddressedSymbol("GVL", "xCollidingBit", "BOOL", "%MX1.2"),
            new AddressedSymbol("GVL", "dwCounter", "DWORD", "%MD0"),
            new AddressedSymbol("GVL", "wClean", "WORD", "%MW2")
        };

        var report = IecMemoryOverlapAnalyzer.Analyze(symbols, IecAddressingProfile.CodesysByteAddressed);

        Assert.True(report.HasErrors);
        Assert.Contains(report.Findings, f =>
            f.Kind == MemoryAuditKind.PartialMemoryOverlap
            && (f.PrimarySymbol.Name == "wStatus" || f.ConflictingSymbol?.Name == "wStatus")
            && (f.PrimarySymbol.Name == "xCollidingBit" || f.ConflictingSymbol?.Name == "xCollidingBit"));

        Assert.Contains(report.Findings, f =>
            f.Kind == MemoryAuditKind.PartialMemoryOverlap
            && (f.PrimarySymbol.Name == "dwCounter" || f.ConflictingSymbol?.Name == "dwCounter"));

        // %MW2 occupies bytes 4..5, completely separate from bytes 0..3
        Assert.DoesNotContain(report.Findings, f =>
            f.PrimarySymbol.Name == "wClean" || f.ConflictingSymbol?.Name == "wClean");
    }

    [Fact]
    public void ModiconProfile_DetectsDoubleWordAdjacentRegisterOverlapAndBitInWordCollision()
    {
        // In Modicon M340/M580: %MD100 / %MF100 spans %MW100 and %MW101!
        var vars = new[]
        {
            new UnityVariable("rFlowRate", "REAL", "%MF100"),
            new UnityVariable("iSpeed", "INT", "%MW101"),         // overlaps high word of %MF100
            new UnityVariable("wAlarmWord", "WORD", "%MW200"),
            new UnityVariable("xAlarmBit2", "BOOL", "%MW200.2"),  // overlaps bit 2 of %MW200
            new UnityVariable("bEnableA", "EBOOL", "%M500"),
            new UnityVariable("bEnableB", "EBOOL", "%M500"),      // exact duplicate flat bit
            new UnityVariable("rCleanTemp", "REAL", "%MF102")     // %MW102..%MW103 -> clean
        };

        var report = IecMemoryOverlapAnalyzer.Analyze(vars, IecAddressingProfile.ModiconWordAddressed);

        Assert.True(report.HasErrors);
        Assert.Contains(report.Findings, f =>
            f.Kind == MemoryAuditKind.PartialMemoryOverlap
            && f.Message.Contains("rFlowRate") && f.Message.Contains("iSpeed"));
        Assert.Contains(report.Findings, f =>
            f.Kind == MemoryAuditKind.PartialMemoryOverlap
            && f.Message.Contains("wAlarmWord") && f.Message.Contains("xAlarmBit2"));
        Assert.Contains(report.Findings, f =>
            f.Kind == MemoryAuditKind.ExactDuplicateAddress
            && f.Message.Contains("bEnableA") && f.Message.Contains("bEnableB"));
        Assert.DoesNotContain(report.Findings, f =>
            f.PrimarySymbol.Name == "rCleanTemp" || f.ConflictingSymbol?.Name == "rCleanTemp");
    }

    [Fact]
    public void Analyzer_FlagsTypeWidthMismatchAndInvalidAddressSyntax()
    {
        var symbols = new[]
        {
            new AddressedSymbol("GVL", "rPressure", "REAL", "%MW50"),
            new AddressedSymbol("GVL", "xValve", "BOOL", "%MW60"),
            new AddressedSymbol("GVL", "xBadBit", "BOOL", "%IX0.9") // bit index > 7
        };

        var report = IecMemoryOverlapAnalyzer.Analyze(symbols, IecAddressingProfile.CodesysByteAddressed);

        Assert.Contains(report.Findings, f => f.Kind == MemoryAuditKind.TypeWidthMismatch && f.PrimarySymbol.Name == "rPressure");
        Assert.Contains(report.Findings, f => f.Kind == MemoryAuditKind.TypeWidthMismatch && f.PrimarySymbol.Name == "xValve");
        Assert.Contains(report.Findings, f => f.Kind == MemoryAuditKind.InvalidAddressSyntax && f.PrimarySymbol.Name == "xBadBit");
    }

    [Fact]
    public void HmiCsvCrossChecker_DetectsMissingTagsTypeMismatchesAddressDriftAndAcceptsCompatibleAliases()
    {
        var unityVars = new[]
        {
            new UnityVariable("Pump_Run", "EBOOL", "%M100"),
            new UnityVariable("Line_Speed", "INT", "%MW200"),
            new UnityVariable("Tank_Level", "REAL", "%MF210")
        };

        const string hmiCsv = """
            TagName;Address;DataType;Comment
            Pump_Run;%M100;BOOL;Compatible EBOOL/BOOL
            Line_Speed;%MW200;INT16;Compatible INT/INT16
            Tank_Level;%MF212;INT;Wrong address AND wrong type
            Ghost_Button;%M999;BOOL;Missing from PLC
            """;

        var rows = HmiCsvCrossChecker.ParseHmiCsv(hmiCsv);
        var report = HmiCsvCrossChecker.CrossCheck(unityVars, rows);

        Assert.False(report.IsClean);
        Assert.Equal(4, report.HmiTagCount);
        Assert.Equal(3, report.MatchedCount);
        Assert.Contains(report.Issues, i => i.Kind == CrossCheckIssueKind.MissingInPlc && i.HmiTagName == "Ghost_Button");
        Assert.Contains(report.Issues, i => i.Kind == CrossCheckIssueKind.DataTypeMismatch && i.HmiTagName == "Tank_Level");
        Assert.Contains(report.Issues, i => i.Kind == CrossCheckIssueKind.AddressMismatch && i.HmiTagName == "Tank_Level");
        Assert.DoesNotContain(report.Issues, i => i.HmiTagName is "Pump_Run" or "Line_Speed");
    }
}
