using System.Globalization;
using System.Xml.Linq;

namespace PlcOpenXml.Toolkit.Unity;

/// <summary>
/// Parses and validates Schneider Electric Unity Pro / EcoStruxure Control Expert
/// .XLD (&lt;LDExchangeFile&gt;) Ladder source files.
/// </summary>
public static class UnityXldParser
{
    public static UnityXldDocument ParseFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return Parse(XDocument.Load(filePath));
    }

    public static UnityXldDocument ParseXml(string xml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        return Parse(XDocument.Parse(xml));
    }

    public static UnityXldDocument Parse(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Root ?? throw new FormatException("Unity .XLD document has no root element.");
        if (!string.Equals(root.Name.LocalName, "LDExchangeFile", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"Expected <LDExchangeFile>, found <{root.Name.LocalName}>.");

        var fileHeader = root.Element("fileHeader");
        var contentHeader = root.Element("contentHeader");
        var program = root.Element("program");
        var ident = program?.Element("identProgram");
        var ldSource = program?.Element("LDSource");
        var networkLd = ldSource?.Element("networkLD");

        string sectionName = ident?.Attribute("name")?.Value ?? "UnnamedSection";
        string taskName = ident?.Attribute("task")?.Value ?? "MAST";
        int nbColumns = int.TryParse(ldSource?.Attribute("nbColumns")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cols)
            ? cols
            : 11;
        string product = fileHeader?.Attribute("product")?.Value ?? "";
        string projectName = contentHeader?.Attribute("name")?.Value ?? "Project";
        string projectVersion = contentHeader?.Attribute("version")?.Value ?? "0.0.0";

        var lines = new List<UnityLadderLine>();
        if (networkLd is not null)
        {
            foreach (var typeLine in networkLd.Elements("typeLine"))
            {
                var cells = new List<UnityLadderCell>();
                foreach (var child in typeLine.Elements())
                {
                    var cell = ParseCell(child);
                    if (cell is not null)
                        cells.Add(cell);
                }
                lines.Add(new UnityLadderLine(cells));
            }
        }

        return new UnityXldDocument(sectionName, taskName, nbColumns, product, projectName, projectVersion, lines);
    }

    /// <summary>
    /// Validates that every &lt;typeLine&gt; in the section sums to the declared nbColumns
    /// (preventing silent or cryptic Unity Pro XML import rejections).
    /// </summary>
    public static IReadOnlyList<UnityGridValidationIssue> ValidateGrid(UnityXldDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var issues = new List<UnityGridValidationIssue>();
        for (int i = 0; i < document.Lines.Count; i++)
        {
            int actual = document.Lines[i].TotalWidth;
            if (actual != document.NbColumns)
            {
                issues.Add(new UnityGridValidationIssue(
                    LineIndex: i + 1,
                    ExpectedColumns: document.NbColumns,
                    ActualColumns: actual,
                    Message: $"typeLine #{i + 1} in section '{document.SectionName}' has width {actual}, expected nbColumns={document.NbColumns}."));
            }
        }
        return issues;
    }

    private static UnityLadderCell? ParseCell(XElement element)
    {
        switch (element.Name.LocalName)
        {
            case "contact":
            {
                string rawKind = element.Attribute("typeContact")?.Value ?? "openContact";
                var kind = rawKind switch
                {
                    "closedContact" => UnityContactKind.ClosedContact,
                    "PContact" => UnityContactKind.PositiveEdgeContact,
                    "NContact" => UnityContactKind.NegativeEdgeContact,
                    _ => UnityContactKind.OpenContact
                };
                string varName = element.Attribute("contactVariableName")?.Value ?? "";
                return new UnityContactCell(kind, varName);
            }
            case "coil":
            {
                string rawKind = element.Attribute("typeCoil")?.Value ?? "coil";
                var kind = rawKind switch
                {
                    "notCoil" => UnityCoilKind.NotCoil,
                    "setCoil" => UnityCoilKind.SetCoil,
                    "resetCoil" => UnityCoilKind.ResetCoil,
                    "PCoil" => UnityCoilKind.PositiveEdgeCoil,
                    "NCoil" => UnityCoilKind.NegativeEdgeCoil,
                    _ => UnityCoilKind.Coil
                };
                string varName = element.Attribute("coilVariableName")?.Value ?? "";
                return new UnityCoilCell(kind, varName);
            }
            case "HLink":
            {
                int n = int.TryParse(element.Attribute("nbCells")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 1;
                return new UnityHLinkCell(n);
            }
            case "emptyCell":
            {
                int n = int.TryParse(element.Attribute("nbCells")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 1;
                return new UnityEmptyCell(n);
            }
            case "VLink":
                return new UnityVLinkCell();
            case "shortCircuit":
            {
                var horizontal = element.Elements().FirstOrDefault(e => e.Name.LocalName != "VLink");
                var inner = horizontal is not null ? ParseCell(horizontal) : new UnityHLinkCell(1);
                return new UnityShortCircuitCell(inner ?? new UnityHLinkCell(1));
            }
            case "compareBlock":
            {
                int w = int.TryParse(element.Attribute("width")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 2;
                string expr = element.Element("expression")?.Value ?? "";
                return new UnityCompareBlockCell(expr, w);
            }
            default:
                return null;
        }
    }
}
