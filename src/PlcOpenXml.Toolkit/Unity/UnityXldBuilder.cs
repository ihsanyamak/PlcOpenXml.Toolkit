using System.Globalization;
using System.Xml.Linq;

namespace PlcOpenXml.Toolkit.Unity;

/// <summary>
/// Fluent builder for Schneider Electric Unity Pro / EcoStruxure Control Expert
/// Ladder source exchange files (.XLD / &lt;LDExchangeFile&gt;, DTDVersion="41").
/// Enforces exact per-row column widths (default 11 columns) so Control Expert imports cleanly.
/// </summary>
public sealed class UnityXldBuilder
{
    private readonly string _sectionName;
    private string _taskName = "MAST";
    private int _nbColumns = 11;
    private string _product = "EcoStruxure Control Expert";
    private string _projectName = "Project";
    private string _projectVersion = "0.0.1";
    private DateTime _timestamp = DateTime.UtcNow;
    private readonly List<UnityLadderLine> _lines = [];

    public UnityXldBuilder(string sectionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);
        _sectionName = sectionName.Trim();
    }

    public UnityXldBuilder WithTask(string taskName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskName);
        _taskName = taskName.Trim();
        return this;
    }

    public UnityXldBuilder WithColumns(int nbColumns)
    {
        if (nbColumns < 4)
            throw new ArgumentOutOfRangeException(nameof(nbColumns), "Unity Pro LD sections require at least 4 columns.");
        _nbColumns = nbColumns;
        return this;
    }

    public UnityXldBuilder WithHeader(string product, string projectName, string projectVersion = "0.0.1")
    {
        _product = product;
        _projectName = projectName;
        _projectVersion = projectVersion;
        return this;
    }

    public UnityXldBuilder WithTimestamp(DateTime timestamp)
    {
        _timestamp = timestamp;
        return this;
    }

    /// <summary>
    /// Adds a single series rung of contacts feeding a right-rail coil, automatically inserting
    /// an &lt;HLink&gt; to pad up to nbColumns.
    /// </summary>
    public UnityXldBuilder AddSeriesRung(
        IReadOnlyList<UnityContactCell> contacts,
        UnityCoilCell coil)
    {
        ArgumentNullException.ThrowIfNull(contacts);
        ArgumentNullException.ThrowIfNull(coil);

        int pad = _nbColumns - contacts.Count - 1;
        if (pad < 0)
            throw new InvalidOperationException($"Rung requires {contacts.Count + 1} columns, exceeding nbColumns={_nbColumns}.");

        var cells = new List<UnityLadderCell>(contacts.Count + 2);
        cells.AddRange(contacts);
        if (pad > 0)
            cells.Add(new UnityHLinkCell(pad));
        cells.Add(coil);

        _lines.Add(new UnityLadderLine(cells));
        return this;
    }

    /// <summary>
    /// Adds a classic seal-in / OR-branch rung (two parallel left contacts joined via &lt;shortCircuit&gt;/&lt;VLink&gt;,
    /// followed by optional series interlock contacts and a right-rail coil).
    /// </summary>
    public UnityXldBuilder AddSealInRung(
        UnityContactCell primaryBranchContact,
        UnityContactCell sealInBranchContact,
        IReadOnlyList<UnityContactCell> seriesInterlocks,
        UnityCoilCell coil)
    {
        ArgumentNullException.ThrowIfNull(primaryBranchContact);
        ArgumentNullException.ThrowIfNull(sealInBranchContact);
        ArgumentNullException.ThrowIfNull(seriesInterlocks);
        ArgumentNullException.ThrowIfNull(coil);

        int pad = _nbColumns - 1 - seriesInterlocks.Count - 1;
        if (pad < 0)
            throw new InvalidOperationException($"Seal-in rung exceeds nbColumns={_nbColumns}.");

        // Top line: [shortCircuit(VLink + primaryContact)] [interlocks...] [HLink(pad)] [coil]
        var topCells = new List<UnityLadderCell>
        {
            new UnityShortCircuitCell(primaryBranchContact)
        };
        topCells.AddRange(seriesInterlocks);
        if (pad > 0)
            topCells.Add(new UnityHLinkCell(pad));
        topCells.Add(coil);

        // Bottom line: [sealInContact] [VLink] [emptyCell(nbColumns - 2)]
        var bottomCells = new List<UnityLadderCell>
        {
            sealInBranchContact,
            new UnityVLinkCell(),
            new UnityEmptyCell(_nbColumns - 2)
        };

        _lines.Add(new UnityLadderLine(topCells));
        _lines.Add(new UnityLadderLine(bottomCells));
        return this;
    }

    /// <summary>Adds a custom pre-composed &lt;typeLine&gt; (validates total column width equals nbColumns).</summary>
    public UnityXldBuilder AddLine(params UnityLadderCell[] cells)
    {
        var line = new UnityLadderLine(cells);
        if (line.TotalWidth != _nbColumns)
            throw new InvalidOperationException($"Ladder line width {line.TotalWidth} does not match nbColumns={_nbColumns}.");

        _lines.Add(line);
        return this;
    }

    public UnityXldDocument BuildDocument() => new(
        SectionName: _sectionName,
        TaskName: _taskName,
        NbColumns: _nbColumns,
        Product: _product,
        ProjectName: _projectName,
        ProjectVersion: _projectVersion,
        Lines: _lines.ToList());

    public XDocument BuildXDocument()
    {
        string unityDate = FormatUnityDateTime(_timestamp);

        var networkLd = new XElement("networkLD");
        foreach (var line in _lines)
        {
            var typeLine = new XElement("typeLine");
            foreach (var cell in line.Cells)
                typeLine.Add(SerializeCell(cell));
            networkLd.Add(typeLine);
        }

        var root = new XElement("LDExchangeFile",
            new XElement("fileHeader",
                new XAttribute("company", "Schneider Automation"),
                new XAttribute("product", _product),
                new XAttribute("dateTime", unityDate),
                new XAttribute("content", "Ladder source file"),
                new XAttribute("DTDVersion", "41")),
            new XElement("contentHeader",
                new XAttribute("name", _projectName),
                new XAttribute("version", _projectVersion),
                new XAttribute("dateTime", unityDate)),
            new XElement("program",
                new XElement("identProgram",
                    new XAttribute("name", _sectionName),
                    new XAttribute("type", "section"),
                    new XAttribute("task", _taskName)),
                new XElement("LDSource",
                    new XAttribute("nbColumns", _nbColumns.ToString(CultureInfo.InvariantCulture)),
                    networkLd)));

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root);
    }

    public string BuildXml()
    {
        var doc = BuildXDocument();
        return doc.Declaration + Environment.NewLine + doc.Root;
    }

    private static XElement SerializeCell(UnityLadderCell cell) => cell switch
    {
        UnityContactCell c => new XElement("contact",
            new XAttribute("typeContact", ToXmlContactType(c.Kind)),
            new XAttribute("contactVariableName", c.VariableName)),
        UnityCoilCell c => new XElement("coil",
            new XAttribute("typeCoil", ToXmlCoilType(c.Kind)),
            new XAttribute("coilVariableName", c.VariableName)),
        UnityHLinkCell h => new XElement("HLink",
            new XAttribute("nbCells", h.NbCells.ToString(CultureInfo.InvariantCulture))),
        UnityEmptyCell e => new XElement("emptyCell",
            new XAttribute("nbCells", e.NbCells.ToString(CultureInfo.InvariantCulture))),
        UnityVLinkCell => new XElement("VLink"),
        UnityShortCircuitCell sc => new XElement("shortCircuit",
            new XElement("VLink"),
            SerializeCell(sc.HorizontalCell)),
        UnityCompareBlockCell cmp => new XElement("compareBlock",
            new XAttribute("width", cmp.Width.ToString(CultureInfo.InvariantCulture)),
            new XElement("expression", cmp.Expression)),
        _ => throw new NotSupportedException($"Unsupported Unity Ladder cell type: {cell.GetType().Name}")
    };

    private static string ToXmlContactType(UnityContactKind kind) => kind switch
    {
        UnityContactKind.OpenContact => "openContact",
        UnityContactKind.ClosedContact => "closedContact",
        UnityContactKind.PositiveEdgeContact => "PContact",
        UnityContactKind.NegativeEdgeContact => "NContact",
        _ => "openContact"
    };

    private static string ToXmlCoilType(UnityCoilKind kind) => kind switch
    {
        UnityCoilKind.Coil => "coil",
        UnityCoilKind.NotCoil => "notCoil",
        UnityCoilKind.SetCoil => "setCoil",
        UnityCoilKind.ResetCoil => "resetCoil",
        UnityCoilKind.PositiveEdgeCoil => "PCoil",
        UnityCoilKind.NegativeEdgeCoil => "NCoil",
        _ => "coil"
    };

    internal static string FormatUnityDateTime(DateTime dt) =>
        $"date_and_time#{dt.Year}-{dt.Month}-{dt.Day}-{dt.Hour}:{dt.Minute}:{dt.Second}";
}
