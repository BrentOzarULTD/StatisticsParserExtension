using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;
using StatisticsParser.Vsix.Options;

namespace StatisticsParser.Vsix.Controls
{
    // Theme-aware grid styles + helpers shared by StatisticsParserControl and StatisticsDiffControl.
    // Lifted from StatisticsViewBuilder so both controls can route through one definition. Behavior
    // is unchanged from the prior inline copies — same brushes, same banding rule, same column-width
    // sync handshake.
    internal static class GridStyles
    {
        public static readonly Style RightAlignedTextStyle = CreateRightAlignedTextStyle();
        public static readonly Style RightAlignedHeaderStyle = CreateRightAlignedHeaderStyle();
        public static readonly Style TableNameElementStyle = CreateTableNameElementStyle();

        private static readonly Brush LightThemeBandBrush = CreateLightThemeBandBrush();

        private static Brush CreateLightThemeBandBrush()
        {
            var brush = new SolidColorBrush(Color.FromRgb(0xE4, 0xE4, 0xE8));
            brush.Freeze();
            return brush;
        }

        // Zebra striping with the first row shaded. RowBackground covers index 0; the implicit
        // DataGrid style leaves AlternatingRowBackground at the tool-window background. Dark
        // themes bind to InactiveBorderBrushKey (live theme-switch friendly); light themes use
        // the fixed soft grey. No-op when banding is off.
        public static void ApplyRowBanding(DataGrid grid)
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
        public static bool IsDarkTheme()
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

        // Reconciles total-row column widths to the data-grid's after both have measured. Runs
        // until at least one frame produced positive ActualWidths, then unhooks. LayoutUpdated
        // fires per frame; the unhook keeps it from running indefinitely.
        public static void SyncColumnWidths(DataGrid source, DataGrid target)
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

        private static Style CreateRightAlignedTextStyle()
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Right));
            return style;
        }

        // Per-cell tooltip for the Table column. Bound to the row's `TableNameFull` property
        // (null when the displayed name was not truncated). A null ToolTip suppresses the popup.
        private static Style CreateTableNameElementStyle()
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(
                TextBlock.ToolTipProperty,
                new Binding("TableNameFull")));
            return style;
        }

        // HorizontalContentAlignment=Stretch lets the templated TextBlock fill the header cell
        // width so per-line TextAlignment=Right anchors each line to the right edge — needed
        // for multi-line headers like "Page Server\nRead-Ahead Reads".
        //
        // Setting an explicit HeaderStyle on a DataGridTextColumn replaces the implicit
        // DataGridColumnHeader style from the host control's XAML resources entirely (WPF does
        // not merge implicit + explicit styles), so the themed Background/Foreground/border
        // setters must be duplicated here as DynamicResource references — otherwise these
        // headers do not repaint on theme switch and stay default-white in dark themes.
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
    }
}
