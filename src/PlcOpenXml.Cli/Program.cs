using System.Xml.Linq;
using PlcOpenXml.Toolkit.Audit;
using PlcOpenXml.Toolkit.PlcOpen;
using PlcOpenXml.Toolkit.Unity;

namespace PlcOpenXml.Cli;

public static class Program
{
    public static int Main(string[] args) => CliRunner.Run(args, Console.Out, Console.Error);
}

public static class CliRunner
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage(stdout);
            return 0;
        }

        try
        {
            string cmd = args[0].ToLowerInvariant();
            string[] rest = args.Skip(1).ToArray();

            return cmd switch
            {
                "inspect" => RunInspect(rest, stdout, stderr),
                "extract" => RunExtract(rest, stdout, stderr),
                "diff" => RunDiff(rest, stdout, stderr),
                "audit" => RunAudit(rest, stdout, stderr),
                "unity-validate" => RunUnityValidate(rest, stdout, stderr),
                _ => UnknownCommand(cmd, stderr)
            };
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static int RunInspect(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: plcopen inspect <project.xml>");
            return 1;
        }

        var doc = PlcOpenXmlParser.ParseFile(args[0]);
        stdout.WriteLine($"Project       : {doc.ProjectName}");
        stdout.WriteLine($"Product       : {doc.ProductName ?? "(unknown)"} {doc.ProductVersion ?? ""}".TrimEnd());
        stdout.WriteLine($"Author        : {doc.Author ?? "(unknown)"}");
        stdout.WriteLine($"App Shell     : {(doc.HasApplicationShell ? "Yes (<instances>/<Application>)" : "No (standalone blocks)")}");
        stdout.WriteLine($"DataTypes     : {doc.DataTypes.Count}");
        foreach (var dt in doc.DataTypes)
            stdout.WriteLine($"  - {dt.Name} [{dt.Kind}] ({dt.Fields.Count} fields, {dt.EnumValues.Count} enum values)");

        stdout.WriteLine($"GVLs          : {doc.GlobalVariableLists.Count}");
        foreach (var gvl in doc.GlobalVariableLists)
            stdout.WriteLine($"  - {gvl.Name} ({gvl.Variables.Count} vars, source={gvl.SourceLocation})");

        stdout.WriteLine($"POUs          : {doc.Pous.Count}");
        foreach (var pou in doc.Pous)
        {
            stdout.WriteLine($"  - {pou.Name} [{pou.Kind}/{pou.Language}] ({pou.Variables.Count} vars, {pou.Actions.Count} actions, {pou.Methods.Count} methods, source={pou.SourceLocation})");
        }

        return 0;
    }

    private static int RunExtract(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length < 2)
        {
            stderr.WriteLine("Usage: plcopen extract <input.xml> <output.xml> [--pou <name>]... [--dut <name>]... [--gvl <name>]... [--no-deps] [--keep-object-ids]");
            return 1;
        }

        string inputPath = args[0];
        string outputPath = args[1];

        var pous = new List<string>();
        var duts = new List<string>();
        var gvls = new List<string>();
        bool includeDeps = true;
        bool stripObjectIds = true;
        string? packageName = null;

        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--pou" when i + 1 < args.Length:
                    pous.Add(args[++i]);
                    break;
                case "--dut" when i + 1 < args.Length:
                    duts.Add(args[++i]);
                    break;
                case "--gvl" when i + 1 < args.Length:
                    gvls.Add(args[++i]);
                    break;
                case "--name" when i + 1 < args.Length:
                    packageName = args[++i];
                    break;
                case "--no-deps":
                    includeDeps = false;
                    break;
                case "--keep-object-ids":
                    stripObjectIds = false;
                    break;
                default:
                    stderr.WriteLine($"Unknown option: {args[i]}");
                    return 1;
            }
        }

        var sourceDoc = XDocument.Load(inputPath, LoadOptions.PreserveWhitespace);
        var result = SurgicalBlockExtractor.Extract(sourceDoc, new BlockExtractionOptions
        {
            PouNames = pous,
            DataTypeNames = duts,
            GlobalVariableListNames = gvls,
            IncludeReferencedDataTypes = includeDeps,
            StripObjectIds = stripObjectIds,
            PackageName = packageName
        });

        string? outDir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(outDir))
            Directory.CreateDirectory(outDir);

        result.Document.Save(outputPath);

        stdout.WriteLine($"Extracted package written to: {outputPath}");
        stdout.WriteLine($"  POUs          : {result.ExtractedPous.Count} ({string.Join(", ", result.ExtractedPous)})");
        stdout.WriteLine($"  DataTypes     : {result.ExtractedDataTypes.Count} (auto-included deps: {result.AutoIncludedDataTypes.Count})");
        stdout.WriteLine($"  GVLs          : {result.ExtractedGlobalVariableLists.Count}");
        stdout.WriteLine($"  ObjectIds cut : {result.StrippedObjectIdCount}");

        if (result.UnmatchedFilters.Count > 0)
            stderr.WriteLine($"Warning: unmatched filters: {string.Join(", ", result.UnmatchedFilters)}");

        return 0;
    }

    private static int RunDiff(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length < 2)
        {
            stderr.WriteLine("Usage: plcopen diff <baseline.xml> <target.xml> [--format markdown|json] [--out <file>] [--exit-code]");
            return 1;
        }

        string baselinePath = args[0];
        string targetPath = args[1];
        string format = "markdown";
        string? outPath = null;
        bool failOnDiff = false;

        for (int i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--format" when i + 1 < args.Length:
                    format = args[++i].ToLowerInvariant();
                    break;
                case "--out" when i + 1 < args.Length:
                    outPath = args[++i];
                    break;
                case "--exit-code":
                    failOnDiff = true;
                    break;
                default:
                    stderr.WriteLine($"Unknown option: {args[i]}");
                    return 1;
            }
        }

        var baseline = PlcOpenXmlParser.ParseFile(baselinePath);
        var target = PlcOpenXmlParser.ParseFile(targetPath);
        var report = SemanticRevisionDiffer.Compare(baseline, target);

        string rendered = format switch
        {
            "json" => report.ToJson(),
            "markdown" or "md" => report.ToMarkdown(),
            _ => throw new ArgumentException($"Unsupported format '{format}'. Use 'markdown' or 'json'.")
        };

        if (!string.IsNullOrWhiteSpace(outPath))
        {
            File.WriteAllText(outPath, rendered);
            stdout.WriteLine($"Diff report written to: {outPath}");
        }
        else
        {
            stdout.WriteLine(rendered);
        }

        return failOnDiff && report.HasSemanticChanges ? 2 : 0;
    }

    private static int RunAudit(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: plcopen audit <project.xml|vars.xsy|symbols.txt> [--profile codesys|modicon] [--hmi <hmi-tags.csv>]");
            return 1;
        }

        string inputPath = args[0];
        string ext = Path.GetExtension(inputPath).ToLowerInvariant();
        IecAddressingProfile? explicitProfile = null;
        string? hmiCsvPath = null;

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--profile" when i + 1 < args.Length:
                    string p = args[++i].ToLowerInvariant();
                    explicitProfile = p switch
                    {
                        "codesys" or "iec" => IecAddressingProfile.CodesysByteAddressed,
                        "modicon" or "unity" => IecAddressingProfile.ModiconWordAddressed,
                        _ => throw new ArgumentException($"Unknown profile '{p}'. Use 'codesys' or 'modicon'.")
                    };
                    break;
                case "--hmi" when i + 1 < args.Length:
                    hmiCsvPath = args[++i];
                    break;
                default:
                    stderr.WriteLine($"Unknown option: {args[i]}");
                    return 1;
            }
        }

        MemoryAuditReport memReport;
        HmiCrossCheckReport? hmiReport = null;

        if (ext == ".xsy")
        {
            var vars = UnityXsyCodec.ParseXsyFile(inputPath);
            memReport = IecMemoryOverlapAnalyzer.Analyze(vars, explicitProfile ?? IecAddressingProfile.ModiconWordAddressed);
            if (!string.IsNullOrWhiteSpace(hmiCsvPath))
            {
                var hmiRows = HmiCsvCrossChecker.ParseHmiCsv(File.ReadAllText(hmiCsvPath));
                hmiReport = HmiCsvCrossChecker.CrossCheck(vars, hmiRows);
            }
        }
        else if (ext is ".txt" or ".tsv")
        {
            var vars = UnityXsyCodec.ParseTabSymbolTable(File.ReadAllText(inputPath));
            memReport = IecMemoryOverlapAnalyzer.Analyze(vars, explicitProfile ?? IecAddressingProfile.ModiconWordAddressed);
            if (!string.IsNullOrWhiteSpace(hmiCsvPath))
            {
                var hmiRows = HmiCsvCrossChecker.ParseHmiCsv(File.ReadAllText(hmiCsvPath));
                hmiReport = HmiCsvCrossChecker.CrossCheck(vars, hmiRows);
            }
        }
        else
        {
            var doc = PlcOpenXmlParser.ParseFile(inputPath);
            memReport = IecMemoryOverlapAnalyzer.Analyze(doc, explicitProfile ?? IecAddressingProfile.CodesysByteAddressed);
            if (!string.IsNullOrWhiteSpace(hmiCsvPath))
            {
                var hmiRows = HmiCsvCrossChecker.ParseHmiCsv(File.ReadAllText(hmiCsvPath));
                hmiReport = HmiCsvCrossChecker.CrossCheck(doc, hmiRows);
            }
        }

        stdout.WriteLine($"Memory Audit ({memReport.Profile}): {memReport.AnalyzedSymbolCount} addressed symbols, {memReport.ErrorCount} errors, {memReport.WarningCount} warnings");
        foreach (var f in memReport.Findings)
            stdout.WriteLine($"  [{f.Severity}] {f.Kind}: {f.Message}");

        if (hmiReport is not null)
        {
            stdout.WriteLine($"HMI Cross-Check: {hmiReport.HmiTagCount} HMI tags vs {hmiReport.PlcSymbolCount} PLC symbols ({hmiReport.MatchedCount} matched, {hmiReport.Issues.Count} issues)");
            foreach (var issue in hmiReport.Issues)
                stdout.WriteLine($"  [Line {issue.HmiLineNumber}] {issue.Kind}: {issue.Message}");
        }

        bool failed = memReport.HasErrors || (hmiReport is not null && !hmiReport.IsClean);
        return failed ? 2 : 0;
    }

    private static int RunUnityValidate(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length < 1)
        {
            stderr.WriteLine("Usage: plcopen unity-validate <section.xld>");
            return 1;
        }

        var doc = UnityXldParser.ParseFile(args[0]);
        var issues = UnityXldParser.ValidateGrid(doc);

        stdout.WriteLine($"Section   : {doc.SectionName} (task={doc.TaskName}, nbColumns={doc.NbColumns})");
        stdout.WriteLine($"Lines     : {doc.Lines.Count}");
        stdout.WriteLine($"Variables : {doc.ReferencedVariables.Count} ({string.Join(", ", doc.ReferencedVariables)})");

        if (issues.Count == 0)
        {
            stdout.WriteLine("Grid validation: OK");
            return 0;
        }

        foreach (var issue in issues)
            stderr.WriteLine($"  [Line {issue.LineIndex}] {issue.Message}");
        return 2;
    }

    private static int UnknownCommand(string cmd, TextWriter stderr)
    {
        stderr.WriteLine($"Unknown command '{cmd}'. Run 'plcopen --help' for usage.");
        return 1;
    }

    private static void PrintUsage(TextWriter stdout)
    {
        stdout.WriteLine("plcopen — IEC 61131-3 PLCopen XML & Schneider Unity Pro (.XLD/.XSY) CLI");
        stdout.WriteLine();
        stdout.WriteLine("Commands:");
        stdout.WriteLine("  inspect <project.xml>                                    Summarize POUs, DUTs, GVLs, and Application shell");
        stdout.WriteLine("  extract <in.xml> <out.xml> [--pou ...] [--dut ...] ...   Extract standalone blocks without <Application> shell");
        stdout.WriteLine("  diff <base.xml> <target.xml> [--format markdown|json]    Semantic revision diff ignoring XML noise/ObjectIds");
        stdout.WriteLine("  audit <file.xml|.xsy|.txt> [--profile ...] [--hmi csv]   Detect IEC/Modicon address overlaps & HMI mismatches");
        stdout.WriteLine("  unity-validate <section.xld>                             Validate Unity Pro .XLD grid column widths");
    }
}
