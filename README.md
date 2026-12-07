# PlcOpenXml.Toolkit

[![Build & Test](https://github.com/ihsanyamak/PlcOpenXml.Toolkit/actions/workflows/ci.yml/badge.svg)](https://github.com/ihsanyamak/PlcOpenXml.Toolkit/actions/workflows/ci.yml)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

Zero-dependency **.NET 8** SDK and CLI for **IEC 61131-3 PLCopen XML (`tc6_0200`)** (CODESYS V3 / Schneider Electric EcoStruxure Machine Expert) and **Schneider Unity Pro / EcoStruxure Control Expert** (`.XLD` / `.XSY`) files.

Companion to [SimaticMl.Toolkit](https://github.com/ihsanyamak/SimaticMl.Toolkit) (Siemens TIA Portal). Built to solve four recurring PLC engineering problems that standard `git diff` and vendor IDEs handle poorly:

1. **Surgical Block Extraction (`extract`)** — Extracts selected POUs, DUTs, and GVLs from a full Machine Expert / CODESYS project export into a standalone importable `tc6_0200` XML package, stripping `<instances>` / `<Application>` wrappers (avoiding *"Only one Application is allowed"* import errors), resolving transitive `derived` DUT dependencies, and removing stale `3S-Software` `ObjectId` GUIDs.
2. **Semantic Revision Diffing (`diff`)** — Compares two exported PLCopen XML revisions while ignoring export timestamps, regenerated `ObjectId` GUIDs, and XML node shuffling. Reports added/removed/modified POUs, DUT fields/enums, GVL variable addresses, actions, OOP methods, and unified Structured Text (ST) line hunks in Markdown or JSON.
3. **IEC / Modicon Direct-Address Memory Audit & HMI Cross-Check (`audit`)** — Maps direct addresses into linear bit intervals under either **CODESYS byte-oriented alignment** (`%MW0` overlaps `%MX1.2`, `%MD0` overlaps `%MW1`) or **Modicon word-oriented alignment** (`%MD100`/`%MF100` overlaps `%MW101`, `%MW200` overlaps `%MW200.2`), detects duplicates and type-width mismatches, and cross-checks HMI/SCADA CSV tag lists against PLC symbols.
4. **Unity Pro / Control Expert `.XLD` & `.XSY` Codec (`unity-validate`)** — Programmatically builds, parses, and grid-validates `<LDExchangeFile>` (`.XLD`, `DTDVersion="41"`, 11-column Ladder rows with `<contact>`, `<coil>`, `<HLink>`, `<VLink>`, `<emptyCell>`, `<shortCircuit>`, `<compareBlock>`) and `<VariablesExchangeFile>` (`.XSY`) / tab-delimited symbol tables.

## Modules

| Component | Namespace | Responsibility |
|---|---|---|
| `PlcOpenXmlParser` | `PlcOpenXml.Toolkit.PlcOpen` | Parses `tc6_0200` POUs (`<types>` and 3S `<Application>` nested POUs), DUTs (struct/enum/array/alias), GVLs (including `MixedAttrsVarList` RETAIN/PERSISTENT blocks), actions, and 3S OOP methods. |
| `SurgicalBlockExtractor` | `PlcOpenXml.Toolkit.PlcOpen` | Extracts filtered blocks (exact or wildcard) with transitive `derived` DUT closure, strips `<Application>` shell and `ObjectId` / `projectstructure` metadata. |
| `SemanticRevisionDiffer` & `StructuredTextLineDiffer` | `PlcOpenXml.Toolkit.PlcOpen` | Noise-free semantic revision diff with built-in LCS unified diff hunks, Markdown, and JSON export. |
| `IecAddressParser` & `IecMemoryOverlapAnalyzer` | `PlcOpenXml.Toolkit.Audit` | Parses `%IX/%QX/%MX/%IB/%MB/%MW/%MD/%MF/%ML/%M/%I0.1.0` and detects exact duplicates, partial bit-range overlaps, and type-width mismatches. |
| `HmiCsvCrossChecker` | `PlcOpenXml.Toolkit.Audit` | Cross-validates `;`, `,`, or `\t` HMI/SCADA CSV tag exports against PLCopen XML or Unity `.XSY` symbols. |
| `UnityXldBuilder`, `UnityXldParser`, `UnityXsyCodec` | `PlcOpenXml.Toolkit.Unity` | Fluent `.XLD` Ladder generator, `.XLD` parser + per-row `nbColumns` grid validator, `.XSY` XML codec, and tab-delimited symbol parser/writer. |

## Quick Start (SDK)

### 1. Extract Standalone Blocks Without `<Application>` Shell

```csharp
using System.Xml.Linq;
using PlcOpenXml.Toolkit.PlcOpen;

var source = XDocument.Load("samples/conveyor_r01.xml", LoadOptions.PreserveWhitespace);

var extracted = SurgicalBlockExtractor.Extract(source, new BlockExtractionOptions
{
    PouNames = ["FB_Conveyor"],
    IncludeReferencedDataTypes = true, // auto-includes ST_ConveyorParam -> E_SensorMode
    StripObjectIds = true,
    PackageName = "ConveyorBlocks"
});

extracted.Document.Save("ConveyorBlocks.xml");
```

### 2. Semantic Diff Between Two PLCopen XML Revisions

```csharp
using PlcOpenXml.Toolkit.PlcOpen;

var r01 = PlcOpenXmlParser.ParseFile("samples/conveyor_r01.xml");
var r02 = PlcOpenXmlParser.ParseFile("samples/conveyor_r02.xml");

var report = SemanticRevisionDiffer.Compare(r01, r02);
Console.WriteLine(report.ToMarkdown());
```

### 3. Build & Validate a Schneider Unity Pro `.XLD` Ladder Section

```csharp
using PlcOpenXml.Toolkit.Unity;

string xldXml = new UnityXldBuilder("PumpInterlock")
    .WithTask("MAST")
    .WithColumns(11)
    .AddSealInRung(
        primaryBranchContact: new UnityContactCell(UnityContactKind.OpenContact, "I_Pump01_Start"),
        sealInBranchContact: new UnityContactCell(UnityContactKind.OpenContact, "Q_Pump01_Run"),
        seriesInterlocks:
        [
            new UnityContactCell(UnityContactKind.ClosedContact, "I_Pump01_Stop"),
            new UnityContactCell(UnityContactKind.OpenContact, "M_Safety_OK")
        ],
        coil: new UnityCoilCell(UnityCoilKind.Coil, "Q_Pump01_Run"))
    .BuildXml();

var parsed = UnityXldParser.ParseXml(xldXml);
var gridIssues = UnityXldParser.ValidateGrid(parsed); // empty -> valid 11-column grid
```

## CLI Usage

Run directly against the included synthetic sample files in `samples/`:

```bash
# Summarize POUs, DUTs, GVLs, and Application shell status
dotnet run --project src/PlcOpenXml.Cli -- inspect samples/conveyor_r01.xml

# Extract FB_Conveyor + its referenced DUTs into a standalone XML file
dotnet run --project src/PlcOpenXml.Cli -- extract samples/conveyor_r01.xml ./out/fb_conveyor.xml --pou FB_Conveyor

# Semantic Markdown diff (pass --exit-code for CI pipelines)
dotnet run --project src/PlcOpenXml.Cli -- diff samples/conveyor_r01.xml samples/conveyor_r02.xml --format markdown

# Audit direct-address overlaps and cross-check HMI CSV tags
dotnet run --project src/PlcOpenXml.Cli -- audit samples/conveyor_r01.xml --profile codesys --hmi samples/hmi_tags.csv

# Audit Modicon Unity Pro .XSY symbols (word-stepped %MD/%MF overlap checks)
dotnet run --project src/PlcOpenXml.Cli -- audit samples/motor_symbols.xsy --profile modicon

# Validate a Schneider Unity Pro .XLD Ladder section grid
dotnet run --project src/PlcOpenXml.Cli -- unity-validate samples/motor_interlock.xld
```

## Build & Test

```bash
dotnet build --configuration Release
dotnet test --configuration Release --no-build --verbosity normal
```

## Author

Built by **[İhsan Yamak](https://github.com/ihsanyamak)** — Automation & Industrial Software Engineer.
