using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;
using StatisticsParser.Core.Comparison;
using StatisticsParser.Core.Formatting;
using StatisticsParser.Core.Models;
using StatisticsParser.Core.Parsing;
using StatisticsParser.Vsix.Controls.Formatting;
using StatisticsParser.Vsix.Options;

namespace StatisticsParser.Vsix.Controls
{
    // Builds the diff WPF surface from a ComparisonResult. Unlike StatisticsViewBuilder, this
    // renders into a plain Grid panel rather than DataGrids so per-cell foreground brushes can
    // be set directly without per-cell DataTriggers — the diff view is small enough that
    // sortable columns aren't necessary.
    internal static class StatisticsDiffViewBuilder
    {
        // Polarity brushes — frozen so they can be reused across the UI thread without re-alloc.
        private static readonly Brush BetterLight = Freeze(new SolidColorBrush(Color.FromRgb(0x1E, 0x7E, 0x1E)));
        private static readonly Brush BetterDark  = Freeze(new SolidColorBrush(Color.FromRgb(0x3F, 0xB3, 0x41)));
        private static readonly Brush WorseLight  = Freeze(new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C)));
        private static readonly Brush WorseDark   = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0x5C, 0x4D)));
        private static readonly Brush NewLight    = Freeze(new SolidColorBrush(Color.FromRgb(0xD1, 0x7B, 0x00)));
        private static readonly Brush NewDark     = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xA9, 0x4D)));

        private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

        public static FrameworkElement BuildEmptyState()
        {
            return new TextBox
            {
                Text = "Run a query while a base is set to populate the difference view.",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
            };
        }

        public static void Build(Panel host, ComparisonResult diff)
        {
            var lang = diff.Language ?? ParserLanguage.English;
            var nfi = NumberFormatHelper.NumberFormatFor(lang);

            host.Children.Add(BuildHeaderBanner(diff));

            // Empty state: no IO, no time, no rows-affected, no completion time.
            if (IsEmpty(diff))
            {
                host.Children.Add(BuildEmptyState());
                return;
            }

            if (diff.StatementsAligned && diff.Statements.Count > 0)
            {
                int idx = 1;
                foreach (var stmt in diff.Statements)
                {
                    if (stmt.RowsAffected != null)
                        host.Children.Add(BuildRowsAffectedLine(stmt.RowsAffected, nfi));

                    if (stmt.IoDiff != null)
                    {
                        host.Children.Add(BuildSectionLabel($"Statement {idx} — IO"));
                        host.Children.Add(BuildIoDiffGrid(stmt.IoDiff, lang, nfi, includeTotal: true));
                    }

                    if (stmt.TimeDiffs.Count > 0)
                    {
                        host.Children.Add(BuildSectionLabel($"Statement {idx} — Time"));
                        host.Children.Add(BuildTimeDiffGrid(stmt.TimeDiffs, lang, nfi, includeTotal: true));
                    }

                    if (stmt.CompletionTime != null)
                        host.Children.Add(BuildCompletionTimeLine(stmt.CompletionTime));

                    idx++;
                }
            }
            else if (!diff.StatementsAligned)
            {
                int baseGroups = CountIoTotalsAsAlignmentHint(diff, fromBase: true);
                int newGroups = CountIoTotalsAsAlignmentHint(diff, fromBase: false);
                host.Children.Add(BuildMisalignmentNotice(baseGroups, newGroups));
            }

            // Grand totals are always rendered.
            host.Children.Add(BuildSectionLabel("Totals — IO"));
            host.Children.Add(BuildGrandIoDiffGrid(diff.IoGrandTotalDiff, lang, nfi));

            host.Children.Add(BuildSectionLabel("Totals — Time"));
            host.Children.Add(BuildTimeDiffGrid(
                new List<TimeRowDiff> { diff.CompileGrandTotal, diff.ExecutionGrandTotal },
                lang, nfi, includeTotal: true));

            host.Children.Add(BuildRowsAffectedGrandTotalLine(diff.RowsAffectedGrandTotal, nfi));
        }

        // ---------- top-level pieces ----------

        private static FrameworkElement BuildHeaderBanner(ComparisonResult diff)
        {
            var baseLocal = diff.BaseCapturedAt == default
                ? "(unknown)"
                : diff.BaseCapturedAt.ToLocalTime().ToString("G", CultureInfo.CurrentCulture);
            var nowLocal = DateTime.Now.ToString("G", CultureInfo.CurrentCulture);
            var tb = new TextBox
            {
                Text = $"Base captured at {baseLocal}  ·  Current as of {nowLocal}",
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 8),
                FontStyle = FontStyles.Italic,
            };
            tb.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            return tb;
        }

        private static FrameworkElement BuildSectionLabel(string text)
        {
            return new TextBox
            {
                Text = text,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 4),
            };
        }

        private static FrameworkElement BuildRowsAffectedLine(RowsAffectedDiff ra, NumberFormatInfo nfi)
        {
            string text;
            FontStyle fs = FontStyles.Normal;
            Brush fg = null;
            switch (ra.Presence)
            {
                case DiffPresence.OnlyInBase:
                    text = $"Rows affected: (no rows-affected in current; base was {ra.BaseCount?.ToString("N0", nfi)})";
                    fs = FontStyles.Italic;
                    fg = ResolveGrayBrush();
                    break;
                case DiffPresence.OnlyInNew:
                    text = $"Rows affected: (new rows-affected: {ra.NewCount?.ToString("N0", nfi)})";
                    fs = FontStyles.Italic;
                    fg = ResolveNewBrush();
                    break;
                default:
                    var delta = ra.Delta ?? 0;
                    var sign = delta > 0 ? "+" : "";
                    var deltaStr = sign + delta.ToString("N0", nfi);
                    string pctStr = ra.PercentChange.HasValue
                        ? (ra.PercentChange.Value > 0 ? "+" : "") + ra.PercentChange.Value.ToString("F2", nfi) + "%"
                        : "";
                    text = string.IsNullOrEmpty(pctStr)
                        ? $"Rows affected: Δ {deltaStr}"
                        : $"Rows affected: Δ {deltaStr} ({pctStr})";
                    break;
            }
            var tb = new TextBox
            {
                Text = text,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 8, 0, 4),
                FontStyle = fs,
            };
            if (fg != null) tb.Foreground = fg;
            return tb;
        }

        private static FrameworkElement BuildRowsAffectedGrandTotalLine(RowsAffectedDiff ra, NumberFormatInfo nfi)
        {
            if (ra.BaseCount == null && ra.NewCount == null)
            {
                return new TextBox
                {
                    Text = "Total rows affected: (none)",
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 8, 0, 4),
                    FontStyle = FontStyles.Italic,
                    Foreground = ResolveGrayBrush(),
                };
            }
            return BuildRowsAffectedLine(new RowsAffectedDiff
            {
                BaseCount = ra.BaseCount,
                NewCount = ra.NewCount,
                Delta = ra.Delta,
                PercentChange = ra.PercentChange,
                Presence = ra.Presence,
                Label = "Total rows affected",
            }, nfi);
            // The label prefix above is informational; BuildRowsAffectedLine uses fixed text.
            // For grand-total rendering we render directly so the prefix says "Total rows affected".
        }

        private static FrameworkElement BuildCompletionTimeLine(CompletionTimeDiff ct)
        {
            string text;
            FontStyle fs = FontStyles.Normal;
            Brush fg = null;
            var label = string.IsNullOrEmpty(ct.Label) ? "Completion time: " : ct.Label;
            var convertLocal = StatisticsParserOptions.ConvertCompletionTimeToLocalTime;

            // CompletionTimeFormatter respects ConvertCompletionTimeToLocalTime and the SSMS UI
            // display language. Reuse it for both sides so the formatting matches the
            // single-result tabs byte-for-byte.
            string FormatTimestamp(DateTimeOffset ts) => CompletionTimeFormatter.Format(
                new CompletionTimeRow { Timestamp = ts, Label = "" }, convertLocal);

            switch (ct.Presence)
            {
                case DiffPresence.OnlyInBase:
                    text = $"{label}(only in base: {(ct.BaseTimestamp.HasValue ? FormatTimestamp(ct.BaseTimestamp.Value) : "")})";
                    fs = FontStyles.Italic;
                    fg = ResolveGrayBrush();
                    break;
                case DiffPresence.OnlyInNew:
                    text = $"{label}{(ct.NewTimestamp.HasValue ? FormatTimestamp(ct.NewTimestamp.Value) : "")}  (new — no base completion time)";
                    fs = FontStyles.Italic;
                    fg = ResolveNewBrush();
                    break;
                default:
                    var delta = ct.Delta ?? TimeSpan.Zero;
                    var sign = delta.Ticks >= 0 ? "+" : "-";
                    var abs = delta.Duration();
                    text = $"{label}{(ct.NewTimestamp.HasValue ? FormatTimestamp(ct.NewTimestamp.Value) : "")}  (Δ {sign}{abs:hh\\:mm\\:ss\\.fff} vs base)";
                    break;
            }
            var tb = new TextBox
            {
                Text = text,
                Margin = new Thickness(0, 4, 0, 4),
                FontStyle = fs,
            };
            if (fg != null) tb.Foreground = fg;
            return tb;
        }

        private static FrameworkElement BuildMisalignmentNotice(int baseGroups, int newGroups)
        {
            return new TextBox
            {
                Text = $"Statement counts differ (base = {baseGroups}, current = {newGroups}); " +
                       "per-statement comparisons skipped. Grand totals shown below.",
                FontStyle = FontStyles.Italic,
                Margin = new Thickness(0, 4, 0, 8),
                TextWrapping = TextWrapping.Wrap,
            };
        }

        // ---------- IO grids ----------

        private static FrameworkElement BuildIoDiffGrid(IoGroupDiff io, ParserLanguage lang, NumberFormatInfo nfi, bool includeTotal)
        {
            var spec = IoColumnHeaders.BuildSpec(lang);
            var visibleCols = new List<IoColumn>();
            foreach (var c in io.Columns)
            {
                if (c == IoColumn.Table) continue;
                if (spec.ContainsKey(c)) visibleCols.Add(c);
            }
            return BuildIoLikeGrid(lang, nfi, spec, visibleCols, io.Data, includeTotal ? io.Total : null);
        }

        private static FrameworkElement BuildGrandIoDiffGrid(IoGrandTotalDiff io, ParserLanguage lang, NumberFormatInfo nfi)
        {
            var spec = IoColumnHeaders.BuildSpec(lang);
            var visibleCols = new List<IoColumn>();
            foreach (var c in io.Columns)
            {
                if (c == IoColumn.Table) continue;
                if (spec.ContainsKey(c)) visibleCols.Add(c);
            }
            return BuildIoLikeGrid(lang, nfi, spec, visibleCols, io.Data, io.Total);
        }

        // Renders a 2D grid: header row, one row per IoRowDiff data, optional Total row pinned.
        // Columns: Table | Δ {metric} | %Δ {metric} for each visible metric.
        private static FrameworkElement BuildIoLikeGrid(
            ParserLanguage lang,
            NumberFormatInfo nfi,
            IReadOnlyDictionary<IoColumn, IoColumnHeaders.Spec> spec,
            List<IoColumn> visibleCols,
            List<IoRowDiff> data,
            IoRowDiff total)
        {
            // Column layout: 0 = Table, then 2 per metric (Δ, %Δ).
            int colCount = 1 + visibleCols.Count * 2;

            var grid = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            for (int c = 0; c < colCount; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            int rowIndex = 0;

            // Header row.
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddHeaderCell(grid, rowIndex, 0, lang.HeaderTable, HorizontalAlignment.Left);
            int col = 1;
            foreach (var io in visibleCols)
            {
                var s = spec[io];
                AddHeaderCell(grid, rowIndex, col++, "Δ " + s.Header, HorizontalAlignment.Right);
                AddHeaderCell(grid, rowIndex, col++, "%Δ " + s.Header, HorizontalAlignment.Right);
            }
            rowIndex++;

            // Data rows.
            foreach (var row in data)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                bool isFirstShaded = StatisticsParserOptionsBandingEnabled() && (rowIndex % 2 == 1);
                if (isFirstShaded)
                    AddRowShading(grid, rowIndex, colCount);

                var (displayName, fullName) = FormatTableName(row.TableName);
                AddCell(grid, rowIndex, 0, displayName, HorizontalAlignment.Left, ResolveRowForeground(row.Presence),
                    row.Presence == DiffPresence.OnlyInBase || row.Presence == DiffPresence.OnlyInNew ? FontStyles.Italic : FontStyles.Normal,
                    null, fullName);

                int dataCol = 1;
                foreach (var io in visibleCols)
                {
                    var s = spec[io];
                    var (deltaText, pctText, brush) = FormatMetricCell(row, io, s, nfi);
                    AddCell(grid, rowIndex, dataCol++, deltaText, HorizontalAlignment.Right, brush);
                    AddCell(grid, rowIndex, dataCol++, pctText, HorizontalAlignment.Right, brush);
                }
                rowIndex++;
            }

            // Total row (always BothMatched for grand totals; for per-statement totals also matched).
            if (total != null)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                AddCell(grid, rowIndex, 0, string.IsNullOrEmpty(total.TableName) ? lang.TotalLabel : total.TableName,
                    HorizontalAlignment.Left, null, FontStyles.Normal, FontWeights.Bold);
                int dataCol = 1;
                foreach (var io in visibleCols)
                {
                    var s = spec[io];
                    var (deltaText, pctText, brush) = FormatMetricCell(total, io, s, nfi);
                    AddCell(grid, rowIndex, dataCol++, deltaText, HorizontalAlignment.Right, brush, FontStyles.Normal, FontWeights.Bold);
                    AddCell(grid, rowIndex, dataCol++, pctText, HorizontalAlignment.Right, brush, FontStyles.Normal, FontWeights.Bold);
                }
            }

            return WrapInOuterFrame(grid);
        }

        // Mirrors the StatisticsViewBuilder.IoRowDisplay.FormatTableName branching so the diff
        // tab respects the Temp Table Names option byte-for-byte. The tooltip is null when the
        // display value already equals the raw name; otherwise it surfaces the original.
        private static (string display, string fullForTooltip) FormatTableName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return (raw, null);
            switch (StatisticsParserOptions.TempTableNames)
            {
                case TempTableNameMode.Shorten:
                    return (TableNameFormatter.FormatForDisplay(raw),
                            TableNameFormatter.IsTruncated(raw) ? raw : null);
                case TempTableNameMode.QueryName:
                    return (TableNameFormatter.StripGeneratedSuffix(raw),
                            TableNameFormatter.HasGeneratedSuffix(raw) ? raw : null);
                case TempTableNameMode.DoNotChange:
                default:
                    return (raw, null);
            }
        }

        // ---------- Time grid ----------

        private static FrameworkElement BuildTimeDiffGrid(List<TimeRowDiff> rows, ParserLanguage lang, NumberFormatInfo nfi, bool includeTotal)
        {
            int colCount = 5; // Section | Δ CPU | %Δ CPU | Δ Elapsed | %Δ Elapsed
            var grid = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            for (int c = 0; c < colCount; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            int rowIndex = 0;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            AddHeaderCell(grid, rowIndex, 0, "Section", HorizontalAlignment.Left);
            AddHeaderCell(grid, rowIndex, 1, "Δ " + lang.CpuLabel, HorizontalAlignment.Right);
            AddHeaderCell(grid, rowIndex, 2, "%Δ " + lang.CpuLabel, HorizontalAlignment.Right);
            AddHeaderCell(grid, rowIndex, 3, "Δ " + lang.ElapsedLabel, HorizontalAlignment.Right);
            AddHeaderCell(grid, rowIndex, 4, "%Δ " + lang.ElapsedLabel, HorizontalAlignment.Right);
            rowIndex++;

            int? cpuTotal = 0;
            int? elapsedTotal = 0;
            foreach (var t in rows)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                bool isFirstShaded = StatisticsParserOptionsBandingEnabled() && (rowIndex % 2 == 1);
                if (isFirstShaded)
                    AddRowShading(grid, rowIndex, colCount);

                var sectionLabel = t.RowType == RowType.CompileTime ? lang.CompileSectionLabel : lang.ExecutionSectionLabel;
                AddCell(grid, rowIndex, 0, sectionLabel, HorizontalAlignment.Left, null);

                var (deltaCpu, pctCpu, cpuBrush) = FormatSignedTimeSpanCell(t.DeltaCpuMs, t.PercentChangeCpuMs, true, t.Presence, nfi);
                AddCell(grid, rowIndex, 1, deltaCpu, HorizontalAlignment.Right, cpuBrush);
                AddCell(grid, rowIndex, 2, pctCpu, HorizontalAlignment.Right, cpuBrush);

                var (deltaEl, pctEl, elBrush) = FormatSignedTimeSpanCell(t.DeltaElapsedMs, t.PercentChangeElapsedMs, true, t.Presence, nfi);
                AddCell(grid, rowIndex, 3, deltaEl, HorizontalAlignment.Right, elBrush);
                AddCell(grid, rowIndex, 4, pctEl, HorizontalAlignment.Right, elBrush);

                cpuTotal = AddNullable(cpuTotal, t.DeltaCpuMs);
                elapsedTotal = AddNullable(elapsedTotal, t.DeltaElapsedMs);

                rowIndex++;
            }

            if (includeTotal)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                AddCell(grid, rowIndex, 0, lang.TotalLabel, HorizontalAlignment.Left, null, FontStyles.Normal, FontWeights.Bold);
                var cpuStr = cpuTotal.HasValue ? SignedTimeSpanFromMs(cpuTotal.Value) : "";
                var elapsedStr = elapsedTotal.HasValue ? SignedTimeSpanFromMs(elapsedTotal.Value) : "";
                AddCell(grid, rowIndex, 1, cpuStr, HorizontalAlignment.Right, ResolvePolarityBrushFromDelta(cpuTotal, true), FontStyles.Normal, FontWeights.Bold);
                AddCell(grid, rowIndex, 2, "", HorizontalAlignment.Right, null, FontStyles.Normal, FontWeights.Bold);
                AddCell(grid, rowIndex, 3, elapsedStr, HorizontalAlignment.Right, ResolvePolarityBrushFromDelta(elapsedTotal, true), FontStyles.Normal, FontWeights.Bold);
                AddCell(grid, rowIndex, 4, "", HorizontalAlignment.Right, null, FontStyles.Normal, FontWeights.Bold);
            }

            return WrapInOuterFrame(grid);
        }

        // ---------- formatting helpers ----------

        private static (string deltaText, string pctText, Brush brush) FormatMetricCell(
            IoRowDiff row, IoColumn col, IoColumnHeaders.Spec spec, NumberFormatInfo nfi)
        {
            // Reflect the row by IoColumn → property names. The naming follows IoRowDiff:
            // {Delta|PercentChange}{Suffix} where Suffix is taken from spec.PropertySuffix.
            var suffix = spec.PropertySuffix;
            var deltaProp = typeof(IoRowDiff).GetProperty("Delta" + suffix);
            var pctProp = typeof(IoRowDiff).GetProperty("PercentChange" + suffix);
            object deltaVal = deltaProp?.GetValue(row);
            object pctVal = pctProp?.GetValue(row);

            string deltaText = "";
            string pctText = "";
            if (deltaVal is int di) deltaText = SignedInt(di, nfi);
            else if (deltaVal is double dd) deltaText = SignedDouble(dd, nfi);

            if (pctVal is double pd) pctText = SignedPercent(pd, nfi);

            Brush brush = ResolvePolarityBrush(deltaVal, spec.LowerIsBetter, row.Presence);
            return (deltaText, pctText, brush);
        }

        private static (string deltaText, string pctText, Brush brush) FormatSignedIntCell(
            int? delta, double? pct, bool lowerIsBetter, DiffPresence presence, NumberFormatInfo nfi)
        {
            string deltaText = delta.HasValue ? SignedInt(delta.Value, nfi) : "";
            string pctText = pct.HasValue ? SignedPercent(pct.Value, nfi) : "";
            Brush brush = ResolvePolarityBrush(delta, lowerIsBetter, presence);
            return (deltaText, pctText, brush);
        }

        // Time-row cells render the delta as a duration (00:00:00.000) rather than raw
        // milliseconds, matching the single-result tabs' time formatting.
        private static (string deltaText, string pctText, Brush brush) FormatSignedTimeSpanCell(
            int? delta, double? pct, bool lowerIsBetter, DiffPresence presence, NumberFormatInfo nfi)
        {
            string deltaText = delta.HasValue ? SignedTimeSpanFromMs(delta.Value) : "";
            string pctText = pct.HasValue ? SignedPercent(pct.Value, nfi) : "";
            Brush brush = ResolvePolarityBrush(delta, lowerIsBetter, presence);
            return (deltaText, pctText, brush);
        }

        // Negative TimeSpans can't be formatted with the bare `hh\:mm\:ss\.fff` mask, so format
        // the absolute value via TimeFormatter and prepend our own sign. Zero gets no sign so
        // it visually reads as "no change".
        private static string SignedTimeSpanFromMs(int ms)
        {
            var abs = Math.Abs(ms);
            var formatted = TimeFormatter.FormatMs(abs);
            if (ms > 0) return "+" + formatted;
            if (ms < 0) return "-" + formatted;
            return formatted;
        }

        private static int? AddNullable(int? a, int? b)
        {
            if (a == null || b == null) return null;
            return a.Value + b.Value;
        }

        private static string SignedInt(int value, NumberFormatInfo nfi)
        {
            var s = value.ToString("N0", nfi);
            return value > 0 ? "+" + s : s;
        }

        private static string SignedDouble(double value, NumberFormatInfo nfi)
        {
            var s = value.ToString("N3", nfi);
            return value > 0 ? "+" + s : s;
        }

        private static string SignedPercent(double value, NumberFormatInfo nfi)
        {
            var s = value.ToString("F2", nfi) + "%";
            return value > 0 ? "+" + s : s;
        }

        private static Brush ResolvePolarityBrush(object delta, bool lowerIsBetter, DiffPresence presence)
        {
            if (presence == DiffPresence.OnlyInNew) return ResolveNewBrush();
            if (presence == DiffPresence.OnlyInBase) return ResolveGrayBrush();
            double? d = null;
            if (delta is int i) d = i;
            else if (delta is double dd) d = dd;
            return ResolvePolarityBrushFromDelta(d, lowerIsBetter);
        }

        private static Brush ResolvePolarityBrushFromDelta(double? delta, bool lowerIsBetter)
        {
            if (!delta.HasValue || delta.Value == 0) return null;
            bool dark = GridStyles.IsDarkTheme();
            if (lowerIsBetter)
                return delta.Value < 0 ? (dark ? BetterDark : BetterLight) : (dark ? WorseDark : WorseLight);
            return delta.Value > 0 ? (dark ? BetterDark : BetterLight) : (dark ? WorseDark : WorseLight);
        }

        private static Brush ResolvePolarityBrushFromDelta(int? delta, bool lowerIsBetter)
            => ResolvePolarityBrushFromDelta(delta.HasValue ? (double?)delta.Value : null, lowerIsBetter);

        private static Brush ResolveRowForeground(DiffPresence presence)
        {
            switch (presence)
            {
                case DiffPresence.OnlyInBase: return ResolveGrayBrush();
                case DiffPresence.OnlyInNew: return ResolveNewBrush();
                default: return null;
            }
        }

        private static Brush ResolveNewBrush()
            => GridStyles.IsDarkTheme() ? NewDark : NewLight;

        private static Brush ResolveGrayBrush()
            => (Brush)Application.Current.TryFindResource(EnvironmentColors.SystemGrayTextBrushKey)
                ?? SystemColors.GrayTextBrush;

        // ---------- grid cell primitives ----------

        // Wraps the inner grid in a Border drawing the top + left edges of the grid frame
        // (mirroring DataGrid's BorderThickness="1,1,0,0"). The right + bottom edges are
        // covered by individual cell borders.
        private static FrameworkElement WrapInOuterFrame(FrameworkElement grid)
        {
            var border = new Border
            {
                BorderThickness = new Thickness(1, 1, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 8),
                Child = grid,
            };
            border.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.PanelBorderBrushKey);
            return border;
        }

        // Header cells: themed background + bottom/right separator borders, no bold (mirrors
        // the implicit DataGridColumnHeader style on the Base/Current controls — which leaves
        // FontWeight at the inherited default).
        private static void AddHeaderCell(Grid grid, int row, int col, string text, HorizontalAlignment alignment)
        {
            var tb = new TextBlock
            {
                Text = text,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = alignment == HorizontalAlignment.Right ? TextAlignment.Right : TextAlignment.Left,
            };
            tb.SetResourceReference(TextBlock.ForegroundProperty, HeaderColors.DefaultTextBrushKey);
            var border = new Border
            {
                BorderThickness = new Thickness(0, 0, 1, 1),
                Padding = new Thickness(6, 4, 6, 4),
                Child = tb,
            };
            border.SetResourceReference(Border.BackgroundProperty, HeaderColors.DefaultBrushKey);
            border.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.PanelBorderBrushKey);
            Grid.SetRow(border, row);
            Grid.SetColumn(border, col);
            grid.Children.Add(border);
        }

        // Data cells: bottom/right separator borders, transparent background so row banding
        // shines through. Padding is on the Border (not the TextBlock) so the cell box —
        // including padding — is fully bounded by separator lines.
        private static void AddCell(Grid grid, int row, int col, string text, HorizontalAlignment alignment,
            Brush foreground, FontStyle? fontStyle = null, FontWeight? fontWeight = null, string tooltip = null)
        {
            var tb = new TextBlock
            {
                Text = text ?? "",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = alignment == HorizontalAlignment.Right ? TextAlignment.Right : TextAlignment.Left,
            };
            if (foreground != null) tb.Foreground = foreground;
            if (fontStyle.HasValue) tb.FontStyle = fontStyle.Value;
            if (fontWeight.HasValue) tb.FontWeight = fontWeight.Value;
            // Null tooltip suppresses the popup in WPF; only set when truncation actually
            // hid information.
            if (!string.IsNullOrEmpty(tooltip)) tb.ToolTip = tooltip;
            var border = new Border
            {
                BorderThickness = new Thickness(0, 0, 1, 1),
                Padding = new Thickness(6, 2, 6, 2),
                Child = tb,
            };
            border.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.PanelBorderBrushKey);
            Grid.SetRow(border, row);
            Grid.SetColumn(border, col);
            grid.Children.Add(border);
        }

        // Banding strip behind a row: a single Rectangle spanning all columns of the row.
        // Added before per-cell Borders so cell borders draw on top; cell Borders have no
        // Background, so the rectangle bleeds through.
        private static void AddRowShading(Grid grid, int row, int columnSpan)
        {
            var bg = new System.Windows.Shapes.Rectangle();
            if (GridStyles.IsDarkTheme())
                bg.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, EnvironmentColors.InactiveBorderBrushKey);
            else
                bg.Fill = new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE8));
            Grid.SetRow(bg, row);
            Grid.SetColumn(bg, 0);
            Grid.SetColumnSpan(bg, columnSpan);
            grid.Children.Add(bg);
        }

        // ---------- introspection helpers ----------

        private static bool IsEmpty(ComparisonResult diff)
        {
            if (diff.Statements.Count > 0) return false;
            if (diff.IoGrandTotalDiff.Data.Count > 0) return false;
            if (diff.CompileGrandTotal.BaseCpuMs.GetValueOrDefault() != 0 ||
                diff.CompileGrandTotal.NewCpuMs.GetValueOrDefault() != 0 ||
                diff.ExecutionGrandTotal.BaseCpuMs.GetValueOrDefault() != 0 ||
                diff.ExecutionGrandTotal.NewCpuMs.GetValueOrDefault() != 0) return false;
            if (diff.RowsAffectedGrandTotal.BaseCount.HasValue || diff.RowsAffectedGrandTotal.NewCount.HasValue) return false;
            return true;
        }

        // Best-effort count of base / new IoGroups to surface in the misalignment notice.
        // The grand-total diff already merged both sides, so we report the union size as a
        // weak hint when StatementsAligned is false.
        private static int CountIoTotalsAsAlignmentHint(ComparisonResult diff, bool fromBase)
        {
            int count = 0;
            foreach (var row in diff.IoGrandTotalDiff.Data)
            {
                if (fromBase && (row.Presence == DiffPresence.BothMatched || row.Presence == DiffPresence.OnlyInBase))
                    count++;
                else if (!fromBase && (row.Presence == DiffPresence.BothMatched || row.Presence == DiffPresence.OnlyInNew))
                    count++;
            }
            return count;
        }

        // Wrapped so the banding-on switch can be evaluated without dragging the Options namespace
        // into every cell builder call site.
        private static bool StatisticsParserOptionsBandingEnabled()
            => StatisticsParser.Vsix.Options.StatisticsParserOptions.BandedRows;
    }
}
