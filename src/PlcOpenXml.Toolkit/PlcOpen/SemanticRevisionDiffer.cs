using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PlcOpenXml.Toolkit.Model;

namespace PlcOpenXml.Toolkit.PlcOpen;

public enum ChangeStatus
{
    Added,
    Removed,
    Modified
}

public sealed record VariableChange(
    string Name,
    ChangeStatus Status,
    string? BaselineSignature,
    string? TargetSignature);

public sealed record DataTypeDiff(
    string Name,
    ChangeStatus Status,
    IReadOnlyList<VariableChange> FieldChanges,
    IReadOnlyList<string> SummaryNotes);

public sealed record GlobalVariableListDiff(
    string Name,
    ChangeStatus Status,
    IReadOnlyList<VariableChange> VariableChanges);

public sealed record PouSubBlockDiff(
    string Name,
    ChangeStatus Status,
    IReadOnlyList<VariableChange> VariableChanges,
    IReadOnlyList<LineDiffHunk> BodyHunks);

public sealed record PouDiff(
    string Name,
    ChangeStatus Status,
    PouKind Kind,
    IReadOnlyList<VariableChange> VariableChanges,
    IReadOnlyList<LineDiffHunk> BodyHunks,
    IReadOnlyList<PouSubBlockDiff> ActionDiffs,
    IReadOnlyList<PouSubBlockDiff> MethodDiffs,
    IReadOnlyList<string> HeaderChanges);

public sealed record SemanticRevisionDiffReport(
    string BaselineProject,
    string TargetProject,
    IReadOnlyList<DataTypeDiff> DataTypeDiffs,
    IReadOnlyList<GlobalVariableListDiff> GlobalVariableListDiffs,
    IReadOnlyList<PouDiff> PouDiffs)
{
    public bool HasSemanticChanges =>
        DataTypeDiffs.Count > 0 || GlobalVariableListDiffs.Count > 0 || PouDiffs.Count > 0;

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# PLCopen Semantic Diff: `{BaselineProject}` -> `{TargetProject}`");
        sb.AppendLine();

        if (!HasSemanticChanges)
        {
            sb.AppendLine("No semantic changes detected (timestamps, XML ordering, and ObjectId metadata ignored).");
            return sb.ToString();
        }

        sb.AppendLine($"- DataTypes changed: **{DataTypeDiffs.Count}**");
        sb.AppendLine($"- Global Variable Lists changed: **{GlobalVariableListDiffs.Count}**");
        sb.AppendLine($"- POUs changed: **{PouDiffs.Count}**");
        sb.AppendLine();

        if (DataTypeDiffs.Count > 0)
        {
            sb.AppendLine("## DataTypes");
            foreach (var dt in DataTypeDiffs)
            {
                sb.AppendLine($"### [{dt.Status}] `{dt.Name}`");
                foreach (var note in dt.SummaryNotes)
                    sb.AppendLine($"- {note}");
                AppendVariableChanges(sb, dt.FieldChanges);
                sb.AppendLine();
            }
        }

        if (GlobalVariableListDiffs.Count > 0)
        {
            sb.AppendLine("## Global Variable Lists");
            foreach (var gvl in GlobalVariableListDiffs)
            {
                sb.AppendLine($"### [{gvl.Status}] `{gvl.Name}`");
                AppendVariableChanges(sb, gvl.VariableChanges);
                sb.AppendLine();
            }
        }

        if (PouDiffs.Count > 0)
        {
            sb.AppendLine("## POUs");
            foreach (var pou in PouDiffs)
            {
                sb.AppendLine($"### [{pou.Status}] `{pou.Name}` ({pou.Kind})");
                foreach (var h in pou.HeaderChanges)
                    sb.AppendLine($"- {h}");
                AppendVariableChanges(sb, pou.VariableChanges);
                AppendHunks(sb, pou.BodyHunks);

                foreach (var act in pou.ActionDiffs)
                {
                    sb.AppendLine($"#### Action [{act.Status}] `{act.Name}`");
                    AppendHunks(sb, act.BodyHunks);
                }

                foreach (var m in pou.MethodDiffs)
                {
                    sb.AppendLine($"#### Method [{m.Status}] `{m.Name}`");
                    AppendVariableChanges(sb, m.VariableChanges);
                    AppendHunks(sb, m.BodyHunks);
                }

                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    });

    private static void AppendVariableChanges(StringBuilder sb, IReadOnlyList<VariableChange> changes)
    {
        foreach (var vc in changes)
        {
            switch (vc.Status)
            {
                case ChangeStatus.Added:
                    sb.AppendLine($"- `+ {vc.TargetSignature}`");
                    break;
                case ChangeStatus.Removed:
                    sb.AppendLine($"- `- {vc.BaselineSignature}`");
                    break;
                case ChangeStatus.Modified:
                    sb.AppendLine($"- `~ {vc.BaselineSignature}` -> `{vc.TargetSignature}`");
                    break;
            }
        }
    }

    private static void AppendHunks(StringBuilder sb, IReadOnlyList<LineDiffHunk> hunks)
    {
        if (hunks.Count == 0)
            return;

        sb.AppendLine("```diff");
        foreach (var hunk in hunks)
        {
            sb.AppendLine($"@@ -{hunk.OldStart},{hunk.OldCount} +{hunk.NewStart},{hunk.NewCount} @@");
            foreach (var line in hunk.Lines)
            {
                char prefix = line.Kind switch
                {
                    LineDiffKind.Added => '+',
                    LineDiffKind.Removed => '-',
                    _ => ' '
                };
                sb.AppendLine($"{prefix}{line.Text}");
            }
        }
        sb.AppendLine("```");
    }
}

/// <summary>
/// Compares two PLCopen XML documents semantically, ignoring XML element order,
/// export timestamps, and regenerated 3S-Software ObjectId GUIDs.
/// </summary>
public static class SemanticRevisionDiffer
{
    public static SemanticRevisionDiffReport Compare(
        PlcOpenDocument baseline,
        PlcOpenDocument target,
        int contextLines = 3)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(target);

        var dtDiffs = CompareDataTypes(baseline.DataTypes, target.DataTypes);
        var gvlDiffs = CompareGvls(baseline.GlobalVariableLists, target.GlobalVariableLists);
        var pouDiffs = ComparePous(baseline.Pous, target.Pous, contextLines);

        return new SemanticRevisionDiffReport(
            BaselineProject: baseline.ProjectName,
            TargetProject: target.ProjectName,
            DataTypeDiffs: dtDiffs,
            GlobalVariableListDiffs: gvlDiffs,
            PouDiffs: pouDiffs);
    }

    private static List<DataTypeDiff> CompareDataTypes(
        IReadOnlyList<DataTypeDefinition> baseline,
        IReadOnlyList<DataTypeDefinition> target)
    {
        var baseMap = baseline.ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase);
        var targetMap = target.ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase);
        var allNames = baseMap.Keys.Union(targetMap.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

        var diffs = new List<DataTypeDiff>();
        foreach (var name in allNames)
        {
            bool inBase = baseMap.TryGetValue(name, out var b);
            bool inTarget = targetMap.TryGetValue(name, out var t);

            if (!inBase && inTarget)
            {
                diffs.Add(new DataTypeDiff(t!.Name, ChangeStatus.Added, [], [$"Added {t.Kind} ({t.BaseTypeText})"]));
                continue;
            }

            if (inBase && !inTarget)
            {
                diffs.Add(new DataTypeDiff(b!.Name, ChangeStatus.Removed, [], [$"Removed {b.Kind} ({b.BaseTypeText})"]));
                continue;
            }

            var notes = new List<string>();
            if (b!.Kind != t!.Kind || !string.Equals(b.BaseTypeText, t.BaseTypeText, StringComparison.OrdinalIgnoreCase))
                notes.Add($"Kind/Base changed: {b.Kind} ({b.BaseTypeText}) -> {t.Kind} ({t.BaseTypeText})");

            var fieldChanges = CompareVariables(b.Fields, t.Fields);

            var baseEnums = b.EnumValues.ToDictionary(e => e.Name, e => e.Value ?? "", StringComparer.OrdinalIgnoreCase);
            var targetEnums = t.EnumValues.ToDictionary(e => e.Name, e => e.Value ?? "", StringComparer.OrdinalIgnoreCase);
            foreach (var enumName in baseEnums.Keys.Union(targetEnums.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k))
            {
                bool eb = baseEnums.TryGetValue(enumName, out var bv);
                bool et = targetEnums.TryGetValue(enumName, out var tv);
                if (!eb && et) notes.Add($"Enum member added: {enumName}{(string.IsNullOrEmpty(tv) ? "" : $" := {tv}")}");
                else if (eb && !et) notes.Add($"Enum member removed: {enumName}");
                else if (!string.Equals(bv, tv, StringComparison.Ordinal))
                    notes.Add($"Enum member value changed: {enumName} ({bv} -> {tv})");
            }

            if (notes.Count > 0 || fieldChanges.Count > 0)
                diffs.Add(new DataTypeDiff(t.Name, ChangeStatus.Modified, fieldChanges, notes));
        }

        return diffs;
    }

    private static List<GlobalVariableListDiff> CompareGvls(
        IReadOnlyList<GlobalVariableList> baseline,
        IReadOnlyList<GlobalVariableList> target)
    {
        var baseMap = baseline.ToDictionary(g => g.Name, StringComparer.OrdinalIgnoreCase);
        var targetMap = target.ToDictionary(g => g.Name, StringComparer.OrdinalIgnoreCase);
        var allNames = baseMap.Keys.Union(targetMap.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

        var diffs = new List<GlobalVariableListDiff>();
        foreach (var name in allNames)
        {
            bool inBase = baseMap.TryGetValue(name, out var b);
            bool inTarget = targetMap.TryGetValue(name, out var t);

            if (!inBase && inTarget)
            {
                var addedVars = t!.Variables
                    .Select(v => new VariableChange(v.Name, ChangeStatus.Added, null, v.NormalizedSignature))
                    .ToList();
                diffs.Add(new GlobalVariableListDiff(t.Name, ChangeStatus.Added, addedVars));
                continue;
            }

            if (inBase && !inTarget)
            {
                var removedVars = b!.Variables
                    .Select(v => new VariableChange(v.Name, ChangeStatus.Removed, v.NormalizedSignature, null))
                    .ToList();
                diffs.Add(new GlobalVariableListDiff(b.Name, ChangeStatus.Removed, removedVars));
                continue;
            }

            var varChanges = CompareVariables(b!.Variables, t!.Variables);
            if (varChanges.Count > 0)
                diffs.Add(new GlobalVariableListDiff(t.Name, ChangeStatus.Modified, varChanges));
        }

        return diffs;
    }

    private static List<PouDiff> ComparePous(
        IReadOnlyList<PouDefinition> baseline,
        IReadOnlyList<PouDefinition> target,
        int contextLines)
    {
        var baseMap = baseline.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var targetMap = target.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var allNames = baseMap.Keys.Union(targetMap.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

        var diffs = new List<PouDiff>();
        foreach (var name in allNames)
        {
            bool inBase = baseMap.TryGetValue(name, out var b);
            bool inTarget = targetMap.TryGetValue(name, out var t);

            if (!inBase && inTarget)
            {
                diffs.Add(new PouDiff(t!.Name, ChangeStatus.Added, t.Kind, [], [], [], [],
                    [$"Added {t.Kind} ({t.Language}) with {t.Variables.Count} variables"]));
                continue;
            }

            if (inBase && !inTarget)
            {
                diffs.Add(new PouDiff(b!.Name, ChangeStatus.Removed, b.Kind, [], [], [], [],
                    [$"Removed {b.Kind} ({b.Language})"]));
                continue;
            }

            var headerChanges = new List<string>();
            if (b!.Kind != t!.Kind)
                headerChanges.Add($"POU kind changed: {b.Kind} -> {t.Kind}");
            if (!string.Equals(b.ReturnType, t.ReturnType, StringComparison.OrdinalIgnoreCase))
                headerChanges.Add($"Return type changed: {b.ReturnType ?? "(none)"} -> {t.ReturnType ?? "(none)"}");
            if (b.Language != t.Language)
                headerChanges.Add($"Language changed: {b.Language} -> {t.Language}");

            var varChanges = CompareVariables(b.Variables, t.Variables);
            var bodyHunks = StructuredTextLineDiffer.ComputeHunks(b.BodyText, t.BodyText, contextLines);
            var actionDiffs = CompareActions(b.Actions, t.Actions, contextLines);
            var methodDiffs = CompareMethods(b.Methods, t.Methods, contextLines);

            if (headerChanges.Count > 0 || varChanges.Count > 0 || bodyHunks.Count > 0
                || actionDiffs.Count > 0 || methodDiffs.Count > 0)
            {
                diffs.Add(new PouDiff(
                    t.Name,
                    ChangeStatus.Modified,
                    t.Kind,
                    varChanges,
                    bodyHunks,
                    actionDiffs,
                    methodDiffs,
                    headerChanges));
            }
        }

        return diffs;
    }

    private static List<PouSubBlockDiff> CompareActions(
        IReadOnlyList<PouActionDefinition> baseline,
        IReadOnlyList<PouActionDefinition> target,
        int contextLines)
    {
        var baseMap = baseline.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        var targetMap = target.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
        var diffs = new List<PouSubBlockDiff>();

        foreach (var name in baseMap.Keys.Union(targetMap.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(n => n))
        {
            bool inBase = baseMap.TryGetValue(name, out var b);
            bool inTarget = targetMap.TryGetValue(name, out var t);
            if (!inBase && inTarget)
                diffs.Add(new PouSubBlockDiff(t!.Name, ChangeStatus.Added, [], StructuredTextLineDiffer.ComputeHunks("", t.BodyText, contextLines)));
            else if (inBase && !inTarget)
                diffs.Add(new PouSubBlockDiff(b!.Name, ChangeStatus.Removed, [], StructuredTextLineDiffer.ComputeHunks(b.BodyText, "", contextLines)));
            else
            {
                var hunks = StructuredTextLineDiffer.ComputeHunks(b!.BodyText, t!.BodyText, contextLines);
                if (hunks.Count > 0)
                    diffs.Add(new PouSubBlockDiff(t.Name, ChangeStatus.Modified, [], hunks));
            }
        }

        return diffs;
    }

    private static List<PouSubBlockDiff> CompareMethods(
        IReadOnlyList<PouMethodDefinition> baseline,
        IReadOnlyList<PouMethodDefinition> target,
        int contextLines)
    {
        var baseMap = baseline.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var targetMap = target.ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var diffs = new List<PouSubBlockDiff>();

        foreach (var name in baseMap.Keys.Union(targetMap.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(n => n))
        {
            bool inBase = baseMap.TryGetValue(name, out var b);
            bool inTarget = targetMap.TryGetValue(name, out var t);
            if (!inBase && inTarget)
                diffs.Add(new PouSubBlockDiff(t!.Name, ChangeStatus.Added, [], StructuredTextLineDiffer.ComputeHunks("", t.BodyText, contextLines)));
            else if (inBase && !inTarget)
                diffs.Add(new PouSubBlockDiff(b!.Name, ChangeStatus.Removed, [], StructuredTextLineDiffer.ComputeHunks(b.BodyText, "", contextLines)));
            else
            {
                var varChanges = CompareVariables(b!.Variables, t!.Variables);
                var hunks = StructuredTextLineDiffer.ComputeHunks(b.BodyText, t.BodyText, contextLines);
                if (varChanges.Count > 0 || hunks.Count > 0 || !string.Equals(b.ReturnType, t.ReturnType, StringComparison.OrdinalIgnoreCase))
                    diffs.Add(new PouSubBlockDiff(t.Name, ChangeStatus.Modified, varChanges, hunks));
            }
        }

        return diffs;
    }

    private static List<VariableChange> CompareVariables(
        IReadOnlyList<VariableDefinition> baseline,
        IReadOnlyList<VariableDefinition> target)
    {
        var baseMap = baseline.ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
        var targetMap = target.ToDictionary(v => v.Name, StringComparer.OrdinalIgnoreCase);
        var allNames = baseMap.Keys.Union(targetMap.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

        var changes = new List<VariableChange>();
        foreach (var name in allNames)
        {
            bool inBase = baseMap.TryGetValue(name, out var b);
            bool inTarget = targetMap.TryGetValue(name, out var t);

            if (!inBase && inTarget)
                changes.Add(new VariableChange(t!.Name, ChangeStatus.Added, null, t.NormalizedSignature));
            else if (inBase && !inTarget)
                changes.Add(new VariableChange(b!.Name, ChangeStatus.Removed, b.NormalizedSignature, null));
            else if (!string.Equals(b!.NormalizedSignature, t!.NormalizedSignature, StringComparison.Ordinal))
                changes.Add(new VariableChange(t.Name, ChangeStatus.Modified, b.NormalizedSignature, t.NormalizedSignature));
        }

        return changes;
    }
}
