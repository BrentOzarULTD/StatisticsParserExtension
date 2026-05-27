using System;
using System.Collections.Generic;
using StatisticsParser.Core.Formatting;
using StatisticsParser.Core.Models;
using StatisticsParser.Core.Parsing;

namespace StatisticsParser.Core.Comparison;

// Compares two ParseResults and produces a ComparisonResult ready for rendering. The diff
// is structural: per-statement when IoGroup counts align between base and new, plus grand
// totals always. Table-level matching is case-insensitive ordinal; rows missing on either
// side are kept with a DiffPresence flag and the absent metrics set to null.
public static class Comparer
{
    public static ComparisonResult Compare(ParseResult baseResult, ParseResult newResult)
        => Compare(baseResult, newResult, DateTime.UtcNow);

    public static ComparisonResult Compare(ParseResult baseResult, ParseResult newResult, DateTime baseCapturedAt)
    {
        if (baseResult == null) throw new ArgumentNullException(nameof(baseResult));
        if (newResult == null) throw new ArgumentNullException(nameof(newResult));

        var result = new ComparisonResult
        {
            Language = newResult.Language ?? baseResult.Language ?? ParserLanguage.English,
            BaseCapturedAt = baseCapturedAt,
        };

        var baseGroups = ExtractIoGroups(baseResult);
        var newGroups = ExtractIoGroups(newResult);
        bool aligned = baseGroups.Count == newGroups.Count && baseGroups.Count > 0;
        result.StatementsAligned = aligned;

        if (aligned)
        {
            var baseFrames = ExtractStatementFrames(baseResult);
            var newFrames = ExtractStatementFrames(newResult);

            // Pair frames by index: frame counts may not equal IoGroup counts (statements
            // without IO still produce frames), but for any aligned IoGroup-driven diff we
            // need frames keyed by IoGroup ordinal. Re-key frames to the IoGroup they hold;
            // frames without an IoGroup are skipped from per-statement comparisons.
            var baseIoFrames = FilterFramesWithIo(baseFrames);
            var newIoFrames = FilterFramesWithIo(newFrames);

            int statementCount = Math.Min(baseIoFrames.Count, newIoFrames.Count);
            for (int i = 0; i < statementCount; i++)
            {
                var bf = baseIoFrames[i];
                var nf = newIoFrames[i];
                var stmt = new StatementDiff
                {
                    StatementIndex = i,
                    IoDiff = DiffIoGroup(bf.Io!, nf.Io!),
                    TimeDiffs = DiffTimeRows(bf.TimeRows, nf.TimeRows),
                    RowsAffected = DiffRowsAffected(bf.RowsAffected, nf.RowsAffected),
                    CompletionTime = DiffCompletionTime(bf.CompletionTime, nf.CompletionTime),
                };
                result.Statements.Add(stmt);
            }
        }

        result.IoGrandTotalDiff = DiffIoGrandTotal(baseResult.Total.IoTotal, newResult.Total.IoTotal);
        result.CompileGrandTotal = DiffTimeTotal(baseResult.Total.CompileTotal, newResult.Total.CompileTotal, RowType.CompileTime);
        result.ExecutionGrandTotal = DiffTimeTotal(baseResult.Total.ExecutionTotal, newResult.Total.ExecutionTotal, RowType.ExecutionTime);
        result.RowsAffectedGrandTotal = SumRowsAffected(baseResult, newResult);

        return result;
    }

    private static List<IoGroup> ExtractIoGroups(ParseResult r)
    {
        var list = new List<IoGroup>();
        if (r?.Data == null) return list;
        foreach (var row in r.Data)
        {
            if (row is IoGroup g) list.Add(g);
        }
        return list;
    }

    // Walks ParseResult.Data once and slices it into per-statement frames. A frame opens on
    // the first non-completion row after the previous frame and closes on the next
    // CompletionTimeRow (or end of stream). Summary TimeRows and Error/Info rows are
    // skipped — the comparison surface intentionally ignores them.
    private static List<StatementFrame> ExtractStatementFrames(ParseResult r)
    {
        var frames = new List<StatementFrame>();
        if (r?.Data == null) return frames;

        StatementFrame current = new StatementFrame();
        bool currentHasContent = false;

        void Flush()
        {
            if (currentHasContent) frames.Add(current);
            current = new StatementFrame();
            currentHasContent = false;
        }

        foreach (var row in r.Data)
        {
            switch (row)
            {
                case IoGroup g:
                    // A second IoGroup without an intervening CompletionTimeRow means a new
                    // statement: flush so per-IoGroup pairing remains 1:1 with frames.
                    if (current.Io != null) Flush();
                    current.Io = g;
                    currentHasContent = true;
                    break;
                case TimeRow t when !t.Summary:
                    current.TimeRows.Add(t);
                    currentHasContent = true;
                    break;
                case RowsAffectedRow ra:
                    // Same flush rule for RowsAffected — a second RowsAffected before a
                    // CompletionTime marks the start of the next statement.
                    if (current.RowsAffected != null) Flush();
                    current.RowsAffected = ra;
                    currentHasContent = true;
                    break;
                case CompletionTimeRow ct:
                    current.CompletionTime = ct;
                    currentHasContent = true;
                    Flush();
                    break;
            }
        }
        Flush();
        return frames;
    }

    private static List<StatementFrame> FilterFramesWithIo(List<StatementFrame> frames)
    {
        var list = new List<StatementFrame>();
        foreach (var f in frames)
            if (f.Io != null) list.Add(f);
        return list;
    }

    private static IoGroupDiff DiffIoGroup(IoGroup b, IoGroup n)
    {
        var diff = new IoGroupDiff
        {
            TableId = n.TableId,
            Aligned = true,
            Columns = BuildColumnUnion(b.Columns, n.Columns),
        };

        var pairs = PairRowsByName(b.Data, n.Data);
        foreach (var (baseRow, newRow) in pairs)
            diff.Data.Add(BuildIoRowDiff(baseRow, newRow));

        diff.Total = BuildIoRowDiffFromTotals(b.Total, n.Total);
        return diff;
    }

    private static IoGrandTotalDiff DiffIoGrandTotal(IoGrandTotal b, IoGrandTotal n)
    {
        var diff = new IoGrandTotalDiff
        {
            Columns = BuildColumnUnion(b.Columns, n.Columns),
        };

        // Sort the union by table name (case-insensitive ordinal) to mirror parser grand-total
        // ordering — both sides are already sorted, but we re-sort for misalignment-tolerance.
        var pairs = PairTotalsByName(b.Data, n.Data);
        foreach (var (baseTotal, newTotal) in pairs)
            diff.Data.Add(BuildIoRowDiffFromTotals(baseTotal, newTotal));

        diff.Total = BuildIoRowDiffFromTotals(b.Total, n.Total);
        return diff;
    }

    private static List<IoColumn> BuildColumnUnion(List<IoColumn> baseCols, List<IoColumn> newCols)
    {
        var union = new List<IoColumn>(baseCols.Count + newCols.Count);
        bool hasPercentRead = false;
        foreach (var c in baseCols)
        {
            if (c == IoColumn.PercentRead) { hasPercentRead = true; continue; }
            if (!union.Contains(c)) union.Add(c);
        }
        foreach (var c in newCols)
        {
            if (c == IoColumn.PercentRead) { hasPercentRead = true; continue; }
            if (!union.Contains(c)) union.Add(c);
        }
        if (hasPercentRead) union.Add(IoColumn.PercentRead);
        return union;
    }

    // Two table-name spellings can refer to the same logical table when SQL Server padded a
    // session-temp name to sysname (128 chars) with underscores and a 12-hex suffix, e.g.
    // "#Orders_____...00000000004C" vs. "#Orders_____...00000000004D" — re-running the same
    // batch produces a different suffix every time. Comparison strips that signature so the
    // base/new rows pair up; non-temp tables and short temp names are unchanged.
    private static string NormalizeForMatching(string tableName)
        => TableNameFormatter.StripGeneratedSuffix(tableName ?? string.Empty);

    // Pairs rows by case-insensitive ordinal table name (after temp-suffix normalization).
    // Matched rows come first in base order; OnlyInBase rows follow in base order; OnlyInNew
    // rows follow in new order.
    private static List<(IoRow? Base, IoRow? New)> PairRowsByName(List<IoRow> baseRows, List<IoRow> newRows)
    {
        var pairs = new List<(IoRow?, IoRow?)>(baseRows.Count + newRows.Count);
        var usedNew = new HashSet<int>();

        foreach (var b in baseRows)
        {
            int matchIdx = -1;
            var bKey = NormalizeForMatching(b.TableName);
            for (int i = 0; i < newRows.Count; i++)
            {
                if (usedNew.Contains(i)) continue;
                if (string.Equals(NormalizeForMatching(newRows[i].TableName), bKey, StringComparison.OrdinalIgnoreCase))
                {
                    matchIdx = i;
                    break;
                }
            }

            if (matchIdx >= 0)
            {
                pairs.Add((b, newRows[matchIdx]));
                usedNew.Add(matchIdx);
            }
            else
            {
                pairs.Add((b, null));
            }
        }

        for (int i = 0; i < newRows.Count; i++)
        {
            if (!usedNew.Contains(i))
                pairs.Add((null, newRows[i]));
        }
        return pairs;
    }

    private static List<(IoGroupTotal? Base, IoGroupTotal? New)> PairTotalsByName(
        List<IoGroupTotal> baseRows, List<IoGroupTotal> newRows)
    {
        var pairs = new List<(IoGroupTotal?, IoGroupTotal?)>(baseRows.Count + newRows.Count);
        var usedNew = new HashSet<int>();

        foreach (var b in baseRows)
        {
            int matchIdx = -1;
            var bKey = NormalizeForMatching(b.TableName);
            for (int i = 0; i < newRows.Count; i++)
            {
                if (usedNew.Contains(i)) continue;
                if (string.Equals(NormalizeForMatching(newRows[i].TableName), bKey, StringComparison.OrdinalIgnoreCase))
                {
                    matchIdx = i;
                    break;
                }
            }

            if (matchIdx >= 0)
            {
                pairs.Add((b, newRows[matchIdx]));
                usedNew.Add(matchIdx);
            }
            else
            {
                pairs.Add((b, null));
            }
        }

        for (int i = 0; i < newRows.Count; i++)
        {
            if (!usedNew.Contains(i))
                pairs.Add((null, newRows[i]));
        }

        // Sort by the *normalized* name so two paired temp-table variants land in the same
        // alphabetical slot whichever spelling the row carries.
        pairs.Sort((a, b) =>
        {
            var an = NormalizeForMatching(a.Item1?.TableName ?? a.Item2?.TableName ?? "");
            var bn = NormalizeForMatching(b.Item1?.TableName ?? b.Item2?.TableName ?? "");
            return string.Compare(an, bn, StringComparison.OrdinalIgnoreCase);
        });
        return pairs;
    }

    private static IoRowDiff BuildIoRowDiff(IoRow? baseRow, IoRow? newRow)
    {
        var diff = new IoRowDiff
        {
            TableName = newRow?.TableName ?? baseRow?.TableName ?? "",
            Presence = (baseRow != null && newRow != null) ? DiffPresence.BothMatched
                : (baseRow != null) ? DiffPresence.OnlyInBase
                : DiffPresence.OnlyInNew,
        };

        Assign(diff, baseRow, newRow);
        return diff;
    }

    private static IoRowDiff BuildIoRowDiffFromTotals(IoGroupTotal? baseTotal, IoGroupTotal? newTotal)
    {
        var diff = new IoRowDiff
        {
            TableName = newTotal?.TableName ?? baseTotal?.TableName ?? "",
            Presence = (baseTotal != null && newTotal != null) ? DiffPresence.BothMatched
                : (baseTotal != null) ? DiffPresence.OnlyInBase
                : DiffPresence.OnlyInNew,
        };

        AssignTotals(diff, baseTotal, newTotal);
        return diff;
    }

    private static void Assign(IoRowDiff d, IoRow? b, IoRow? n)
    {
        d.BaseScan = b?.Scan; d.NewScan = n?.Scan;
        (d.DeltaScan, d.PercentChangeScan) = DeltaPercent(d.BaseScan, d.NewScan);

        d.BaseLogical = b?.Logical; d.NewLogical = n?.Logical;
        (d.DeltaLogical, d.PercentChangeLogical) = DeltaPercent(d.BaseLogical, d.NewLogical);

        d.BasePhysical = b?.Physical; d.NewPhysical = n?.Physical;
        (d.DeltaPhysical, d.PercentChangePhysical) = DeltaPercent(d.BasePhysical, d.NewPhysical);

        d.BasePageServer = b?.PageServer; d.NewPageServer = n?.PageServer;
        (d.DeltaPageServer, d.PercentChangePageServer) = DeltaPercent(d.BasePageServer, d.NewPageServer);

        d.BaseReadAhead = b?.ReadAhead; d.NewReadAhead = n?.ReadAhead;
        (d.DeltaReadAhead, d.PercentChangeReadAhead) = DeltaPercent(d.BaseReadAhead, d.NewReadAhead);

        d.BasePageServerReadAhead = b?.PageServerReadAhead; d.NewPageServerReadAhead = n?.PageServerReadAhead;
        (d.DeltaPageServerReadAhead, d.PercentChangePageServerReadAhead) = DeltaPercent(d.BasePageServerReadAhead, d.NewPageServerReadAhead);

        d.BaseLobLogical = b?.LobLogical; d.NewLobLogical = n?.LobLogical;
        (d.DeltaLobLogical, d.PercentChangeLobLogical) = DeltaPercent(d.BaseLobLogical, d.NewLobLogical);

        d.BaseLobPhysical = b?.LobPhysical; d.NewLobPhysical = n?.LobPhysical;
        (d.DeltaLobPhysical, d.PercentChangeLobPhysical) = DeltaPercent(d.BaseLobPhysical, d.NewLobPhysical);

        d.BaseLobPageServer = b?.LobPageServer; d.NewLobPageServer = n?.LobPageServer;
        (d.DeltaLobPageServer, d.PercentChangeLobPageServer) = DeltaPercent(d.BaseLobPageServer, d.NewLobPageServer);

        d.BaseLobReadAhead = b?.LobReadAhead; d.NewLobReadAhead = n?.LobReadAhead;
        (d.DeltaLobReadAhead, d.PercentChangeLobReadAhead) = DeltaPercent(d.BaseLobReadAhead, d.NewLobReadAhead);

        d.BaseLobPageServerReadAhead = b?.LobPageServerReadAhead; d.NewLobPageServerReadAhead = n?.LobPageServerReadAhead;
        (d.DeltaLobPageServerReadAhead, d.PercentChangeLobPageServerReadAhead) = DeltaPercent(d.BaseLobPageServerReadAhead, d.NewLobPageServerReadAhead);

        d.BaseSegmentReads = b?.SegmentReads; d.NewSegmentReads = n?.SegmentReads;
        (d.DeltaSegmentReads, d.PercentChangeSegmentReads) = DeltaPercent(d.BaseSegmentReads, d.NewSegmentReads);

        d.BaseSegmentSkipped = b?.SegmentSkipped; d.NewSegmentSkipped = n?.SegmentSkipped;
        (d.DeltaSegmentSkipped, d.PercentChangeSegmentSkipped) = DeltaPercent(d.BaseSegmentSkipped, d.NewSegmentSkipped);

        d.BasePercentRead = b?.PercentRead; d.NewPercentRead = n?.PercentRead;
        (d.DeltaPercentRead, d.PercentChangePercentRead) = DeltaPercentDouble(d.BasePercentRead, d.NewPercentRead);
    }

    private static void AssignTotals(IoRowDiff d, IoGroupTotal? b, IoGroupTotal? n)
    {
        d.BaseScan = b?.Scan; d.NewScan = n?.Scan;
        (d.DeltaScan, d.PercentChangeScan) = DeltaPercent(d.BaseScan, d.NewScan);

        d.BaseLogical = b?.Logical; d.NewLogical = n?.Logical;
        (d.DeltaLogical, d.PercentChangeLogical) = DeltaPercent(d.BaseLogical, d.NewLogical);

        d.BasePhysical = b?.Physical; d.NewPhysical = n?.Physical;
        (d.DeltaPhysical, d.PercentChangePhysical) = DeltaPercent(d.BasePhysical, d.NewPhysical);

        d.BasePageServer = b?.PageServer; d.NewPageServer = n?.PageServer;
        (d.DeltaPageServer, d.PercentChangePageServer) = DeltaPercent(d.BasePageServer, d.NewPageServer);

        d.BaseReadAhead = b?.ReadAhead; d.NewReadAhead = n?.ReadAhead;
        (d.DeltaReadAhead, d.PercentChangeReadAhead) = DeltaPercent(d.BaseReadAhead, d.NewReadAhead);

        d.BasePageServerReadAhead = b?.PageServerReadAhead; d.NewPageServerReadAhead = n?.PageServerReadAhead;
        (d.DeltaPageServerReadAhead, d.PercentChangePageServerReadAhead) = DeltaPercent(d.BasePageServerReadAhead, d.NewPageServerReadAhead);

        d.BaseLobLogical = b?.LobLogical; d.NewLobLogical = n?.LobLogical;
        (d.DeltaLobLogical, d.PercentChangeLobLogical) = DeltaPercent(d.BaseLobLogical, d.NewLobLogical);

        d.BaseLobPhysical = b?.LobPhysical; d.NewLobPhysical = n?.LobPhysical;
        (d.DeltaLobPhysical, d.PercentChangeLobPhysical) = DeltaPercent(d.BaseLobPhysical, d.NewLobPhysical);

        d.BaseLobPageServer = b?.LobPageServer; d.NewLobPageServer = n?.LobPageServer;
        (d.DeltaLobPageServer, d.PercentChangeLobPageServer) = DeltaPercent(d.BaseLobPageServer, d.NewLobPageServer);

        d.BaseLobReadAhead = b?.LobReadAhead; d.NewLobReadAhead = n?.LobReadAhead;
        (d.DeltaLobReadAhead, d.PercentChangeLobReadAhead) = DeltaPercent(d.BaseLobReadAhead, d.NewLobReadAhead);

        d.BaseLobPageServerReadAhead = b?.LobPageServerReadAhead; d.NewLobPageServerReadAhead = n?.LobPageServerReadAhead;
        (d.DeltaLobPageServerReadAhead, d.PercentChangeLobPageServerReadAhead) = DeltaPercent(d.BaseLobPageServerReadAhead, d.NewLobPageServerReadAhead);

        d.BaseSegmentReads = b?.SegmentReads; d.NewSegmentReads = n?.SegmentReads;
        (d.DeltaSegmentReads, d.PercentChangeSegmentReads) = DeltaPercent(d.BaseSegmentReads, d.NewSegmentReads);

        d.BaseSegmentSkipped = b?.SegmentSkipped; d.NewSegmentSkipped = n?.SegmentSkipped;
        (d.DeltaSegmentSkipped, d.PercentChangeSegmentSkipped) = DeltaPercent(d.BaseSegmentSkipped, d.NewSegmentSkipped);

        d.BasePercentRead = b?.PercentRead; d.NewPercentRead = n?.PercentRead;
        (d.DeltaPercentRead, d.PercentChangePercentRead) = DeltaPercentDouble(d.BasePercentRead, d.NewPercentRead);
    }

    private static (int? delta, double? pct) DeltaPercent(int? b, int? n)
    {
        if (b == null || n == null) return (null, null);
        int delta = n.Value - b.Value;
        double? pct = b.Value != 0 ? (double?)(100.0 * delta / b.Value) : null;
        return (delta, pct);
    }

    private static (double? delta, double? pct) DeltaPercentDouble(double? b, double? n)
    {
        if (b == null || n == null) return (null, null);
        double delta = n.Value - b.Value;
        double? pct = b.Value != 0.0 ? (double?)(100.0 * delta / b.Value) : null;
        return (delta, pct);
    }

    private static List<TimeRowDiff> DiffTimeRows(List<TimeRow> baseRows, List<TimeRow> newRows)
    {
        var diffs = new List<TimeRowDiff>();
        int max = Math.Max(baseRows.Count, newRows.Count);
        for (int i = 0; i < max; i++)
        {
            var b = i < baseRows.Count ? baseRows[i] : null;
            var n = i < newRows.Count ? newRows[i] : null;
            var presence = (b != null && n != null) ? DiffPresence.BothMatched
                : (b != null) ? DiffPresence.OnlyInBase
                : DiffPresence.OnlyInNew;

            var d = new TimeRowDiff
            {
                RowType = n?.RowType ?? b?.RowType ?? RowType.ExecutionTime,
                Presence = presence,
                BaseCpuMs = b?.CpuMs,
                NewCpuMs = n?.CpuMs,
                BaseElapsedMs = b?.ElapsedMs,
                NewElapsedMs = n?.ElapsedMs,
            };
            (d.DeltaCpuMs, d.PercentChangeCpuMs) = DeltaPercent(d.BaseCpuMs, d.NewCpuMs);
            (d.DeltaElapsedMs, d.PercentChangeElapsedMs) = DeltaPercent(d.BaseElapsedMs, d.NewElapsedMs);
            diffs.Add(d);
        }
        return diffs;
    }

    private static TimeRowDiff DiffTimeTotal(TimeTotal b, TimeTotal n, RowType rowType)
    {
        var d = new TimeRowDiff
        {
            RowType = rowType,
            Presence = DiffPresence.BothMatched,
            BaseCpuMs = b.CpuMs,
            NewCpuMs = n.CpuMs,
            BaseElapsedMs = b.ElapsedMs,
            NewElapsedMs = n.ElapsedMs,
        };
        (d.DeltaCpuMs, d.PercentChangeCpuMs) = DeltaPercent(d.BaseCpuMs, d.NewCpuMs);
        (d.DeltaElapsedMs, d.PercentChangeElapsedMs) = DeltaPercent(d.BaseElapsedMs, d.NewElapsedMs);
        return d;
    }

    private static RowsAffectedDiff? DiffRowsAffected(RowsAffectedRow? b, RowsAffectedRow? n)
    {
        if (b == null && n == null) return null;
        var d = new RowsAffectedDiff
        {
            BaseCount = b?.Count,
            NewCount = n?.Count,
            Label = n?.Label ?? b?.Label ?? "",
            Presence = (b != null && n != null) ? DiffPresence.BothMatched
                : (b != null) ? DiffPresence.OnlyInBase
                : DiffPresence.OnlyInNew,
        };
        var (delta, pct) = DeltaPercent(d.BaseCount, d.NewCount);
        d.Delta = delta;
        d.PercentChange = pct;
        return d;
    }

    private static CompletionTimeDiff? DiffCompletionTime(CompletionTimeRow? b, CompletionTimeRow? n)
    {
        if (b == null && n == null) return null;
        var d = new CompletionTimeDiff
        {
            BaseTimestamp = b?.Timestamp,
            NewTimestamp = n?.Timestamp,
            Label = n?.Label ?? b?.Label ?? "",
            Presence = (b != null && n != null) ? DiffPresence.BothMatched
                : (b != null) ? DiffPresence.OnlyInBase
                : DiffPresence.OnlyInNew,
        };
        if (b != null && n != null)
            d.Delta = n.Timestamp - b.Timestamp;
        return d;
    }

    // Sums every RowsAffectedRow across the whole stream. The label is echoed from the
    // last new-side row (or base when new has none) so the rendering layer can append
    // it, matching the convention used for the per-statement diffs.
    private static RowsAffectedDiff SumRowsAffected(ParseResult b, ParseResult n)
    {
        int baseTotal = 0;
        int newTotal = 0;
        bool sawBase = false;
        bool sawNew = false;
        string label = "";

        foreach (var row in b.Data)
        {
            if (row is RowsAffectedRow ra)
            {
                baseTotal += ra.Count;
                sawBase = true;
                if (string.IsNullOrEmpty(label)) label = ra.Label ?? "";
            }
        }
        foreach (var row in n.Data)
        {
            if (row is RowsAffectedRow ra)
            {
                newTotal += ra.Count;
                sawNew = true;
                if (!string.IsNullOrEmpty(ra.Label)) label = ra.Label;
            }
        }

        var d = new RowsAffectedDiff { Label = label };
        if (!sawBase && !sawNew)
        {
            d.BaseCount = null;
            d.NewCount = null;
            d.Presence = DiffPresence.BothMatched;
            return d;
        }
        d.BaseCount = sawBase ? baseTotal : (int?)null;
        d.NewCount = sawNew ? newTotal : (int?)null;
        d.Presence = (sawBase && sawNew) ? DiffPresence.BothMatched
            : sawBase ? DiffPresence.OnlyInBase
            : DiffPresence.OnlyInNew;
        var (delta, pct) = DeltaPercent(d.BaseCount, d.NewCount);
        d.Delta = delta;
        d.PercentChange = pct;
        return d;
    }

    private sealed class StatementFrame
    {
        public IoGroup? Io;
        public List<TimeRow> TimeRows = new();
        public RowsAffectedRow? RowsAffected;
        public CompletionTimeRow? CompletionTime;
    }
}
