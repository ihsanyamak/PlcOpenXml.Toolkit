namespace PlcOpenXml.Toolkit.Model;

public enum PouKind
{
    Program,
    FunctionBlock,
    Function
}

public enum PouLanguage
{
    Unknown,
    ST,
    LD,
    FBD,
    SFC,
    IL,
    CFC
}

public enum VariableScope
{
    Input,
    Output,
    InOut,
    Local,
    Temp,
    External,
    Global,
    StructField
}

public enum DataTypeKind
{
    Unknown,
    Struct,
    Enum,
    Alias,
    Array,
    Subrange
}

public sealed record VariableDefinition(
    string Name,
    string DataType,
    VariableScope Scope,
    string? Address = null,
    string? InitialValue = null,
    string? Documentation = null,
    bool IsRetain = false,
    bool IsPersistent = false,
    bool IsConstant = false)
{
    public string NormalizedSignature =>
        $"{Scope}:{Name}:{DataType}" +
        $"{(string.IsNullOrWhiteSpace(Address) ? "" : $" AT {Address}")}" +
        $"{(string.IsNullOrWhiteSpace(InitialValue) ? "" : $" := {InitialValue}")}" +
        $"{(IsRetain ? " [RETAIN]" : "")}" +
        $"{(IsPersistent ? " [PERSISTENT]" : "")}" +
        $"{(IsConstant ? " [CONSTANT]" : "")}";
}

public sealed record EnumMemberDefinition(
    string Name,
    string? Value = null);

public sealed record DataTypeDefinition(
    string Name,
    DataTypeKind Kind,
    string BaseTypeText,
    IReadOnlyList<VariableDefinition> Fields,
    IReadOnlyList<EnumMemberDefinition> EnumValues,
    string? Documentation = null,
    string SourceLocation = "types");

public sealed record PouActionDefinition(
    string Name,
    PouLanguage Language,
    string BodyText);

public sealed record PouMethodDefinition(
    string Name,
    string? ReturnType,
    IReadOnlyList<VariableDefinition> Variables,
    PouLanguage Language,
    string BodyText,
    string? Documentation = null);

public sealed record PouDefinition(
    string Name,
    PouKind Kind,
    string? ReturnType,
    PouLanguage Language,
    IReadOnlyList<VariableDefinition> Variables,
    IReadOnlyList<PouActionDefinition> Actions,
    IReadOnlyList<PouMethodDefinition> Methods,
    string BodyText,
    string? Documentation = null,
    string SourceLocation = "types");

public sealed record GlobalVariableList(
    string Name,
    IReadOnlyList<VariableDefinition> Variables,
    bool IsQualifiedOnly = false,
    string SourceLocation = "instances");

public sealed record PlcOpenDocument(
    string ProjectName,
    string? ProductName,
    string? ProductVersion,
    string? Author,
    string? CreationDateTime,
    string? ModificationDateTime,
    IReadOnlyList<DataTypeDefinition> DataTypes,
    IReadOnlyList<PouDefinition> Pous,
    IReadOnlyList<GlobalVariableList> GlobalVariableLists,
    bool HasApplicationShell)
{
    public IEnumerable<(string ContainerName, VariableDefinition Variable)> EnumerateAllAddressedVariables()
    {
        foreach (var gvl in GlobalVariableLists)
        {
            foreach (var v in gvl.Variables)
            {
                if (!string.IsNullOrWhiteSpace(v.Address))
                    yield return (gvl.Name, v);
            }
        }

        foreach (var pou in Pous)
        {
            foreach (var v in pou.Variables)
            {
                if (!string.IsNullOrWhiteSpace(v.Address))
                    yield return (pou.Name, v);
            }
        }
    }
}
