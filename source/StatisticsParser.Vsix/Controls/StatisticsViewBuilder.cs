using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using StatisticsParser.Core.Formatting;
using StatisticsParser.Core.Models;
using StatisticsParser.Core.Parsing;
using StatisticsParser.Vsix.Options;

namespace StatisticsParser.Vsix.Controls
{
    // Builds the WPF surface for a single ParseResult: per-statement IO + Time DataGrids,
    // grand totals, error/info/completion lines. All styling routes through theme keys defined
    // in StatisticsParserControl.xaml resources. Column headers, section labels and number
    // formatting follow the ParserLanguage the input was parsed in (ParseResult.Language).
    internal static class StatisticsViewBuilder
    {
        // Header text + IoRowDisplay property path + optional sort path (for the percent column,
        // we display a formatted string but want to sort by the underlying double). Headers come
        // from the parsed language; the property/sort paths are language-independent.
        private static IReadOnlyDictionary<IoColumn, (string Header, string Path, string SortPath)> BuildColumnSpec(ParserLanguage lang)
            => new Dictionary<IoColumn, (string, string, string)>
            {
                { IoColumn.Scan,                   (lang.HeaderScan,                   nameof(IoRowDisplay.Scan),                   null) },
                { IoColumn.Logical,                (lang.HeaderLogical,                nameof(IoRowDisplay.Logical),                null) },
                { IoColumn.Physical,               (lang.HeaderPhysical,               nameof(IoRowDisplay.Physical),               null) },
                { IoColumn.PageServer,             (lang.HeaderPageServer,             nameof(IoRowDisplay.PageServer),             null) },
                { IoColumn.ReadAhead,              (lang.HeaderReadAhead,              nameof(IoRowDisplay.ReadAhead),              null) },
                { IoColumn.PageServerReadAhead,    (lang.HeaderPageServerReadAhead,    nameof(IoRowDisplay.PageServerReadAhead),    null) },
                { IoColumn.LobLogical,             (lang.HeaderLobLogical,             nameof(IoRowDisplay.LobLogical),             null) },
                { IoColumn.LobPhysical,            (lang.HeaderLobPhysical,            nameof(IoRowDisplay.LobPhysical),            null) },
                { IoColumn.LobPageServer,          (lang.HeaderLobPageServer,          nameof(IoRowDisplay.LobPageServer),          null) },
                { IoColumn.LobReadAhead,           (lang.HeaderLobReadAhead,           nameof(IoRowDisplay.LobReadAhead),           null) },
                { IoColumn.LobPageServerReadAhead, (lang.HeaderLobPageServerReadAhead, nameof(IoRowDisplay.LobPageServerReadAhead), null) },
                { IoColumn.SegmentReads,           (lang.HeaderSegmentReads,           nameof(IoRowDisplay.SegmentReads),           null) },
                { IoColumn.SegmentSkipped,         (lang.HeaderSegmentSkipped,         nameof(IoRowDisplay.SegmentSkipped),         null) },
                { IoColumn.PercentRead,            (lang.HeaderPercentRead,            nameof(IoRowDisplay.PercentReadFormatted),   nameof(IoRowDisplay.PercentRead)) },
            };

        // Builds a NumberFormatInfo whose grouping/decimal separators follow the parsed language
        // (English "1,234.5" vs. Spanish/Italian "1.234,5"). Cloned from the invariant culture so
        // group sizes and other fields are stable regardless of the SSMS UI locale.
        private static NumberFormatInfo NumberFormatFor(ParserLanguage lang)
        {
            var nfi = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
            nfi.NumberGroupSeparator = lang.NumberFormat.ThousandSeparator;
            nfi.NumberDecimalSeparator = lang.NumberFormat.DecimalSeparator;
            return nfi;
        }

        private static string FormatPercent(double value, NumberFormatInfo nfi)
            => value.ToString("F3", nfi) + "%";

        public static FrameworkElement BuildEmptyState()
        {
            return new TextBox
            {
                Text = "No statistics output found in Messages tab.",
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24),
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
            };
        }

#if DEBUG
        // Debug-only banner: surfaces assembly version + on-disk build timestamp so the developer
        // can tell at a glance whether the running SSMS is loading the latest reinstalled VSIX.
        public static FrameworkElement BuildDebugVersionLine()
        {
            var asm = typeof(StatisticsViewBuilder).Assembly;
            var version = asm.GetName().Version;
            string built;
            try
            {
                built = System.IO.File.GetLastWriteTime(asm.Location).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
            }
            catch
            {
                built = "unknown";
            }
            return new TextBox
            {
                Text = "DEBUG · v" + version + " · built " + built,
                Opacity = 0.6,
                FontStyle = FontStyles.Italic,
                Margin = new Thickness(0, 8, 0, 0),
            };
        }
#endif

        public static FrameworkElement BuildSectionLabel(string text)
        {
            return new TextBox
            {
                Text = text,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 12, 0, 4),
            };
        }

        public static FrameworkElement BuildRowsAffected(RowsAffectedRow row, ParserLanguage lang)
        {
            var text = row.Count.ToString("N0", NumberFormatFor(lang));
            if (!string.IsNullOrEmpty(row.Label))
                text += " " + row.Label;
            return new TextBox
            {
                // Suffix is taken verbatim from the message ("rows affected",
                // "filas afectadas", …) so it matches the actual SQL Server output.
                Text = text,
                // Bold rather than SemiBold: in Segoe UI at this size the SemiBold comma renders
                // with a stubby tail that reads as truncated next to the Bold comma in Total rows.
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 8, 0, 4),
            };
        }

        public static FrameworkElement BuildSummaryNotice()
        {
            return new TextBox
            {
                Text = TextReportBuilder.SummaryNoticeText,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 8),
            };
        }

        public static FrameworkElement BuildError(string text)
        {
            var tb = new TextBox
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 4, 0, 4),
            };
            // Bind Foreground to the VS error brush so theme switches are picked up live.
            tb.SetResourceReference(TextBox.ForegroundProperty, EnvironmentColors.ToolWindowValidationErrorTextBrushKey);
            return tb;
        }

        public static FrameworkElement BuildInfo(string text)
        {
            return new TextBox
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2),
            };
        }

        public static FrameworkElement BuildCompletion(CompletionTimeRow row)
        {
            // Locale-aware date with the time kept at tick precision (HH:mm:ss.fffffff) plus the
            // UTC offset. Example en-US: "5/27/2025 10:32:37.8122685 -04:00". The date itself
            // follows the SSMS UI locale (CurrentCulture); the leading label is echoed verbatim
            // from the message, so it is in whatever language SSMS emitted it.
            var dt = StatisticsParserOptions.ConvertCompletionTimeToLocalTime
                ? row.Timestamp.ToLocalTime()
                : row.Timestamp;
            var pattern = CultureInfo.CurrentCulture.DateTimeFormat.ShortDatePattern + " HH:mm:ss.fffffff zzz";
            var formatted = dt.ToString(pattern, CultureInfo.CurrentCulture);
            var label = string.IsNullOrEmpty(row.Label) ? "Completion time: " : row.Label;
            return new TextBox
            {
                Text = label + formatted,
                Margin = new Thickness(0, 4, 0, 4),
            };
        }

        public static FrameworkElement BuildIoSection(IoGroup g, ParserLanguage lang)
        {
            var nfi = NumberFormatFor(lang);
            var displayRows = g.Data
                .Select((r, i) => IoRowDisplay.FromRow(r, i + 1, nfi))
                .ToList();
            var totalRow = IoRowDisplay.FromTotal(g.Total, nfi, lang);
            // Per FUNCTIONAL.md, the Total row's RowNum cell and PercentRead cell are blank.
            totalRow.RowNumDisplay = string.Empty;
            totalRow.PercentReadFormatted = string.Empty;

            return BuildIoTable(g.Columns, displayRows, totalRow, includeRowNum: true, lang);
        }

        public static FrameworkElement BuildGrandIoSection(IoGrandTotal grand, ParserLanguage lang)
        {
            var nfi = NumberFormatFor(lang);
            var displayRows = grand.Data
                .Select(r => IoRowDisplay.FromTotal(r, nfi, lang))
                .ToList();
            var totalRow = IoRowDisplay.FromTotal(grand.Total, nfi, lang);
            totalRow.PercentReadFormatted = string.Empty;

            return BuildIoTable(grand.Columns, displayRows, totalRow, includeRowNum: false, lang);
        }

        private static FrameworkElement BuildIoTable(
            IList<IoColumn> columns,
            IList<IoRowDisplay> dataRows,
            IoRowDisplay totalRow,
            bool includeRowNum,
            ParserLanguage lang)
        {
            var columnSpec = BuildColumnSpec(lang);
            var intConverter = new IntegerThousandsConverter(NumberFormatFor(lang));

            var dataGrid = new DataGrid
            {
                CanUserSortColumns = true,
                CanUserResizeColumns = true,
                ItemsSource = dataRows,
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AddIoColumns(dataGrid, columns, includeRowNum, hideRowNumHeader: false, lang, columnSpec, intConverter);
            ApplyRowBanding(dataGrid);

            var totalGrid = new DataGrid
            {
                HeadersVisibility = DataGridHeadersVisibility.None,
                CanUserSortColumns = false,
                CanUserResizeColumns = false,
                ItemsSource = new[] { totalRow },
                Margin = new Thickness(0, 0, 0, 8),
                BorderThickness = new Thickness(1, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                FontWeight = FontWeights.Bold,
            };
            AddIoColumns(totalGrid, columns, includeRowNum, hideRowNumHeader: true, lang, columnSpec, intConverter);
            // No banding on the Total grid — its single row stays the plain tool-window background.

            SyncColumnWidths(dataGrid, totalGrid);

            var panel = new StackPanel { Orientation = Orientation.Vertical };
            panel.Children.Add(dataGrid);
            panel.Children.Add(totalGrid);
            return panel;
        }

        private static void AddIoColumns(
            DataGrid grid,
            IList<IoColumn> columns,
            bool includeRowNum,
            bool hideRowNumHeader,
            ParserLanguage lang,
            IReadOnlyDictionary<IoColumn, (string Header, string Path, string SortPath)> columnSpec,
            IntegerThousandsConverter intConverter)
        {
            if (includeRowNum)
            {
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = hideRowNumHeader ? string.Empty : lang.HeaderRowNum,
                    Binding = new Binding(nameof(IoRowDisplay.RowNumDisplay)),
                    SortMemberPath = nameof(IoRowDisplay.RowNum),
                    ElementStyle = RightAlignedTextStyle,
                    HeaderStyle = RightAlignedHeaderStyle,
                });
            }

            grid.Columns.Add(new DataGridTextColumn
            {
                Header = lang.HeaderTable,
                Binding = new Binding(nameof(IoRowDisplay.TableName)),
                SortMemberPath = nameof(IoRowDisplay.TableName),
                ElementStyle = TableNameElementStyle,
            });

            // Render columns in the order the parser supplied (excluding Table — we always add it
            // ourselves above — and PercentRead, which sits at the right end).
            foreach (var col in columns)
            {
                if (col == IoColumn.Table || col == IoColumn.PercentRead) continue;
                if (!columnSpec.TryGetValue(col, out var spec)) continue;
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = spec.Header,
                    Binding = new Binding(spec.Path) { Converter = intConverter },
                    ElementStyle = RightAlignedTextStyle,
                    HeaderStyle = RightAlignedHeaderStyle,
                });
            }
            if (columns.Contains(IoColumn.PercentRead))
            {
                var spec = columnSpec[IoColumn.PercentRead];
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = spec.Header,
                    Binding = new Binding(spec.Path),
                    SortMemberPath = spec.SortPath,
                    ElementStyle = RightAlignedTextStyle,
                    HeaderStyle = RightAlignedHeaderStyle,
                });
            }
        }

        private static readonly Style RightAlignedTextStyle = CreateRightAlignedTextStyle();
        private static readonly Style RightAlignedHeaderStyle = CreateRightAlignedHeaderStyle();
        private static readonly Style TableNameElementStyle = CreateTableNameElementStyle();

        private static Style CreateRightAlignedTextStyle()
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Right));
            return style;
        }

        // Per-cell tooltip for the Table column. Bound to IoRowDisplay.TableNameFull, which is
        // null for any row whose displayed name was not truncated (non-temp tables, or temp tables
        // with no 7+ underscore run). A null ToolTip suppresses the popup in WPF, so non-temp
        // cells get no hover behaviour.
        private static Style CreateTableNameElementStyle()
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(
                TextBlock.ToolTipProperty,
                new Binding(nameof(IoRowDisplay.TableNameFull))));
            return style;
        }

        // HorizontalContentAlignment=Stretch lets the templated TextBlock fill the header cell
        // width so per-line TextAlignment=Right anchors each line to the right edge — needed
        // for multi-line headers like "Page Server\nRead-Ahead Reads".
        //
        // Setting an explicit HeaderStyle on a DataGridTextColumn replaces the implicit
        // DataGridColumnHeader style from StatisticsParserControl.xaml entirely (WPF does not
        // merge implicit + explicit styles), so the themed Background/Foreground/border setters
        // must be duplicated here as DynamicResource references — otherwise these headers do not
        // repaint on theme switch and stay default-white in dark themes.
        private static Style CreateRightAlignedHeaderStyle()
        {
            var style = new Style(typeof(DataGridColumnHeader));
            style.Setters.Add(new Setter(Control.BackgroundProperty,
                new DynamicResourceExtension(HeaderColors.DefaultBrushKey)));
            style.Setters.Add(new Setter(Control.ForegroundProperty,
                new DynamicResourceExtension(HeaderColors.DefaultTextBrushKey)));
            style.Setters.Add(new Setter(Control.BorderBrushProperty,
                new DynamicResourceExtension(EnvironmentColors.PanelBorderBrushKey)));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 4, 6, 4)));
            style.Setters.Add(new Setter(DataGridColumnHeader.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            var template = new DataTemplate();
            var tb = new FrameworkElementFactory(typeof(TextBlock));
            tb.SetBinding(TextBlock.TextProperty, new Binding());
            tb.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
            template.VisualTree = tb;
            style.Setters.Add(new Setter(DataGridColumnHeader.ContentTemplateProperty, template));
            return style;
        }

        // Reconciles total-row column widths to the data-grid's after both have measured. Runs
        // until at least one frame produced positive ActualWidths, then unhooks. LayoutUpdated
        // fires per frame; the unhook keeps it from running indefinitely.
        private static void SyncColumnWidths(DataGrid source, DataGrid target)
        {
            EventHandler handler = null;
            handler = (s, e) =>
            {
                bool any = false;
                int n = Math.Min(source.Columns.Count, target.Columns.Count);
                for (int i = 0; i < n; i++)
                {
                    double w = Math.Max(source.Columns[i].ActualWidth, target.Columns[i].ActualWidth);
                    if (w > 0)
                    {
                        var len = new DataGridLength(w);
                        source.Columns[i].Width = len;
                        target.Columns[i].Width = len;
                        any = true;
                    }
                }
                if (any)
                {
                    source.LayoutUpdated -= handler;
                }
            };
            source.LayoutUpdated += handler;
        }

        public static FrameworkElement BuildTimeSection(IList<TimeRow> rows, ParserLanguage lang)
        {
            var displayRows = rows
                .Select(r => new TimeRowDisplay
                {
                    Label = r.RowType == RowType.CompileTime ? lang.CompileSectionLabel : lang.ExecutionSectionLabel,
                    Cpu = TimeFormatter.FormatMs(r.CpuMs),
                    Elapsed = TimeFormatter.FormatMs(r.ElapsedMs),
                })
                .ToList();
            return BuildTimeGrid(displayRows, lang);
        }

        public static FrameworkElement BuildGrandTimeSection(TimeTotal compile, TimeTotal execution, ParserLanguage lang)
        {
            var dataRows = new List<TimeRowDisplay>
            {
                new TimeRowDisplay
                {
                    Label = lang.CompileSectionLabel,
                    Cpu = TimeFormatter.FormatMs(compile.CpuMs),
                    Elapsed = TimeFormatter.FormatMs(compile.ElapsedMs),
                },
                new TimeRowDisplay
                {
                    Label = lang.ExecutionSectionLabel,
                    Cpu = TimeFormatter.FormatMs(execution.CpuMs),
                    Elapsed = TimeFormatter.FormatMs(execution.ElapsedMs),
                },
            };
            var totalRow = new TimeRowDisplay
            {
                Label = lang.TotalLabel,
                Cpu = TimeFormatter.FormatMs(compile.CpuMs + execution.CpuMs),
                Elapsed = TimeFormatter.FormatMs(compile.ElapsedMs + execution.ElapsedMs),
            };

            var dataGrid = new DataGrid
            {
                CanUserSortColumns = false,
                CanUserResizeColumns = true,
                ItemsSource = dataRows,
                Margin = new Thickness(0, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AddTimeColumns(dataGrid, lang);
            ApplyRowBanding(dataGrid);

            var totalGrid = new DataGrid
            {
                HeadersVisibility = DataGridHeadersVisibility.None,
                CanUserSortColumns = false,
                CanUserResizeColumns = false,
                ItemsSource = new[] { totalRow },
                Margin = new Thickness(0, 0, 0, 8),
                BorderThickness = new Thickness(1, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                FontWeight = FontWeights.Bold,
            };
            AddTimeColumns(totalGrid, lang);
            // No banding on the Total grid — its single row stays the plain tool-window background.

            SyncColumnWidths(dataGrid, totalGrid);

            var panel = new StackPanel { Orientation = Orientation.Vertical };
            panel.Children.Add(dataGrid);
            panel.Children.Add(totalGrid);
            return panel;
        }

        private static FrameworkElement BuildTimeGrid(IList<TimeRowDisplay> rows, ParserLanguage lang)
        {
            var grid = new DataGrid
            {
                CanUserSortColumns = false,
                CanUserResizeColumns = true,
                ItemsSource = rows,
                Margin = new Thickness(0, 4, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AddTimeColumns(grid, lang);
            ApplyRowBanding(grid);
            return grid;
        }

        // Light-theme band: a fixed soft grey. Dark themes use the theme brush instead (below).
        private static readonly Brush LightThemeBandBrush = CreateLightThemeBandBrush();

        private static Brush CreateLightThemeBandBrush()
        {
            var brush = new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE8));
            brush.Freeze();
            return brush;
        }

        // Zebra striping with the first row shaded. RowBackground covers alternation index 0
        // (1st, 3rd, ... rows); AlternatingRowBackground (index 1) keeps the implicit DataGrid
        // style's tool-window background. On dark themes the band is bound to the theme-aware
        // InactiveBorderBrushKey (a dark grey that repaints on a live theme switch); on light
        // themes it is a fixed soft grey (#E4E4E8). Not applied to the single-row Total grids —
        // those stay the plain tool-window background. When banding is off the grid keeps the
        // implicit-style default (RowBackground == AlternatingRowBackground == uniform background).
        private static void ApplyRowBanding(DataGrid grid)
        {
            if (!StatisticsParserOptions.BandedRows) return;
            grid.AlternationCount = 2;
            if (IsDarkTheme())
            {
                grid.SetResourceReference(
                    DataGrid.RowBackgroundProperty,
                    EnvironmentColors.InactiveBorderBrushKey);
            }
            else
            {
                grid.RowBackground = LightThemeBandBrush;
            }
        }

        // Light vs dark detection from the luminance of the themed tool-window text color:
        // bright text => dark theme. Defaults to light (false) when the color cannot be read.
        private static bool IsDarkTheme()
        {
            try
            {
                var c = VSColorTheme.GetThemedColor(EnvironmentColors.ToolWindowTextColorKey);
                double luminance = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
                return luminance > 0.5;
            }
            catch
            {
                return false;
            }
        }

        private static void AddTimeColumns(DataGrid grid, ParserLanguage lang)
        {
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = string.Empty,
                Binding = new Binding(nameof(TimeRowDisplay.Label)),
            });
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = lang.CpuLabel,
                Binding = new Binding(nameof(TimeRowDisplay.Cpu)),
            });
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = lang.ElapsedLabel,
                Binding = new Binding(nameof(TimeRowDisplay.Elapsed)),
            });
        }

        // Public so XAML data binding can resolve property names. Mutable POCOs by intent — they
        // are rebuilt on every Render() call.
        public sealed class IoRowDisplay
        {
            public int? RowNum { get; set; }
            public string RowNumDisplay { get; set; }
            public string TableName { get; set; }
            // Full original name used as the Table-cell tooltip when TableName was truncated by
            // TableNameFormatter; null otherwise (null suppresses the WPF tooltip).
            public string TableNameFull { get; set; }
            public int Scan { get; set; }
            public int Logical { get; set; }
            public int Physical { get; set; }
            public int PageServer { get; set; }
            public int ReadAhead { get; set; }
            public int PageServerReadAhead { get; set; }
            public int LobLogical { get; set; }
            public int LobPhysical { get; set; }
            public int LobPageServer { get; set; }
            public int LobReadAhead { get; set; }
            public int LobPageServerReadAhead { get; set; }
            public int SegmentReads { get; set; }
            public int SegmentSkipped { get; set; }
            public double PercentRead { get; set; }
            public string PercentReadFormatted { get; set; }

            // Display name + tooltip-or-null for the Table cell, branching on the user's
            // TempTableNames option. The tooltip is suppressed (null) when the display value
            // already equals the raw name; otherwise it surfaces the original so users can
            // distinguish two distinct temps that collapse to the same display string.
            private static (string display, string fullForTooltip) FormatTableName(string raw)
            {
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

            public static IoRowDisplay FromRow(IoRow r, int rowNum, NumberFormatInfo nfi)
            {
                var (display, full) = FormatTableName(r.TableName);
                return new IoRowDisplay
                {
                    RowNum = rowNum,
                    RowNumDisplay = rowNum.ToString("N0", nfi),
                    TableName = display,
                    TableNameFull = full,
                    Scan = r.Scan,
                    Logical = r.Logical,
                    Physical = r.Physical,
                    PageServer = r.PageServer,
                    ReadAhead = r.ReadAhead,
                    PageServerReadAhead = r.PageServerReadAhead,
                    LobLogical = r.LobLogical,
                    LobPhysical = r.LobPhysical,
                    LobPageServer = r.LobPageServer,
                    LobReadAhead = r.LobReadAhead,
                    LobPageServerReadAhead = r.LobPageServerReadAhead,
                    SegmentReads = r.SegmentReads,
                    SegmentSkipped = r.SegmentSkipped,
                    PercentRead = r.PercentRead,
                    PercentReadFormatted = FormatPercent(r.PercentRead, nfi),
                };
            }

            public static IoRowDisplay FromTotal(IoGroupTotal t, NumberFormatInfo nfi, ParserLanguage lang)
            {
                var rawName = string.IsNullOrEmpty(t.TableName) ? lang.TotalLabel : t.TableName;
                var (display, full) = FormatTableName(rawName);
                return new IoRowDisplay
                {
                    RowNum = null,
                    RowNumDisplay = string.Empty,
                    TableName = display,
                    TableNameFull = full,
                    Scan = t.Scan,
                    Logical = t.Logical,
                    Physical = t.Physical,
                    PageServer = t.PageServer,
                    ReadAhead = t.ReadAhead,
                    PageServerReadAhead = t.PageServerReadAhead,
                    LobLogical = t.LobLogical,
                    LobPhysical = t.LobPhysical,
                    LobPageServer = t.LobPageServer,
                    LobReadAhead = t.LobReadAhead,
                    LobPageServerReadAhead = t.LobPageServerReadAhead,
                    SegmentReads = t.SegmentReads,
                    SegmentSkipped = t.SegmentSkipped,
                    PercentRead = t.PercentRead,
                    PercentReadFormatted = FormatPercent(t.PercentRead, nfi),
                };
            }
        }

        public sealed class TimeRowDisplay
        {
            public string Label { get; set; }
            public string Cpu { get; set; }
            public string Elapsed { get; set; }
        }

        // WPF Binding.StringFormat resolves against ConverterCulture, which falls back to en-US
        // when unset — not the parsed language. This converter formats with the NumberFormatInfo
        // of the language the input was parsed in (English "1,234" vs. Spanish/Italian "1.234").
        private sealed class IntegerThousandsConverter : IValueConverter
        {
            private readonly NumberFormatInfo _nfi;

            public IntegerThousandsConverter(NumberFormatInfo nfi) => _nfi = nfi;

            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
                => value is int i ? i.ToString("N0", _nfi) : value?.ToString();

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
                => throw new NotSupportedException();
        }
    }
}
