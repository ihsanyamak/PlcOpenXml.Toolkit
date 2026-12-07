using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PlcOpenXml.Toolkit.PlcOpen;

public sealed class BlockExtractionOptions
{
    /// <summary>POU name filters (exact match or '*' wildcard). Empty selects all POUs when no other explicit filter is set.</summary>
    public IReadOnlyList<string> PouNames { get; init; } = [];

    /// <summary>DataType (DUT) name filters (exact match or '*' wildcard).</summary>
    public IReadOnlyList<string> DataTypeNames { get; init; } = [];

    /// <summary>Global Variable List (GVL) name filters (exact match or '*' wildcard).</summary>
    public IReadOnlyList<string> GlobalVariableListNames { get; init; } = [];

    /// <summary>Automatically trace and include derived DUTs referenced by selected POUs and structs.</summary>
    public bool IncludeReferencedDataTypes { get; init; } = true;

    /// <summary>Strip 3S-Software ObjectId nodes to avoid GUID collisions when importing into a target project.</summary>
    public bool StripObjectIds { get; init; } = true;

    /// <summary>Strip 3S-Software projectstructure metadata referencing removed blocks or devices.</summary>
    public bool StripProjectStructure { get; init; } = true;

    /// <summary>Optional override for contentHeader/@name in the extracted package.</summary>
    public string? PackageName { get; init; }
}

public sealed record BlockExtractionResult(
    XDocument Document,
    IReadOnlyList<string> ExtractedPous,
    IReadOnlyList<string> ExtractedDataTypes,
    IReadOnlyList<string> AutoIncludedDataTypes,
    IReadOnlyList<string> ExtractedGlobalVariableLists,
    int StrippedObjectIdCount,
    IReadOnlyList<string> UnmatchedFilters);

/// <summary>
/// Extracts selected POUs, DUTs, and GVLs from a full CODESYS / EcoStruxure Machine Expert
/// PLCopen XML export into a clean, standalone tc6_0200 package without the outer
/// &lt;instances&gt; / &lt;Application&gt; shell — preventing the "Only one Application is allowed"
/// import error when moving blocks between PLC projects.
/// </summary>
public static class SurgicalBlockExtractor
{
    public static BlockExtractionResult Extract(XDocument sourceDocument, BlockExtractionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sourceDocument);
        options ??= new BlockExtractionOptions();

        var root = sourceDocument.Root ?? throw new FormatException("Source XML has no root element.");
        XNamespace ns = root.Name.Namespace == XNamespace.None
            ? XNamespace.Get(PlcOpenXmlParser.Tc6Namespace0200)
            : root.Name.Namespace;

        // Gather raw XML nodes from BOTH <types> and 3S <Application> addData containers
        var allPous = CollectNamedElements(
            PlcOpenXmlParser.Children(PlcOpenXmlParser.Child(PlcOpenXmlParser.Child(root, "types"), "pous"), "pou")
            .Concat(PlcOpenXmlParser.FindAddDataNodes(root, PlcOpenXmlParser.CodesysPouDataName)
                .SelectMany(d => PlcOpenXmlParser.Children(d, "pou"))));

        var allDataTypes = CollectNamedElements(
            PlcOpenXmlParser.Children(PlcOpenXmlParser.Child(PlcOpenXmlParser.Child(root, "types"), "dataTypes"), "dataType")
            .Concat(PlcOpenXmlParser.FindAddDataNodes(root, PlcOpenXmlParser.CodesysDataTypeDataName)
                .SelectMany(d => PlcOpenXmlParser.Children(d, "dataType"))));

        var allGvls = CollectNamedElements(PlcOpenXmlParser.FindTopLevelGlobalVarLists(root));

        bool hasAnyFilter = options.PouNames.Count > 0
                            || options.DataTypeNames.Count > 0
                            || options.GlobalVariableListNames.Count > 0;

        var unmatched = new List<string>();

        var selectedPouNames = hasAnyFilter
            ? MatchFilters(allPous.Keys, options.PouNames, unmatched)
            : allPous.Keys.ToList();

        var explicitDataTypeNames = hasAnyFilter
            ? MatchFilters(allDataTypes.Keys, options.DataTypeNames, unmatched)
            : allDataTypes.Keys.ToList();

        var selectedGvlNames = hasAnyFilter
            ? MatchFilters(allGvls.Keys, options.GlobalVariableListNames, unmatched)
            : allGvls.Keys.ToList();

        var selectedDataTypeSet = new HashSet<string>(explicitDataTypeNames, StringComparer.OrdinalIgnoreCase);
        var autoIncludedDataTypes = new List<string>();

        if (options.IncludeReferencedDataTypes && allDataTypes.Count > 0)
        {
            var queue = new Queue<XElement>();
            foreach (var pouName in selectedPouNames)
                queue.Enqueue(allPous[pouName]);
            foreach (var dtName in explicitDataTypeNames)
                queue.Enqueue(allDataTypes[dtName]);
            foreach (var gvlName in selectedGvlNames)
                queue.Enqueue(allGvls[gvlName]);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var derived in current.Descendants().Where(e => e.Name.LocalName == "derived"))
                {
                    string? refName = PlcOpenXmlParser.Attr(derived, "name");
                    if (string.IsNullOrWhiteSpace(refName))
                        continue;

                    if (allDataTypes.TryGetValue(refName, out var dtEl) && selectedDataTypeSet.Add(refName))
                    {
                        autoIncludedDataTypes.Add(refName);
                        queue.Enqueue(dtEl);
                    }
                }
            }
        }

        int strippedObjectIds = 0;

        XElement CloneClean(XElement element)
        {
            var clone = new XElement(element);
            if (options.StripObjectIds)
                strippedObjectIds += StripAddDataEntries(clone, PlcOpenXmlParser.CodesysObjectIdDataName);
            return clone;
        }

        var fileHeader = PlcOpenXmlParser.Child(root, "fileHeader");
        var clonedFileHeader = fileHeader is not null
            ? new XElement(fileHeader)
            : new XElement(ns + "fileHeader",
                new XAttribute("companyName", ""),
                new XAttribute("productName", "PlcOpenXml.Toolkit"),
                new XAttribute("productVersion", "1.0"),
                new XAttribute("creationDateTime", DateTime.UtcNow.ToString("O")));

        var contentHeader = PlcOpenXmlParser.Child(root, "contentHeader");
        var clonedContentHeader = contentHeader is not null
            ? new XElement(contentHeader)
            : new XElement(ns + "contentHeader",
                new XAttribute("name", options.PackageName ?? "ExtractedBlocks"),
                new XAttribute("modificationDateTime", DateTime.UtcNow.ToString("O")),
                new XElement(ns + "coordinateInfo",
                    new XElement(ns + "fbd", new XElement(ns + "scaling", new XAttribute("x", "1"), new XAttribute("y", "1"))),
                    new XElement(ns + "ld", new XElement(ns + "scaling", new XAttribute("x", "1"), new XAttribute("y", "1"))),
                    new XElement(ns + "sfc", new XElement(ns + "scaling", new XAttribute("x", "1"), new XAttribute("y", "1")))));

        if (!string.IsNullOrWhiteSpace(options.PackageName))
            clonedContentHeader.SetAttributeValue("name", options.PackageName);

        var orderedDataTypeNames = explicitDataTypeNames
            .Concat(autoIncludedDataTypes)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var dataTypesOut = new XElement(ns + "dataTypes",
            orderedDataTypeNames.Select(n => CloneClean(allDataTypes[n])));

        var pousOut = new XElement(ns + "pous",
            selectedPouNames.Select(n => CloneClean(allPous[n])));

        var outRoot = new XElement(ns + "project",
            clonedFileHeader,
            clonedContentHeader,
            new XElement(ns + "types", dataTypesOut, pousOut),
            new XElement(ns + "instances", new XElement(ns + "configurations")));

        if (selectedGvlNames.Count > 0)
        {
            var rootAddData = new XElement(ns + "addData");
            foreach (var gvlName in selectedGvlNames)
            {
                rootAddData.Add(new XElement(ns + "data",
                    new XAttribute("name", PlcOpenXmlParser.CodesysGlobalVarsDataName),
                    new XAttribute("handleUnknown", "implementation"),
                    CloneClean(allGvls[gvlName])));
            }
            outRoot.Add(rootAddData);
        }

        if (options.StripProjectStructure)
            StripAddDataEntries(outRoot, PlcOpenXmlParser.CodesysProjectStructureDataName);

        var outDoc = new XDocument(new XDeclaration("1.0", "utf-8", null), outRoot);

        return new BlockExtractionResult(
            Document: outDoc,
            ExtractedPous: selectedPouNames,
            ExtractedDataTypes: orderedDataTypeNames,
            AutoIncludedDataTypes: autoIncludedDataTypes,
            ExtractedGlobalVariableLists: selectedGvlNames,
            StrippedObjectIdCount: strippedObjectIds,
            UnmatchedFilters: unmatched);
    }

    private static Dictionary<string, XElement> CollectNamedElements(IEnumerable<XElement> elements)
    {
        var map = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in elements)
        {
            string? name = PlcOpenXmlParser.Attr(el, "name");
            if (!string.IsNullOrWhiteSpace(name) && !map.ContainsKey(name))
                map[name] = el;
        }
        return map;
    }

    private static List<string> MatchFilters(
        IEnumerable<string> availableNames,
        IReadOnlyList<string> filters,
        List<string> unmatched)
    {
        if (filters.Count == 0)
            return [];

        var available = availableNames.ToList();
        var matched = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var filter in filters)
        {
            string pattern = "^" + Regex.Escape(filter.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

            bool any = false;
            foreach (var name in available)
            {
                if (regex.IsMatch(name))
                {
                    any = true;
                    if (seen.Add(name))
                        matched.Add(name);
                }
            }

            if (!any)
                unmatched.Add(filter);
        }

        return matched;
    }

    private static int StripAddDataEntries(XElement root, string dataNameUri)
    {
        var targets = root.Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "data", StringComparison.Ordinal)
                        && string.Equals(PlcOpenXmlParser.Attr(e, "name"), dataNameUri, StringComparison.OrdinalIgnoreCase))
            .ToList();

        int count = targets.Count;
        var parentAddDatas = new HashSet<XElement>();

        foreach (var t in targets)
        {
            if (t.Parent is not null && string.Equals(t.Parent.Name.LocalName, "addData", StringComparison.Ordinal))
                parentAddDatas.Add(t.Parent);
            t.Remove();
        }

        foreach (var addData in parentAddDatas)
        {
            if (!addData.Elements().Any())
                addData.Remove();
        }

        return count;
    }
}
