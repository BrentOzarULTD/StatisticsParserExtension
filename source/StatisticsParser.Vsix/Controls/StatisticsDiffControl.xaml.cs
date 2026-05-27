using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Utilities.UnifiedSettings;
using StatisticsParser.Core.Comparison;
using StatisticsParser.Core.Formatting;
using StatisticsParser.Vsix.Options;

namespace StatisticsParser.Vsix.Controls
{
    public partial class StatisticsDiffControl : UserControl
    {
        // Same Tools > Options page-id pattern as StatisticsParserControl — see the comment there.
        private const string StatisticsParserOptionsPageId = "statisticsParser";

        public static readonly RoutedUICommand CopyAllDiffCommand = new RoutedUICommand(
            text: "Copy All", name: nameof(CopyAllDiffCommand), ownerType: typeof(StatisticsDiffControl));
        public static readonly RoutedUICommand ShowAboutCommand = new RoutedUICommand(
            text: "About Statistics Parser", name: nameof(ShowAboutCommand), ownerType: typeof(StatisticsDiffControl));
        public static readonly RoutedUICommand ShowOptionsCommand = new RoutedUICommand(
            text: "Options", name: nameof(ShowOptionsCommand), ownerType: typeof(StatisticsDiffControl));
        public static readonly RoutedUICommand ClearStatisticsBaseCommand = new RoutedUICommand(
            text: "Clear Statistics Base", name: nameof(ClearStatisticsBaseCommand), ownerType: typeof(StatisticsDiffControl));

        // Wired up by the owning TabPageSupervisor when this control is created. Set Statistics
        // Base is intentionally not exposed on the diff tab — the Base / Current tabs are the
        // entry points for promoting a snapshot; the diff tab only carries Clear.
        public Func<bool> CanClearBase { get; set; }
        public Action ClearBaseAction { get; set; }

        private ComparisonResult _lastDiff;
        private IDisposable _settingsSubscription;

        public StatisticsDiffControl()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            VSColorTheme.ThemeChanged -= OnThemeChanged;
            VSColorTheme.ThemeChanged += OnThemeChanged;
#pragma warning disable VSSDK007
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                var manager = await VS.GetRequiredServiceAsync<SVsUnifiedSettingsManager, ISettingsManager>();
                var reader = manager.GetWriter("StatisticsParser");
                StatisticsParserOptions.Refresh(reader);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                ApplyFontSettings();
                // The diff control listens only to display-affecting settings. Parse-affecting
                // settings (Language, SuppressZeroColumns) are owned by the supervisor, which
                // re-parses both base+current and pushes a fresh diff via RenderDiff.
                _settingsSubscription = reader.SubscribeToChanges(OnSettingsChanged,
                    StatisticsParserOptions.FontSizeMoniker,
                    StatisticsParserOptions.BandedRowsMoniker,
                    StatisticsParserOptions.TempTableNamesMoniker,
                    StatisticsParserOptions.ConvertCompletionTimeToLocalTimeMoniker);
            }).FileAndForget("StatisticsParser/SubscribeUnifiedDiff");
#pragma warning restore VSSDK007
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _settingsSubscription?.Dispose();
            _settingsSubscription = null;
            VSColorTheme.ThemeChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(ThemeChangedEventArgs e)
        {
            if (_lastDiff != null) RenderDiff(_lastDiff);
        }

        private void OnSettingsChanged(SettingsUpdate update)
        {
#pragma warning disable VSSDK007
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                var manager = await VS.GetRequiredServiceAsync<SVsUnifiedSettingsManager, ISettingsManager>();
                var reader = manager.GetWriter("StatisticsParser");
                StatisticsParserOptions.Refresh(reader);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                ApplyFontSettings();
                if (_lastDiff != null) RenderDiff(_lastDiff);
            }).FileAndForget("StatisticsParser/OnSettingsChangedDiff");
#pragma warning restore VSSDK007
        }

        private void ApplyFontSettings()
        {
            double baseSize = 12.0;
            var sizeResource = TryFindResource(VsFonts.EnvironmentFontSizeKey);
            if (sizeResource is double d) baseSize = d;
            FontSize = baseSize * StatisticsParserOptions.ScaleFactor(StatisticsParserOptions.FontSize);
            if (TryFindResource(VsFonts.EnvironmentFontFamilyKey) is System.Windows.Media.FontFamily family)
                FontFamily = family;
        }

        public void RenderDiff(ComparisonResult diff)
        {
            _lastDiff = diff;
            CommandManager.InvalidateRequerySuggested();
            ContentPanel.Children.Clear();
            if (diff == null)
            {
                ContentPanel.Children.Add(StatisticsDiffViewBuilder.BuildEmptyState());
                return;
            }
            StatisticsDiffViewBuilder.Build(ContentPanel, diff);
        }

        // ---------- context menu wiring ----------

        private void OnCopyAllCanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = _lastDiff != null;
            e.Handled = true;
        }

        private void OnCopyAllExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            if (_lastDiff == null) { e.Handled = true; return; }
            var text = ComparisonReportBuilder.Build(_lastDiff);
            if (string.IsNullOrEmpty(text)) { e.Handled = true; return; }
            try { Clipboard.SetText(text); }
            catch { /* see StatisticsParserControl for rationale */ }
            e.Handled = true;
        }

        private void OnClearBaseCanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = CanClearBase?.Invoke() ?? false;
            e.Handled = true;
        }

        private void OnClearBaseExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            ClearBaseAction?.Invoke();
            e.Handled = true;
        }

        private void OnContextMenuOpened(object sender, RoutedEventArgs e)
        {
            bool canClear = CanClearBase?.Invoke() ?? false;
            ClearBaseMenuItem.Visibility = canClear ? Visibility.Visible : Visibility.Collapsed;
            CompareSeparator.Visibility = canClear ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnShowAboutExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var dlg = new AboutDialog();
            IntPtr owner = IntPtr.Zero;
            if (Package.GetGlobalService(typeof(SVsUIShell)) is IVsUIShell uiShell
                && ErrorHandler.Succeeded(uiShell.GetDialogOwnerHwnd(out owner))
                && owner != IntPtr.Zero)
            {
                new WindowInteropHelper(dlg).Owner = owner;
            }
            dlg.ShowDialog();
            e.Handled = true;
        }

        private void OnShowOptionsExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (Package.GetGlobalService(typeof(SVsUIShell)) is IVsUIShell uiShell)
                {
                    Guid cmdSet = VSConstants.GUID_VSStandardCommandSet97;
                    object arg = StatisticsParserOptionsPageId;
                    uiShell.PostExecCommand(ref cmdSet,
                        (uint)VSConstants.VSStd97CmdID.ToolsOptions, 0, ref arg);
                }
            }
            catch { }
            e.Handled = true;
        }
    }
}
