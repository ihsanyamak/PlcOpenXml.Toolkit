namespace PlcOpenXml.Toolkit.Unity;

public enum UnityContactKind
{
    OpenContact,
    ClosedContact,
    PositiveEdgeContact,
    NegativeEdgeContact
}

public enum UnityCoilKind
{
    Coil,
    NotCoil,
    SetCoil,
    ResetCoil,
    PositiveEdgeCoil,
    NegativeEdgeCoil
}

public abstract record UnityLadderCell
{
    /// <summary>Width consumed in the Unity Pro Ladder grid (nbColumns, typically 11).</summary>
    public abstract int CellWidth { get; }
}

public sealed record UnityContactCell(UnityContactKind Kind, string VariableName) : UnityLadderCell
{
    public override int CellWidth => 1;
}

public sealed record UnityCoilCell(UnityCoilKind Kind, string VariableName) : UnityLadderCell
{
    public override int CellWidth => 1;
}

public sealed record UnityHLinkCell(int NbCells) : UnityLadderCell
{
    public override int CellWidth => NbCells;
}

public sealed record UnityEmptyCell(int NbCells) : UnityLadderCell
{
    public override int CellWidth => NbCells;
}

/// <summary>
/// Standalone vertical link cell in a &lt;typeLine&gt; (occupies 1 column in Unity Pro LD grids).
/// </summary>
public sealed record UnityVLinkCell() : UnityLadderCell
{
    public override int CellWidth => 1;
}

/// <summary>
/// Unity Pro &lt;shortCircuit&gt; combining a vertical branch drop (&lt;VLink/&gt;) with a horizontal element
/// (such as &lt;HLink&gt; or &lt;contact&gt;). Consumes the column width of its inner horizontal cell.
/// </summary>
public sealed record UnityShortCircuitCell(UnityLadderCell HorizontalCell) : UnityLadderCell
{
    public override int CellWidth => HorizontalCell.CellWidth;
}

public sealed record UnityCompareBlockCell(string Expression, int Width = 2) : UnityLadderCell
{
    public override int CellWidth => Width;
}

public sealed record UnityLadderLine(IReadOnlyList<UnityLadderCell> Cells)
{
    public int TotalWidth => Cells.Sum(c => c.CellWidth);
}

public sealed record UnityXldDocument(
    string SectionName,
    string TaskName,
    int NbColumns,
    string Product,
    string ProjectName,
    string ProjectVersion,
    IReadOnlyList<UnityLadderLine> Lines)
{
    public IReadOnlyList<string> ReferencedVariables =>
        Lines.SelectMany(l => l.Cells)
            .SelectMany(ExtractVariables)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static IEnumerable<string> ExtractVariables(UnityLadderCell cell) => cell switch
    {
        UnityContactCell c => [c.VariableName],
        UnityCoilCell c => [c.VariableName],
        UnityShortCircuitCell sc => ExtractVariables(sc.HorizontalCell),
        _ => []
    };
}

public sealed record UnityGridValidationIssue(
    int LineIndex,
    int ExpectedColumns,
    int ActualColumns,
    string Message);

public sealed record UnityVariable(
    string Name,
    string DataType,
    string? Address = null,
    string? Comment = null,
    string? InitialValue = null);
