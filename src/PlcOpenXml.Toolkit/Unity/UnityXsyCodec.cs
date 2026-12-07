using System.Text;
using System.Xml.Linq;

namespace PlcOpenXml.Toolkit.Unity;

/// <summary>
/// Parses and generates Schneider Electric Unity Pro / EcoStruxure Control Expert
/// .XSY (&lt;VariablesExchangeFile&gt;) XML files and tab-delimited symbol tables
/// ([Name]\t[Address]\t[Type]\t[Comment]).
/// </summary>
public static class UnityXsyCodec
{
    public static IReadOnlyList<UnityVariable> ParseXsyFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return ParseXsy(XDocument.Load(filePath));
    }

    public static IReadOnlyList<UnityVariable> ParseXsyXml(string xml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        return ParseXsy(XDocument.Parse(xml));
    }

    public static IReadOnlyList<UnityVariable> ParseXsy(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Root ?? throw new FormatException("Unity .XSY document has no root element.");
        if (!string.Equals(root.Name.LocalName, "VariablesExchangeFile", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"Expected <VariablesExchangeFile>, found <{root.Name.LocalName}>.");

        var list = new List<UnityVariable>();
        foreach (var v in root.Descendants().Where(e => e.Name.LocalName == "variables"))
        {
            string name = v.Attribute("name")?.Value ?? "";
            if (string.IsNullOrWhiteSpace(name))
                continue;

            string dataType = v.Attribute("typeName")?.Value ?? "EBOOL";
            string? address = v.Attribute("topologicalAddress")?.Value;
            string? comment = v.Elements().FirstOrDefault(e => e.Name.LocalName == "comment")?.Value;
            string? initVal = v.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "variableInit")?.Attribute("value")?.Value;

            list.Add(new UnityVariable(
                Name: name.Trim(),
                DataType: dataType.Trim(),
                Address: string.IsNullOrWhiteSpace(address) ? null : address.Trim(),
                Comment: string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(),
                InitialValue: string.IsNullOrWhiteSpace(initVal) ? null : initVal.Trim()));
        }

        return list;
    }

    public static string BuildXsyXml(
        IEnumerable<UnityVariable> variables,
        string projectName = "Project",
        string product = "EcoStruxure Control Expert",
        DateTime? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(variables);
        string unityDate = UnityXldBuilder.FormatUnityDateTime(timestamp ?? DateTime.UtcNow);

        var dataBlock = new XElement("dataBlock");
        foreach (var v in variables)
        {
            var el = new XElement("variables",
                new XAttribute("name", v.Name),
                new XAttribute("typeName", v.DataType));

            if (!string.IsNullOrWhiteSpace(v.Address))
                el.Add(new XAttribute("topologicalAddress", v.Address));

            if (!string.IsNullOrWhiteSpace(v.Comment))
                el.Add(new XElement("comment", v.Comment));

            if (!string.IsNullOrWhiteSpace(v.InitialValue))
                el.Add(new XElement("variableInit", new XAttribute("value", v.InitialValue)));

            dataBlock.Add(el);
        }

        var root = new XElement("VariablesExchangeFile",
            new XElement("fileHeader",
                new XAttribute("company", "Schneider Automation"),
                new XAttribute("product", product),
                new XAttribute("dateTime", unityDate),
                new XAttribute("content", "Variable source file"),
                new XAttribute("DTDVersion", "41")),
            new XElement("contentHeader",
                new XAttribute("name", projectName),
                new XAttribute("version", "0.0.1"),
                new XAttribute("dateTime", unityDate)),
            dataBlock);

        var doc = new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root);
        return doc.Declaration + Environment.NewLine + doc.Root;
    }

    public static IReadOnlyList<UnityVariable> ParseTabSymbolTable(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return [];

        var list = new List<UnityVariable>();
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            line = line.TrimStart('\uFEFF');
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#') || line.TrimStart().StartsWith("//"))
                continue;

            var parts = line.Split('\t');
            if (parts.Length < 2)
                continue;

            string name = parts[0].Trim();
            if (string.IsNullOrWhiteSpace(name))
                continue;

            string? address = parts.Length > 1 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1].Trim() : null;
            string dataType = parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2].Trim() : "EBOOL";
            string? comment = parts.Length > 3 && !string.IsNullOrWhiteSpace(parts[3]) ? parts[3].Trim().Trim('"') : null;

            list.Add(new UnityVariable(name, dataType, address, comment));
        }

        return list;
    }

    public static string FormatTabSymbolTable(IEnumerable<UnityVariable> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var sb = new StringBuilder();
        foreach (var v in variables)
        {
            string comment = string.IsNullOrWhiteSpace(v.Comment) ? "" : $"\"{v.Comment}\"";
            sb.AppendLine($"{v.Name}\t{v.Address ?? ""}\t{v.DataType}\t{comment}");
        }
        return sb.ToString();
    }
}
