using System;
using System.Collections.Generic;
using System.Linq;
using StatisticsParser.Core.Comparison;
using StatisticsParser.Core.Models;
using StatisticsParser.Core.Parsing;
using Xunit;

namespace StatisticsParser.Core.Tests;

public class ComparerTests
{
    [Fact]
    public void Compare_NullBase_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Comparer.Compare(null!, new ParseResult()));
    }

    [Fact]
    public void Compare_NullNew_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Comparer.Compare(new ParseResult(), null!));
    }

    [Fact]
    public void Compare_EmptyResults_StatementsNotAligned_GrandTotalsAllZero()
    {
        var diff = Comparer.Compare(new ParseResult(), new ParseResult());

        Assert.False(diff.StatementsAligned);
        Assert.Empty(diff.Statements);
        Assert.Empty(diff.IoGrandTotalDiff.Data);
        Assert.Equal(0, diff.CompileGrandTotal.DeltaCpuMs);
        Assert.Equal(0, diff.ExecutionGrandTotal.DeltaCpuMs);
        Assert.Equal(0, diff.CompileGrandTotal.DeltaElapsedMs);
        Assert.Equal(0, diff.ExecutionGrandTotal.DeltaElapsedMs);
        Assert.Null(diff.RowsAffectedGrandTotal.BaseCount);
        Assert.Null(diff.RowsAffectedGrandTotal.NewCount);
    }

    [Fact]
    public void Compare_IdenticalResults_AllDeltasZero()
    {
        var b = BuildSingleStatement(("Posts", 5, 1000), ("Users", 3, 50));
        var n = BuildSingleStatement(("Posts", 5, 1000), ("Users", 3, 50));

        var diff = Comparer.Compare(b, n);

        Assert.True(diff.StatementsAligned);
        Assert.Single(diff.Statements);
        var io = diff.Statements[0].IoDiff!;
        Assert.All(io.Data, r =>
        {
            Assert.Equal(0, r.DeltaLogical);
            Assert.Equal(0, r.DeltaScan);
        });
        Assert.Equal(0, io.Total.DeltaLogical);
        Assert.Equal(0, diff.IoGrandTotalDiff.Total.DeltaLogical);
    }

    [Fact]
    public void Compare_AlignedStatementCounts_PopulatesPerStatement()
    {
        var b = BuildResultFromGroups(
            BuildIoGroup(0, ("Posts", 1, 100)),
            BuildIoGroup(1, ("Users", 2, 50)));
        var n = BuildResultFromGroups(
            BuildIoGroup(0, ("Posts", 1, 150)),
            BuildIoGroup(1, ("Users", 2, 30)));

        var diff = Comparer.Compare(b, n);

        Assert.True(diff.StatementsAligned);
        Assert.Equal(2, diff.Statements.Count);
        Assert.Equal(50, diff.Statements[0].IoDiff!.Data.Single().DeltaLogical);
        Assert.Equal(-20, diff.Statements[1].IoDiff!.Data.Single().DeltaLogical);
    }

    [Fact]
    public void Compare_MisalignedStatementCounts_StatementsEmpty_GrandTotalsStillPopulated()
    {
        var b = BuildResultFromGroups(
            BuildIoGroup(0, ("Posts", 1, 100)));
        var n = BuildResultFromGroups(
            BuildIoGroup(0, ("Posts", 1, 150)),
            BuildIoGroup(1, ("Users", 2, 30)));

        var diff = Comparer.Compare(b, n);

        Assert.False(diff.StatementsAligned);
        Assert.Empty(diff.Statements);
        Assert.Equal(2, diff.IoGrandTotalDiff.Data.Count);
    }

    [Fact]
    public void Compare_IoRowOnlyInBase_PresenceFlag_NewSideNull()
    {
        var b = BuildSingleStatement(("Posts", 1, 100), ("Users", 1, 50));
        var n = BuildSingleStatement(("Posts", 1, 100));

        var diff = Comparer.Compare(b, n);

        var users = diff.Statements[0].IoDiff!.Data.Single(r => r.TableName == "Users");
        Assert.Equal(DiffPresence.OnlyInBase, users.Presence);
        Assert.Equal(50, users.BaseLogical);
        Assert.Null(users.NewLogical);
        Assert.Null(users.DeltaLogical);
        Assert.Null(users.PercentChangeLogical);
    }

    [Fact]
    public void Compare_IoRowOnlyInNew_PresenceFlag_BaseSideNull()
    {
        var b = BuildSingleStatement(("Posts", 1, 100));
        var n = BuildSingleStatement(("Posts", 1, 100), ("Users", 1, 50));

        var diff = Comparer.Compare(b, n);

        var users = diff.Statements[0].IoDiff!.Data.Single(r => r.TableName == "Users");
        Assert.Equal(DiffPresence.OnlyInNew, users.Presence);
        Assert.Null(users.BaseLogical);
        Assert.Equal(50, users.NewLogical);
        Assert.Null(users.DeltaLogical);
    }

    [Fact]
    public void Compare_TableNameMatch_IsCaseInsensitive()
    {
        var b = BuildSingleStatement(("Posts", 1, 100));
        var n = BuildSingleStatement(("POSTS", 1, 200));

        var diff = Comparer.Compare(b, n);

        var posts = diff.Statements[0].IoDiff!.Data.Single();
        Assert.Equal(DiffPresence.BothMatched, posts.Presence);
        Assert.Equal(100, posts.DeltaLogical);
    }

    // SQL Server pads session-temp names to sysname (128 chars) with underscores and a fresh
    // 12-hex suffix on every batch run. The comparer normalizes that suffix so two runs of the
    // same DDL pair the temp tables together instead of treating them as different rows.
    [Fact]
    public void Compare_TempTablesWithGeneratedSuffix_MatchAsSameTable()
    {
        const string padding = "______________________________________________________________________________________________________________";
        var baseName = "#Orders" + padding + "00000000004C";
        var newName  = "#Orders" + padding + "00000000004D";

        var b = BuildSingleStatement((baseName, 1, 100));
        var n = BuildSingleStatement((newName, 1, 150));

        var diff = Comparer.Compare(b, n);

        var row = Assert.Single(diff.Statements[0].IoDiff!.Data);
        Assert.Equal(DiffPresence.BothMatched, row.Presence);
        Assert.Equal(50, row.DeltaLogical);
        // Grand total also collapses to a single row.
        Assert.Single(diff.IoGrandTotalDiff.Data);
    }

    [Fact]
    public void Compare_TempTablesWithoutSuffix_AreNotMerged()
    {
        // A user-named temp table without the 12-hex generated suffix must NOT collapse with
        // a generated session-temp; only the precise sysname-padded shape is normalized.
        var b = BuildSingleStatement(("#orders", 1, 100));
        var n = BuildSingleStatement(("#OrdersWork", 1, 150));

        var diff = Comparer.Compare(b, n);

        Assert.Equal(2, diff.Statements[0].IoDiff!.Data.Count);
        Assert.Contains(diff.Statements[0].IoDiff!.Data, r => r.Presence == DiffPresence.OnlyInBase);
        Assert.Contains(diff.Statements[0].IoDiff!.Data, r => r.Presence == DiffPresence.OnlyInNew);
    }

    public static IEnumerable<object[]> NumericIoColumnProps()
    {
        // Each pair: (column-setter applied to IoRow, predicate that asserts the expected delta on IoRowDiff).
        yield return new object[] { "Scan" };
        yield return new object[] { "Logical" };
        yield return new object[] { "Physical" };
        yield return new object[] { "PageServer" };
        yield return new object[] { "ReadAhead" };
        yield return new object[] { "PageServerReadAhead" };
        yield return new object[] { "LobLogical" };
        yield return new object[] { "LobPhysical" };
        yield return new object[] { "LobPageServer" };
        yield return new object[] { "LobReadAhead" };
        yield return new object[] { "LobPageServerReadAhead" };
        yield return new object[] { "SegmentReads" };
        yield return new object[] { "SegmentSkipped" };
    }

    [Theory]
    [MemberData(nameof(NumericIoColumnProps))]
    public void Compare_PerMetricDelta_ParameterizedOverEveryNumericProperty(string property)
    {
        // Build a base IoRow and new IoRow that differ only in the named property by a known delta.
        var bRow = new IoRow { TableName = "T" };
        var nRow = new IoRow { TableName = "T" };
        SetIntProp(bRow, property, 10);
        SetIntProp(nRow, property, 25);

        var b = WrapAsParseResult(bRow);
        var n = WrapAsParseResult(nRow);

        var diff = Comparer.Compare(b, n);
        var rowDiff = diff.Statements[0].IoDiff!.Data.Single();

        Assert.Equal(15, GetIntProp(rowDiff, "Delta" + property));
        Assert.Equal(10, GetIntProp(rowDiff, "Base" + property));
        Assert.Equal(25, GetIntProp(rowDiff, "New" + property));
        Assert.Equal(150.0, GetDoubleProp(rowDiff, "PercentChange" + property));
    }

    [Fact]
    public void Compare_PercentChangeFormula_BaseNonZero()
    {
        var b = BuildSingleStatement(("Posts", 1, 100));
        var n = BuildSingleStatement(("Posts", 1, 125));

        var diff = Comparer.Compare(b, n);
        var posts = diff.Statements[0].IoDiff!.Data.Single();

        Assert.Equal(25, posts.DeltaLogical);
        Assert.Equal(25.0, posts.PercentChangeLogical);
    }

    [Fact]
    public void Compare_PercentChange_BaseZero_ReturnsNull()
    {
        var b = BuildSingleStatement(("Posts", 1, 0));
        var n = BuildSingleStatement(("Posts", 1, 50));

        var diff = Comparer.Compare(b, n);
        var posts = diff.Statements[0].IoDiff!.Data.Single();

        Assert.Equal(50, posts.DeltaLogical);
        Assert.Null(posts.PercentChangeLogical);
    }

    [Fact]
    public void Compare_TimeRowDelta_CpuAndElapsed()
    {
        var b = BuildResultWithTimes(compileCpu: 10, compileElapsed: 20, execCpu: 100, execElapsed: 200);
        var n = BuildResultWithTimes(compileCpu: 15, compileElapsed: 25, execCpu: 80, execElapsed: 150);

        // Both sides have one IoGroup (added by helper) so per-statement diff is populated.
        var diff = Comparer.Compare(b, n);

        Assert.True(diff.StatementsAligned);
        var times = diff.Statements[0].TimeDiffs;
        Assert.Equal(2, times.Count);

        var compile = times.Single(t => t.RowType == RowType.CompileTime);
        Assert.Equal(5, compile.DeltaCpuMs);
        Assert.Equal(5, compile.DeltaElapsedMs);

        var exec = times.Single(t => t.RowType == RowType.ExecutionTime);
        Assert.Equal(-20, exec.DeltaCpuMs);
        Assert.Equal(-50, exec.DeltaElapsedMs);
    }

    [Fact]
    public void Compare_GrandCompileTotalDelta()
    {
        var b = BuildResultWithTimes(compileCpu: 10, compileElapsed: 20, execCpu: 100, execElapsed: 200);
        var n = BuildResultWithTimes(compileCpu: 25, compileElapsed: 40, execCpu: 100, execElapsed: 200);

        var diff = Comparer.Compare(b, n);

        Assert.Equal(15, diff.CompileGrandTotal.DeltaCpuMs);
        Assert.Equal(20, diff.CompileGrandTotal.DeltaElapsedMs);
    }

    [Fact]
    public void Compare_GrandExecutionTotalDelta()
    {
        var b = BuildResultWithTimes(compileCpu: 10, compileElapsed: 20, execCpu: 100, execElapsed: 200);
        var n = BuildResultWithTimes(compileCpu: 10, compileElapsed: 20, execCpu: 60, execElapsed: 130);

        var diff = Comparer.Compare(b, n);

        Assert.Equal(-40, diff.ExecutionGrandTotal.DeltaCpuMs);
        Assert.Equal(-70, diff.ExecutionGrandTotal.DeltaElapsedMs);
    }

    [Fact]
    public void Compare_GrandIoData_SortedByTableName_OrdinalIgnoreCase()
    {
        var b = new ParseResult();
        b.Total.IoTotal.Data.Add(new IoGroupTotal { TableName = "zebra", Logical = 1 });
        b.Total.IoTotal.Data.Add(new IoGroupTotal { TableName = "Apple", Logical = 2 });
        b.Total.IoTotal.Data.Add(new IoGroupTotal { TableName = "mango", Logical = 3 });

        var n = new ParseResult();
        n.Total.IoTotal.Data.Add(new IoGroupTotal { TableName = "apple", Logical = 5 });
        n.Total.IoTotal.Data.Add(new IoGroupTotal { TableName = "ZEBRA", Logical = 7 });
        n.Total.IoTotal.Data.Add(new IoGroupTotal { TableName = "Mango", Logical = 9 });

        var diff = Comparer.Compare(b, n);

        Assert.Equal(3, diff.IoGrandTotalDiff.Data.Count);
        var names = diff.IoGrandTotalDiff.Data.Select(r => r.TableName.ToLowerInvariant()).ToArray();
        Assert.Equal(new[] { "apple", "mango", "zebra" }, names);
    }

    [Fact]
    public void Compare_LanguageDefaultsToNewResult()
    {
        var b = new ParseResult { Language = ParserLanguage.English };
        var n = new ParseResult { Language = ParserLanguage.Spanish };

        var diff = Comparer.Compare(b, n);

        Assert.Same(ParserLanguage.Spanish, diff.Language);
    }

    [Fact]
    public void Compare_ColumnUnion_PreservesBaseOrder_ThenAppendsNewOnly()
    {
        var bGroup = new IoGroup
        {
            TableId = "g0",
            Columns = { IoColumn.Table, IoColumn.Scan, IoColumn.Logical, IoColumn.PercentRead },
            Data = { new IoRow { TableName = "T", Scan = 1, Logical = 5 } },
            Total = new IoGroupTotal { Scan = 1, Logical = 5 },
        };
        var nGroup = new IoGroup
        {
            TableId = "g0",
            // New introduces Physical (after Scan), keeps Logical, drops Scan.
            Columns = { IoColumn.Table, IoColumn.Physical, IoColumn.Logical, IoColumn.PercentRead },
            Data = { new IoRow { TableName = "T", Physical = 3, Logical = 5 } },
            Total = new IoGroupTotal { Physical = 3, Logical = 5 },
        };

        var b = new ParseResult(); b.Data.Add(bGroup);
        var n = new ParseResult(); n.Data.Add(nGroup);

        var diff = Comparer.Compare(b, n);
        var cols = diff.Statements[0].IoDiff!.Columns;

        // Base order: Table, Scan, Logical, [PercentRead held to end]
        // Then new-only: Physical → appended before PercentRead.
        Assert.Equal(IoColumn.Table, cols[0]);
        Assert.Equal(IoColumn.Scan, cols[1]);
        Assert.Equal(IoColumn.Logical, cols[2]);
        Assert.Equal(IoColumn.Physical, cols[3]);
        Assert.Equal(IoColumn.PercentRead, cols[cols.Count - 1]);
    }

    [Fact]
    public void Compare_SummaryTimeRowsExcluded()
    {
        var b = new ParseResult();
        b.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        b.Data.Add(new TimeRow { RowType = RowType.CompileTime, CpuMs = 10, ElapsedMs = 20 });
        b.Data.Add(new TimeRow { RowType = RowType.ExecutionTime, CpuMs = 100, ElapsedMs = 200 });
        b.Data.Add(new TimeRow { RowType = RowType.ExecutionTime, CpuMs = 110, ElapsedMs = 220, Summary = true });

        var n = new ParseResult();
        n.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        n.Data.Add(new TimeRow { RowType = RowType.CompileTime, CpuMs = 10, ElapsedMs = 20 });
        n.Data.Add(new TimeRow { RowType = RowType.ExecutionTime, CpuMs = 50, ElapsedMs = 100 });
        n.Data.Add(new TimeRow { RowType = RowType.ExecutionTime, CpuMs = 60, ElapsedMs = 120, Summary = true });

        var diff = Comparer.Compare(b, n);

        // Only the two non-summary time rows show up in the per-statement diff.
        Assert.Equal(2, diff.Statements[0].TimeDiffs.Count);
        Assert.All(diff.Statements[0].TimeDiffs, t => Assert.True(t.DeltaCpuMs.HasValue));
    }

    [Fact]
    public void Compare_RowsAffected_PerStatement_DeltaAndPercent()
    {
        var b = new ParseResult();
        b.Data.Add(new RowsAffectedRow { Count = 100, Label = "rows affected" });
        b.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        b.Data.Add(new CompletionTimeRow { Timestamp = DateTimeOffset.UtcNow, Label = "Completion time: " });

        var n = new ParseResult();
        n.Data.Add(new RowsAffectedRow { Count = 150, Label = "rows affected" });
        n.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        n.Data.Add(new CompletionTimeRow { Timestamp = DateTimeOffset.UtcNow, Label = "Completion time: " });

        var diff = Comparer.Compare(b, n);

        var ra = diff.Statements[0].RowsAffected!;
        Assert.Equal(100, ra.BaseCount);
        Assert.Equal(150, ra.NewCount);
        Assert.Equal(50, ra.Delta);
        Assert.Equal(50.0, ra.PercentChange);
        Assert.Equal(DiffPresence.BothMatched, ra.Presence);
    }

    [Fact]
    public void Compare_RowsAffected_OnlyInBase_PresenceFlag_NewSideNull()
    {
        var b = new ParseResult();
        b.Data.Add(new RowsAffectedRow { Count = 100, Label = "rows affected" });
        b.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        b.Data.Add(new CompletionTimeRow { Timestamp = DateTimeOffset.UtcNow, Label = "Completion time: " });

        var n = new ParseResult();
        n.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        n.Data.Add(new CompletionTimeRow { Timestamp = DateTimeOffset.UtcNow, Label = "Completion time: " });

        var diff = Comparer.Compare(b, n);

        var ra = diff.Statements[0].RowsAffected!;
        Assert.Equal(DiffPresence.OnlyInBase, ra.Presence);
        Assert.Equal(100, ra.BaseCount);
        Assert.Null(ra.NewCount);
        Assert.Null(ra.Delta);
    }

    [Fact]
    public void Compare_RowsAffected_OnlyInNew_PresenceFlag_BaseSideNull()
    {
        var b = new ParseResult();
        b.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        b.Data.Add(new CompletionTimeRow { Timestamp = DateTimeOffset.UtcNow, Label = "Completion time: " });

        var n = new ParseResult();
        n.Data.Add(new RowsAffectedRow { Count = 75, Label = "rows affected" });
        n.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        n.Data.Add(new CompletionTimeRow { Timestamp = DateTimeOffset.UtcNow, Label = "Completion time: " });

        var diff = Comparer.Compare(b, n);

        var ra = diff.Statements[0].RowsAffected!;
        Assert.Equal(DiffPresence.OnlyInNew, ra.Presence);
        Assert.Null(ra.BaseCount);
        Assert.Equal(75, ra.NewCount);
        Assert.Null(ra.Delta);
    }

    [Fact]
    public void Compare_RowsAffected_GrandTotalSumsAcrossStatements()
    {
        var b = new ParseResult();
        b.Data.Add(new RowsAffectedRow { Count = 10, Label = "rows affected" });
        b.Data.Add(new RowsAffectedRow { Count = 20, Label = "rows affected" });
        b.Data.Add(new RowsAffectedRow { Count = 5, Label = "rows affected" });

        var n = new ParseResult();
        n.Data.Add(new RowsAffectedRow { Count = 100, Label = "rows affected" });
        n.Data.Add(new RowsAffectedRow { Count = 50, Label = "rows affected" });

        var diff = Comparer.Compare(b, n);

        Assert.Equal(35, diff.RowsAffectedGrandTotal.BaseCount);
        Assert.Equal(150, diff.RowsAffectedGrandTotal.NewCount);
        Assert.Equal(115, diff.RowsAffectedGrandTotal.Delta);
    }

    [Fact]
    public void Compare_CompletionTime_PerStatement_DeltaIsTimeSpan()
    {
        var baseTime = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);
        var newTime = baseTime.AddSeconds(3.5);

        var b = new ParseResult();
        b.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        b.Data.Add(new CompletionTimeRow { Timestamp = baseTime, Label = "Completion time: " });

        var n = new ParseResult();
        n.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        n.Data.Add(new CompletionTimeRow { Timestamp = newTime, Label = "Completion time: " });

        var diff = Comparer.Compare(b, n);

        var ct = diff.Statements[0].CompletionTime!;
        Assert.Equal(baseTime, ct.BaseTimestamp);
        Assert.Equal(newTime, ct.NewTimestamp);
        Assert.Equal(TimeSpan.FromSeconds(3.5), ct.Delta);
        Assert.Equal(DiffPresence.BothMatched, ct.Presence);
    }

    [Fact]
    public void Compare_CompletionTime_OnlyInBase()
    {
        var baseTime = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

        var b = new ParseResult();
        b.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        b.Data.Add(new CompletionTimeRow { Timestamp = baseTime, Label = "Completion time: " });

        var n = new ParseResult();
        n.Data.Add(BuildIoGroup(0, ("T", 1, 1)));

        var diff = Comparer.Compare(b, n);

        var ct = diff.Statements[0].CompletionTime!;
        Assert.Equal(DiffPresence.OnlyInBase, ct.Presence);
        Assert.Equal(baseTime, ct.BaseTimestamp);
        Assert.Null(ct.NewTimestamp);
        Assert.Null(ct.Delta);
    }

    [Fact]
    public void Compare_CompletionTime_OnlyInNew()
    {
        var newTime = new DateTimeOffset(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

        var b = new ParseResult();
        b.Data.Add(BuildIoGroup(0, ("T", 1, 1)));

        var n = new ParseResult();
        n.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        n.Data.Add(new CompletionTimeRow { Timestamp = newTime, Label = "Completion time: " });

        var diff = Comparer.Compare(b, n);

        var ct = diff.Statements[0].CompletionTime!;
        Assert.Equal(DiffPresence.OnlyInNew, ct.Presence);
        Assert.Null(ct.BaseTimestamp);
        Assert.Equal(newTime, ct.NewTimestamp);
        Assert.Null(ct.Delta);
    }

    [Fact]
    public void Compare_StatementFrameExtraction_HandlesMissingRowsAffectedOrCompletionTime()
    {
        // Statement with no RowsAffected and no CompletionTime — IoGroup + TimeRow only.
        var b = new ParseResult();
        b.Data.Add(BuildIoGroup(0, ("T", 1, 100)));
        b.Data.Add(new TimeRow { RowType = RowType.ExecutionTime, CpuMs = 10, ElapsedMs = 15 });

        var n = new ParseResult();
        n.Data.Add(BuildIoGroup(0, ("T", 1, 80)));
        n.Data.Add(new TimeRow { RowType = RowType.ExecutionTime, CpuMs = 8, ElapsedMs = 12 });

        var diff = Comparer.Compare(b, n);

        Assert.True(diff.StatementsAligned);
        Assert.Single(diff.Statements);
        Assert.Null(diff.Statements[0].RowsAffected);
        Assert.Null(diff.Statements[0].CompletionTime);
        Assert.Equal(-20, diff.Statements[0].IoDiff!.Data.Single().DeltaLogical);
        Assert.Equal(-2, diff.Statements[0].TimeDiffs.Single().DeltaCpuMs);
    }

    // ---------- helpers ----------

    private static ParseResult BuildSingleStatement(params (string Name, int Scan, int Logical)[] rows)
    {
        var r = new ParseResult();
        r.Data.Add(BuildIoGroup(0, rows));
        // Also populate grand total to mirror the parser's behavior, so grand-total assertions work.
        foreach (var (name, scan, logical) in rows)
        {
            r.Total.IoTotal.Data.Add(new IoGroupTotal { TableName = name, Scan = scan, Logical = logical });
            r.Total.IoTotal.Total.Scan += scan;
            r.Total.IoTotal.Total.Logical += logical;
        }
        return r;
    }

    private static ParseResult BuildResultFromGroups(params IoGroup[] groups)
    {
        var r = new ParseResult();
        foreach (var g in groups)
        {
            r.Data.Add(g);
            foreach (var row in g.Data)
            {
                r.Total.IoTotal.Data.Add(new IoGroupTotal
                {
                    TableName = row.TableName,
                    Scan = row.Scan,
                    Logical = row.Logical,
                });
                r.Total.IoTotal.Total.Scan += row.Scan;
                r.Total.IoTotal.Total.Logical += row.Logical;
            }
        }
        return r;
    }

    private static IoGroup BuildIoGroup(int index, params (string Name, int Scan, int Logical)[] rows)
    {
        var g = new IoGroup
        {
            TableId = "resultTable_" + index,
            Columns = { IoColumn.Table, IoColumn.Scan, IoColumn.Logical, IoColumn.PercentRead },
        };
        foreach (var (name, scan, logical) in rows)
        {
            g.Data.Add(new IoRow { TableName = name, Scan = scan, Logical = logical });
            g.Total.Scan += scan;
            g.Total.Logical += logical;
        }
        return g;
    }

    private static ParseResult BuildResultWithTimes(int compileCpu, int compileElapsed, int execCpu, int execElapsed)
    {
        var r = new ParseResult();
        r.Data.Add(BuildIoGroup(0, ("T", 1, 1)));
        r.Data.Add(new TimeRow { RowType = RowType.CompileTime, CpuMs = compileCpu, ElapsedMs = compileElapsed });
        r.Data.Add(new TimeRow { RowType = RowType.ExecutionTime, CpuMs = execCpu, ElapsedMs = execElapsed });
        r.Total.CompileTotal.CpuMs = compileCpu;
        r.Total.CompileTotal.ElapsedMs = compileElapsed;
        r.Total.ExecutionTotal.CpuMs = execCpu;
        r.Total.ExecutionTotal.ElapsedMs = execElapsed;
        return r;
    }

    private static ParseResult WrapAsParseResult(IoRow row)
    {
        var r = new ParseResult();
        var g = new IoGroup { TableId = "g0", Columns = { IoColumn.Table, IoColumn.Logical } };
        g.Data.Add(row);
        r.Data.Add(g);
        return r;
    }

    private static void SetIntProp(object instance, string name, int value)
    {
        var prop = instance.GetType().GetProperty(name)
            ?? throw new InvalidOperationException("missing property " + name);
        prop.SetValue(instance, value);
    }

    private static int? GetIntProp(object instance, string name)
    {
        var prop = instance.GetType().GetProperty(name)
            ?? throw new InvalidOperationException("missing property " + name);
        return (int?)prop.GetValue(instance);
    }

    private static double? GetDoubleProp(object instance, string name)
    {
        var prop = instance.GetType().GetProperty(name)
            ?? throw new InvalidOperationException("missing property " + name);
        return (double?)prop.GetValue(instance);
    }
}
