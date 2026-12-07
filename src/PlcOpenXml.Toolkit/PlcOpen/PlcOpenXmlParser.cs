using System.Text;
using System.Xml.Linq;
using PlcOpenXml.Toolkit.Model;

namespace PlcOpenXml.Toolkit.PlcOpen;

/// <summary>
/// Parses IEC 61131-3 PLCopen XML (tc6_0200 / tc6_0201) exports, including
/// CODESYS V3 and Schneider EcoStruxure Machine Expert 3S-Software addData extensions
/// (application-nested POUs, global variable lists, MixedAttrsVarList, actions, and OOP methods).
/// </summary>
public static class PlcOpenXmlParser
{
    public const string Tc6Namespace0200 = "http://www.plcopen.org/xml/tc6_0200";
    public const string CodesysApplicationDataName = "http://www.3s-software.com/plcopenxml/application";
    public const string CodesysPouDataName = "http://www.3s-software.com/plcopenxml/pou";
    public const string CodesysDataTypeDataName = "http://www.3s-software.com/plcopenxml/datatype";
    public const string CodesysGlobalVarsDataName = "http://www.3s-software.com/plcopenxml/globalvars";
    public const string CodesysMixedAttrsDataName = "http://www.3s-software.com/plcopenxml/mixedattrsvarlist";
    public const string CodesysMethodDataName = "http://www.3s-software.com/plcopenxml/method";
    public const string CodesysObjectIdDataName = "http://www.3s-software.com/plcopenxml/objectid";
    public const string CodesysProjectStructureDataName = "http://www.3s-software.com/plcopenxml/projectstructure";
    public const string CodesysCfcDataName = "http://www.3s-software.com/plcopenxml/cfc";

    public static PlcOpenDocument ParseFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var doc = XDocument.Load(filePath, LoadOptions.PreserveWhitespace);
        return Parse(doc);
    }

    public static PlcOpenDocument ParseXml(string xml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        var doc = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        return Parse(doc);
    }

    public static PlcOpenDocument Parse(XDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = document.Root ?? throw new FormatException("PLCopen XML document has no root element.");
        if (!string.Equals(root.Name.LocalName, "project", StringComparison.OrdinalIgnoreCase))
            throw new FormatException($"Expected root element <project>, found <{root.Name.LocalName}>.");

        var fileHeader = Child(root, "fileHeader");
        var contentHeader = Child(root, "contentHeader");

        string projectName = Attr(contentHeader, "name") ?? "UnnamedProject";
        string? productName = Attr(fileHeader, "productName");
        string? productVersion = Attr(fileHeader, "productVersion");
        string? creationDateTime = Attr(fileHeader, "creationDateTime");
        string? modificationDateTime = Attr(contentHeader, "modificationDateTime");
        string? author = Attr(contentHeader, "author");

        bool hasApplicationShell =
            Child(root, "instances")?.Descendants().Any(e => e.Name.LocalName is "configuration" or "resource") == true
            || FindAddDataNodes(root, CodesysApplicationDataName).Any();

        var dataTypes = new List<DataTypeDefinition>();
        var seenDataTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var typesNode = Child(root, "types");
        var dataTypesNode = Child(typesNode, "dataTypes");
        if (dataTypesNode is not null)
        {
            foreach (var dt in Children(dataTypesNode, "dataType"))
            {
                var parsed = ParseDataType(dt, "types");
                if (seenDataTypes.Add(parsed.Name))
                    dataTypes.Add(parsed);
            }
        }

        foreach (var dataNode in FindAddDataNodes(root, CodesysDataTypeDataName))
        {
            foreach (var dt in Children(dataNode, "dataType"))
            {
                var parsed = ParseDataType(dt, "application");
                if (seenDataTypes.Add(parsed.Name))
                    dataTypes.Add(parsed);
            }
        }

        var pous = new List<PouDefinition>();
        var seenPous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var pousNode = Child(typesNode, "pous");
        if (pousNode is not null)
        {
            foreach (var pou in Children(pousNode, "pou"))
            {
                var parsed = ParsePou(pou, "types");
                if (seenPous.Add(parsed.Name))
                    pous.Add(parsed);
            }
        }

        foreach (var dataNode in FindAddDataNodes(root, CodesysPouDataName))
        {
            foreach (var pou in Children(dataNode, "pou"))
            {
                var parsed = ParsePou(pou, "application");
                if (seenPous.Add(parsed.Name))
                    pous.Add(parsed);
            }
        }

        var gvls = new List<GlobalVariableList>();
        var seenGvls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var gvlElement in FindTopLevelGlobalVarLists(root))
        {
            var parsed = ParseGlobalVariableList(gvlElement);
            if (seenGvls.Add(parsed.Name))
                gvls.Add(parsed);
        }

        return new PlcOpenDocument(
            ProjectName: projectName,
            ProductName: productName,
            ProductVersion: productVersion,
            Author: author,
            CreationDateTime: creationDateTime,
            ModificationDateTime: modificationDateTime,
            DataTypes: dataTypes,
            Pous: pous,
            GlobalVariableLists: gvls,
            HasApplicationShell: hasApplicationShell);
    }

    internal static IEnumerable<XElement> FindTopLevelGlobalVarLists(XElement root)
    {
        foreach (var el in root.Descendants())
        {
            if (!string.Equals(el.Name.LocalName, "globalVars", StringComparison.Ordinal))
                continue;

            // Skip nested <MixedAttrsVarList>/<globalVars> children; they belong to their parent GVL.
            if (el.Ancestors().Any(a => string.Equals(a.Name.LocalName, "globalVars", StringComparison.Ordinal)))
                continue;

            yield return el;
        }
    }

    private static GlobalVariableList ParseGlobalVariableList(XElement gvlElement)
    {
        string name = Attr(gvlElement, "name") ?? "GVL";
        bool isQualifiedOnly = gvlElement.Descendants()
            .Any(e => string.Equals(e.Name.LocalName, "attribute", StringComparison.OrdinalIgnoreCase)
                      && string.Equals(Attr(e, "name"), "qualified_only", StringComparison.OrdinalIgnoreCase));

        string sourceLocation = gvlElement.Ancestors()
            .Any(a => string.Equals(a.Name.LocalName, "data", StringComparison.Ordinal)
                      && string.Equals(Attr(a, "name"), CodesysApplicationDataName, StringComparison.OrdinalIgnoreCase))
            ? "application"
            : gvlElement.Ancestors().Any(a => string.Equals(a.Name.LocalName, "instances", StringComparison.Ordinal))
                ? "instances"
                : "addData";

        var variables = new List<VariableDefinition>();
        CollectGlobalVarBlock(gvlElement, variables);

        // CODESYS / Machine Expert stores mixed RETAIN/PERSISTENT/CONSTANT blocks under MixedAttrsVarList
        foreach (var dataNode in FindDirectAddDataNodes(gvlElement, CodesysMixedAttrsDataName))
        {
            foreach (var mixed in dataNode.Descendants().Where(e => e.Name.LocalName == "globalVars"))
            {
                CollectGlobalVarBlock(mixed, variables);
            }
        }

        return new GlobalVariableList(name, variables, isQualifiedOnly, sourceLocation);
    }

    private static void CollectGlobalVarBlock(XElement varListElement, List<VariableDefinition> target)
    {
        bool retain = IsTrue(Attr(varListElement, "retain"));
        bool persistent = IsTrue(Attr(varListElement, "persistent"));
        bool constant = IsTrue(Attr(varListElement, "constant"));

        foreach (var v in Children(varListElement, "variable"))
        {
            target.Add(ParseVariable(v, VariableScope.Global, retain, persistent, constant));
        }
    }

    private static DataTypeDefinition ParseDataType(XElement dtElement, string sourceLocation)
    {
        string name = Attr(dtElement, "name") ?? "UnnamedDataType";
        string? doc = ReadDocumentation(Child(dtElement, "documentation"));
        var baseType = Child(dtElement, "baseType");

        if (baseType is null)
            return new DataTypeDefinition(name, DataTypeKind.Unknown, "UNKNOWN", [], [], doc, sourceLocation);

        var structEl = Child(baseType, "struct");
        if (structEl is not null)
        {
            var fields = Children(structEl, "variable")
                .Select(v => ParseVariable(v, VariableScope.StructField, false, false, false))
                .ToList();
            return new DataTypeDefinition(name, DataTypeKind.Struct, "STRUCT", fields, [], doc, sourceLocation);
        }

        var enumEl = Child(baseType, "enum");
        if (enumEl is not null)
        {
            var valuesEl = Child(enumEl, "values");
            var members = (valuesEl is not null ? Children(valuesEl, "value") : Children(enumEl, "value"))
                .Select(v => new EnumMemberDefinition(Attr(v, "name") ?? "", Attr(v, "value")))
                .ToList();
            return new DataTypeDefinition(name, DataTypeKind.Enum, "ENUM", [], members, doc, sourceLocation);
        }

        var arrayEl = Child(baseType, "array");
        if (arrayEl is not null)
        {
            return new DataTypeDefinition(name, DataTypeKind.Array, FormatTypeElement(baseType), [], [], doc, sourceLocation);
        }

        var subrangeEl = Child(baseType, "subrangeSigned") ?? Child(baseType, "subrangeUnsigned");
        if (subrangeEl is not null)
        {
            return new DataTypeDefinition(name, DataTypeKind.Subrange, FormatTypeElement(baseType), [], [], doc, sourceLocation);
        }

        return new DataTypeDefinition(name, DataTypeKind.Alias, FormatTypeElement(baseType), [], [], doc, sourceLocation);
    }

    private static PouDefinition ParsePou(XElement pouElement, string sourceLocation)
    {
        string name = Attr(pouElement, "name") ?? "UnnamedPou";
        string rawType = Attr(pouElement, "pouType") ?? "program";
        PouKind kind = rawType.ToLowerInvariant() switch
        {
            "functionblock" => PouKind.FunctionBlock,
            "function" => PouKind.Function,
            _ => PouKind.Program
        };

        var iface = Child(pouElement, "interface");
        string? returnType = ParseReturnType(iface);
        var variables = ParseInterfaceVariables(iface);

        var (language, bodyText) = ParseBody(Child(pouElement, "body"));
        string? doc = ReadDocumentation(Child(pouElement, "documentation"));

        var actions = new List<PouActionDefinition>();
        var actionsEl = Child(pouElement, "actions");
        if (actionsEl is not null)
        {
            foreach (var act in Children(actionsEl, "action"))
            {
                string actName = Attr(act, "name") ?? "UnnamedAction";
                var (actLang, actBody) = ParseBody(Child(act, "body"));
                actions.Add(new PouActionDefinition(actName, actLang, actBody));
            }
        }

        var methods = new List<PouMethodDefinition>();
        foreach (var methodData in FindDirectAddDataNodes(pouElement, CodesysMethodDataName))
        {
            foreach (var m in Children(methodData, "Method"))
            {
                string mName = Attr(m, "name") ?? "UnnamedMethod";
                var mIface = Child(m, "interface");
                string? mRet = ParseReturnType(mIface);
                var mVars = ParseInterfaceVariables(mIface);
                var (mLang, mBody) = ParseBody(Child(m, "body"));
                string? mDoc = ReadDocumentation(Child(m, "documentation"));
                methods.Add(new PouMethodDefinition(mName, mRet, mVars, mLang, mBody, mDoc));
            }
        }

        return new PouDefinition(
            Name: name,
            Kind: kind,
            ReturnType: returnType,
            Language: language,
            Variables: variables,
            Actions: actions,
            Methods: methods,
            BodyText: bodyText,
            Documentation: doc,
            SourceLocation: sourceLocation);
    }

    private static string? ParseReturnType(XElement? interfaceElement)
    {
        var ret = Child(interfaceElement, "returnType");
        return ret is null ? null : FormatTypeElement(ret);
    }

    private static List<VariableDefinition> ParseInterfaceVariables(XElement? interfaceElement)
    {
        var list = new List<VariableDefinition>();
        if (interfaceElement is null)
            return list;

        foreach (var block in interfaceElement.Elements())
        {
            VariableScope? scope = block.Name.LocalName switch
            {
                "inputVars" => VariableScope.Input,
                "outputVars" => VariableScope.Output,
                "inOutVars" => VariableScope.InOut,
                "localVars" => VariableScope.Local,
                "tempVars" => VariableScope.Temp,
                "externalVars" => VariableScope.External,
                "globalVars" => VariableScope.Global,
                _ => null
            };

            if (scope is null)
                continue;

            bool retain = IsTrue(Attr(block, "retain"));
            bool persistent = IsTrue(Attr(block, "persistent"));
            bool constant = IsTrue(Attr(block, "constant"));

            foreach (var v in Children(block, "variable"))
            {
                list.Add(ParseVariable(v, scope.Value, retain, persistent, constant));
            }
        }

        return list;
    }

    private static VariableDefinition ParseVariable(
        XElement varElement,
        VariableScope scope,
        bool retain,
        bool persistent,
        bool constant)
    {
        string name = Attr(varElement, "name") ?? "";
        string? address = Attr(varElement, "address");
        string dataType = FormatTypeElement(Child(varElement, "type"));
        string? initialValue = FormatInitialValue(Child(varElement, "initialValue"));
        string? doc = ReadDocumentation(Child(varElement, "documentation"));

        return new VariableDefinition(
            Name: name,
            DataType: dataType,
            Scope: scope,
            Address: string.IsNullOrWhiteSpace(address) ? null : address.Trim(),
            InitialValue: string.IsNullOrWhiteSpace(initialValue) ? null : initialValue.Trim(),
            Documentation: string.IsNullOrWhiteSpace(doc) ? null : doc,
            IsRetain: retain,
            IsPersistent: persistent,
            IsConstant: constant);
    }

    private static (PouLanguage Language, string BodyText) ParseBody(XElement? bodyElement)
    {
        if (bodyElement is null)
            return (PouLanguage.Unknown, string.Empty);

        var st = Child(bodyElement, "ST");
        if (st is not null)
        {
            string raw = ReadXhtmlOrValue(st);
            return (PouLanguage.ST, NormalizeLineEndings(raw));
        }

        var il = Child(bodyElement, "IL");
        if (il is not null)
            return (PouLanguage.IL, NormalizeLineEndings(ReadXhtmlOrValue(il)));

        var ld = Child(bodyElement, "LD");
        if (ld is not null)
            return (PouLanguage.LD, CanonicalizeGraphicalBody(ld));

        var fbd = Child(bodyElement, "FBD");
        if (fbd is not null)
            return (PouLanguage.FBD, CanonicalizeGraphicalBody(fbd));

        var sfc = Child(bodyElement, "SFC");
        if (sfc is not null)
            return (PouLanguage.SFC, CanonicalizeGraphicalBody(sfc));

        var cfcData = FindDirectAddDataNodes(bodyElement, CodesysCfcDataName).FirstOrDefault();
        if (cfcData is not null)
            return (PouLanguage.CFC, CanonicalizeGraphicalBody(cfcData));

        return (PouLanguage.Unknown, string.Empty);
    }

    private static string CanonicalizeGraphicalBody(XElement graphicalElement)
    {
        var sb = new StringBuilder();
        foreach (var el in graphicalElement.Descendants())
        {
            string local = el.Name.LocalName;
            if (local is "variable" or "expression" or "typeName")
            {
                string val = el.Value.Trim();
                if (!string.IsNullOrEmpty(val))
                    sb.AppendLine($"{local}: {val}");
            }
            else if (local is "block" or "step" or "transition" or "contact" or "coil")
            {
                string? name = Attr(el, "typeName") ?? Attr(el, "name") ?? Attr(el, "instanceName");
                if (!string.IsNullOrEmpty(name))
                    sb.AppendLine($"{local}: {name}");
            }
        }
        return sb.ToString().TrimEnd();
    }

    internal static string FormatTypeElement(XElement? typeContainer)
    {
        if (typeContainer is null)
            return "UNKNOWN";

        var inner = typeContainer.Elements().FirstOrDefault();
        if (inner is null)
            return "UNKNOWN";

        string local = inner.Name.LocalName;
        if (string.Equals(local, "derived", StringComparison.OrdinalIgnoreCase))
            return Attr(inner, "name") ?? "DERIVED";

        if (string.Equals(local, "string", StringComparison.OrdinalIgnoreCase))
        {
            string? len = Attr(inner, "length");
            return string.IsNullOrWhiteSpace(len) ? "STRING" : $"STRING({len})";
        }

        if (string.Equals(local, "wstring", StringComparison.OrdinalIgnoreCase))
        {
            string? len = Attr(inner, "length");
            return string.IsNullOrWhiteSpace(len) ? "WSTRING" : $"WSTRING({len})";
        }

        if (string.Equals(local, "array", StringComparison.OrdinalIgnoreCase))
        {
            var dims = Children(inner, "dimension")
                .Select(d => $"{Attr(d, "lower") ?? "0"}..{Attr(d, "upper") ?? "0"}");
            string baseT = FormatTypeElement(Child(inner, "baseType"));
            return $"ARRAY[{string.Join(", ", dims)}] OF {baseT}";
        }

        if (string.Equals(local, "pointer", StringComparison.OrdinalIgnoreCase))
        {
            string baseT = FormatTypeElement(Child(inner, "baseType"));
            return $"POINTER TO {baseT}";
        }

        if (local is "subrangeSigned" or "subrangeUnsigned")
        {
            var range = Child(inner, "range");
            string baseT = FormatTypeElement(Child(inner, "baseType"));
            return $"{baseT}({Attr(range, "lower")}..{Attr(range, "upper")})";
        }

        return local.ToUpperInvariant();
    }

    private static string? FormatInitialValue(XElement? initElement)
    {
        if (initElement is null)
            return null;

        var simple = Child(initElement, "simpleValue");
        if (simple is not null)
            return Attr(simple, "value");

        var structVal = Child(initElement, "structValue");
        if (structVal is not null)
        {
            var entries = Children(structVal, "value")
                .Select(v => $"{Attr(v, "member")} := {FormatInitialValue(v)}");
            return $"({string.Join(", ", entries)})";
        }

        var arrayVal = Child(initElement, "arrayValue");
        if (arrayVal is not null)
        {
            var entries = Children(arrayVal, "value")
                .Select(v =>
                {
                    string? rep = Attr(v, "repetitionValue");
                    string? inner = FormatInitialValue(v);
                    return string.IsNullOrWhiteSpace(rep) ? inner : $"{rep}({inner})";
                });
            return $"[{string.Join(", ", entries)}]";
        }

        return null;
    }

    private static string? ReadDocumentation(XElement? docElement)
    {
        if (docElement is null)
            return null;

        string text = NormalizeLineEndings(ReadXhtmlOrValue(docElement)).Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static string ReadXhtmlOrValue(XElement container)
    {
        var xhtml = Child(container, "xhtml");
        return xhtml is not null ? xhtml.Value : container.Value;
    }

    internal static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n");

    internal static IEnumerable<XElement> FindAddDataNodes(XElement root, string dataNameUri)
    {
        return root.Descendants()
            .Where(e => string.Equals(e.Name.LocalName, "data", StringComparison.Ordinal)
                        && string.Equals(Attr(e, "name"), dataNameUri, StringComparison.OrdinalIgnoreCase));
    }

    internal static IEnumerable<XElement> FindDirectAddDataNodes(XElement parent, string dataNameUri)
    {
        var addData = Child(parent, "addData");
        if (addData is null)
            yield break;

        foreach (var data in Children(addData, "data"))
        {
            if (string.Equals(Attr(data, "name"), dataNameUri, StringComparison.OrdinalIgnoreCase))
                yield return data;
        }
    }

    internal static XElement? Child(XElement? parent, string localName) =>
        parent?.Elements().FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.Ordinal));

    internal static IEnumerable<XElement> Children(XElement? parent, string localName) =>
        parent is null
            ? Enumerable.Empty<XElement>()
            : parent.Elements().Where(e => string.Equals(e.Name.LocalName, localName, StringComparison.Ordinal));

    internal static string? Attr(XElement? element, string name) =>
        element?.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value;

    private static bool IsTrue(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";
}
