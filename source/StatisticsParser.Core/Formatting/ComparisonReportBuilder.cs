using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using StatisticsParser.Core.Comparison;
using StatisticsParser.Core.Models;

namespace StatisticsParser.Core.Formatting;

// Flattens a ComparisonResult into tab-separated text suitable for the clipboard. Mirrors
// the structure of the Difference WPF view: per-statement sections (when aligned) with IO Δ
// + Time Δ grids, plus grand totals always.
public static class ComparisonReportBuilder
{
    private const string Tab = "\t";

    private static readonly IReadOnlyDictionary<IoColumn, (string Header, string Suffix)> IoColumns
        = new Dictionary<IoColumn, (string, string)>
        {
            { IoColumn.Scan,                   ("Scan Count",                       nameof(IoRow.Scan)) },
            { IoColumn.Logical,                ("Logical Reads",                    nameof(IoRow.Logical)) },
            { IoColumn.Physical,               ("Physical Reads",                   nameof(IoRow.Physical)) },
            { IoColumn.PageServer,             ("Page Server Reads",                nameof(IoRow.PageServer)) },
            { IoColumn.ReadAhead,              ("Read-Ahead Reads",                 nameof(IoRow.ReadAhead)) },
            { IoColumn.PageServerReadAhead,    ("Page Server Read-Ahead Reads",     nameof(IoRow.PageServerReadAhead)) },
            { IoColumn.LobLogical,             ("LOB Logical Reads",                nameof(IoRow.LobLogical)) },
            { IoColumn.LobPhysical,            ("LOB Physical Reads",               nameof(IoRow.LobPhysical)) },
            { IoColumn.LobPageServer,          ("LOB Page Server Reads",            nameof(IoRow.LobPageServer)) },
            { IoColumn.LobReadAhead,           ("LOB Read-Ahead Reads",             nameof(IoRow.LobReadAhead)) },
            { IoColumn.LobPageServerReadAhead, ("LOB Page Server Read-Ahead Reads", nameof(IoRow.LobPageServerReadAhead)) },
            { IoColumn.SegmentReads,           ("Segment Reads",                    nameof(IoRow.SegmentReads)) },
            { IoColumn.SegmentSkipped,         ("Segment Skipped",                  nameof(IoRow.SegmentSkipped)) },
        };

    public static string Build(ComparisonResult? diff)
    {
        if (diff == null) return string.Empty;
        var sb = new StringBuilder();

        if (diff.BaseCapturedAt != default)
        {
            sb.Append("Base captured at: ")
              .Append(diff.BaseCapturedAt.ToLocalTime().ToString("G", CultureInfo.CurrentCulture))
              .AppendLine();
            sb.AppendLine();
        }

        if (diff.StatementsAligned)
        {
            int idx = 1;
            foreach (var stmt in diff.Statements)
            {
                if (stmt.RowsAffected != null)
                    AppendRowsAffected(sb, stmt.RowsAffected, "Statement " + idx + " — Rows affected");

                if (stmt.IoDiff != null)
                {
                    sb.Append("Statement ").Append(idx).Append(" — IO").AppendLine();
                    AppendIoDiff(sb, stmt.IoDiff.Columns, stmt.IoDiff.Data, stmt.IoDiff.Total);
                }

                if (stmt.TimeDiffs.Count > 0)
                {
                    sb.Append("Statement ").Append(idx).Append(" — Time").AppendLine();
                    AppendTimeDiff(sb, stmt.TimeDiffs, includeTotal: true);
                }

                if (stmt.CompletionTime != null)
                    AppendCompletionTime(sb, stmt.CompletionTime);

                idx++;
            }
        }
        else
        {
            sb.AppendLine("Statement counts differ; per-statement comparisons skipped.");
            sb.AppendLine();
        }

        sb.AppendLine("Totals — IO");
        AppendIoDiff(sb, diff.IoGrandTotalDiff.Columns, diff.IoGrandTotalDiff.Data, diff.IoGrandTotalDiff.Total);

        sb.AppendLine("Totals — Time");
        AppendTimeDiff(sb, new List<TimeRowDiff> { diff.CompileGrandTotal, diff.ExecutionGrandTotal }, includeTotal: true);

        AppendRowsAffected(sb, diff.RowsAffectedGrandTotal, "Total rows affected");

        return sb.ToString();
    }

    private static void AppendIoDiff(StringBuilder sb, List<IoColumn> columns, List<IoRowDiff> data, IoRowDiff total)
    {
        var visible = new List<IoColumn>();
        foreach (var c in columns)
        {
            if (c == IoColumn.Table || c == IoColumn.PercentRead) continue;
            if (IoColumns.ContainsKey(c)) visible.Add(c);
        }

        sb.Append("Table");
        foreach (var c in visible)
        {
            sb.Append(Tab).Append("Δ ").Append(IoColumns[c].Header);
            sb.Append(Tab).Append("%Δ ").Append(IoColumns[c].Header);
        }
        sb.AppendLine();

        foreach (var row in data)
        {
            sb.Append(row.TableName);
            if (row.Presence == DiffPresence.OnlyInNew) sb.Append(" (new)");
            else if (row.Presence == DiffPresence.OnlyInBase) sb.Append(" (removed)");
            foreach (var c in visible)
            {
                sb.Append(Tab).Append(FormatDeltaInt(GetIntProp(row, "Delta" + IoColumns[c].Suffix)));
                sb.Append(Tab).Append(FormatPct(GetDoubleProp(row, "PercentChange" + IoColumns[c].Suffix)));
            }
            sb.AppendLine();
        }

        sb.Append(string.IsNullOrEmpty(total.TableName) ? "Total" : total.TableName);
        foreach (var c in visible)
        {
            sb.Append(Tab).Append(FormatDeltaInt(GetIntProp(total, "Delta" + IoColumns[c].Suffix)));
            sb.Append(Tab).Append(FormatPct(GetDoubleProp(total, "PercentChange" + IoColumns[c].Suffix)));
        }
        sb.AppendLine();
        sb.AppendLine();
    }

    private static void AppendTimeDiff(StringBuilder sb, List<TimeRowDiff> rows, bool includeTotal)
    {
        sb.Append("Section").Append(Tab).Append("Δ CPU").Append(Tab).Append("%Δ CPU")
          .Append(Tab).Append("Δ Elapsed").Append(Tab).Append("%Δ Elapsed").AppendLine();

        int? cpuTotal = 0;
        int? elapsedTotal = 0;
        foreach (var t in rows)
        {
            var section = t.RowType == RowType.CompileTime
                ? "SQL Server parse and compile time"
                : "SQL Server Execution Times";
            sb.Append(section)
              .Append(Tab).Append(FormatDeltaInt(t.DeltaCpuMs))
              .Append(Tab).Append(FormatPct(t.PercentChangeCpuMs))
              .Append(Tab).Append(FormatDeltaInt(t.DeltaElapsedMs))
              .Append(Tab).Append(FormatPct(t.PercentChangeElapsedMs))
              .AppendLine();
            cpuTotal = AddNullable(cpuTotal, t.DeltaCpuMs);
            elapsedTotal = AddNullable(elapsedTotal, t.DeltaElapsedMs);
        }

        if (includeTotal)
        {
            sb.Append("Total")
              .Append(Tab).Append(cpuTotal.HasValue ? FormatDeltaInt(cpuTotal.Value) : "")
              .Append(Tab).Append("")
              .Append(Tab).Append(elapsedTotal.HasValue ? FormatDeltaInt(elapsedTotal.Value) : "")
              .Append(Tab).Append("")
              .AppendLine();
        }
        sb.AppendLine();
    }

    private static void AppendRowsAffected(StringBuilder sb, RowsAffectedDiff ra, string label)
    {
        switch (ra.Presence)
        {
            case DiffPresence.OnlyInBase:
                sb.Append(label).Append(": (only in base: ")
                  .Append(ra.BaseCount?.ToString("N0", CultureInfo.CurrentCulture))
                  .Append(')').AppendLine();
                break;
            case DiffPresence.OnlyInNew:
                sb.Append(label).Append(": (only in current: ")
                  .Append(ra.NewCount?.ToString("N0", CultureInfo.CurrentCulture))
                  .Append(')').AppendLine();
                break;
            default:
                if (ra.BaseCount == null && ra.NewCount == null)
                {
                    sb.Append(label).Append(": (none)").AppendLine();
                }
                else
                {
                    sb.Append(label).Append(": Δ ").Append(FormatDeltaInt(ra.Delta));
                    if (ra.PercentChange.HasValue)
                        sb.Append(" (").Append(FormatPct(ra.PercentChange)).Append(')');
                    sb.AppendLine();
                }
                break;
        }
        sb.AppendLine();
    }

    private static void AppendCompletionTime(StringBuilder sb, CompletionTimeDiff ct)
    {
        var label = string.IsNullOrEmpty(ct.Label) ? "Completion time: " : ct.Label;
        switch (ct.Presence)
        {
            case DiffPresence.OnlyInBase:
                sb.Append(label).Append("(only in base: ").Append(ct.BaseTimestamp?.ToString("o"))
                  .Append(')').AppendLine();
                break;
            case DiffPresence.OnlyInNew:
                sb.Append(label).Append(ct.NewTimestamp?.ToString("o"))
                  .Append("  (new — no base completion time)").AppendLine();
                break;
            default:
                var delta = ct.Delta ?? TimeSpan.Zero;
                var sign = delta.Ticks >= 0 ? "+" : "-";
                sb.Append(label).Append(ct.NewTimestamp?.ToString("o"))
                  .Append("  (Δ ").Append(sign).Append(delta.Duration().ToString(@"hh\:mm\:ss\.fff"))
                  .Append(" vs base)").AppendLine();
                break;
        }
        sb.AppendLine();
    }

    private static string FormatDeltaInt(int? value)
    {
        if (!value.HasValue) return "";
        var s = value.Value.ToString("N0", CultureInfo.CurrentCulture);
        return value.Value > 0 ? "+" + s : s;
    }

    private static string FormatPct(double? value)
    {
        if (!value.HasValue) return "";
        var s = value.Value.ToString("F2", CultureInfo.CurrentCulture) + "%";
        return value.Value > 0 ? "+" + s : s;
    }

    private static int? AddNullable(int? a, int? b)
    {
        if (a == null || b == null) return null;
        return a.Value + b.Value;
    }

    private static int? GetIntProp(object instance, string name)
    {
        var prop = instance.GetType().GetProperty(name);
        return prop == null ? null : (int?)prop.GetValue(instance);
    }

    private static double? GetDoubleProp(object instance, string name)
    {
        var prop = instance.GetType().GetProperty(name);
        return prop == null ? null : (double?)prop.GetValue(instance);
    }
}
