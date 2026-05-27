using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Navigation;
using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Utilities.UnifiedSettings;
using StatisticsParser.Core.Formatting;
using StatisticsParser.Core.Models;
using StatisticsParser.Core.Parsing;
using StatisticsParser.Vsix.Options;
using StatisticsParser.Vsix.Updates;

namespace StatisticsParser.Vsix.Controls
{
    public partial class StatisticsParserControl : UserControl
    {
        // Routed command so Ctrl+Shift+C and the panel's "Copy All" context-menu item
        // both invoke the same handler. Bound from XAML via {x:Static local:...}.
        public static readonly RoutedUICommand CopyAllOutputCommand = new RoutedUICommand(
            text: "Copy All",
            name: nameof(CopyAllOutputCommand),
            ownerType: typeof(StatisticsParserControl));

        public static readonly RoutedUICommand ShowAboutCommand = new RoutedUICommand(
            text: "About Statistics Parser",
            name: nameof(ShowAboutCommand),
            ownerType: typeof(StatisticsParserControl));

        public static readonly RoutedUICommand ShowOptionsCommand = new RoutedUICommand(
            text: "Options",
            name: nameof(ShowOptionsCommand),
            ownerType: typeof(StatisticsParserControl));

        public static readonly RoutedUICommand SetStatisticsBaseCommand = new RoutedUICommand(
            text: "Set Statistics Base",
            name: nameof(SetStatisticsBaseCommand),
            ownerType: typeof(StatisticsParserControl));

        public static readonly RoutedUICommand ClearStatisticsBaseCommand = new RoutedUICommand(
            text: "Clear Statistics Base",
            name: nameof(ClearStatisticsBaseCommand),
            ownerType: typeof(StatisticsParserControl));

        // Set by the owning TabPageSupervisor when this control is created. Wired this way
        // (rather than the WPF control reaching for the supervisor or the package) so the
        // control stays trivially testable and doesn't carry global-state dependencies.
        public Func<bool> CanPromoteBase { get; set; }
        public Func<bool> CanClearBase { get; set; }
        public Action PromoteBaseAction { get; set; }
        public Action ClearBaseAction { get; set; }

        // Best-effort page argument handed to the built-in Tools > Options command so the dialog
        // lands on the Statistics Parser page. The extension uses Unified Settings (registration.json,
        // category "statisticsParser") and has no DialogPage GUID, so this is the category moniker.
        // If SSMS 22 does not honor it, cmdidToolsOptions still opens the dialog at its last page —
        // an acceptable fallback. Adjust this value if SSMS 22 expects a different identifier.
        private const string StatisticsParserOptionsPageId = "statisticsParser";

        private ParseResult _lastParsed;
        // Captured Messages text from the most recent Render call. Held so that an option change
        // affecting parser output (currently only SuppressZeroColumns) can re-parse and refresh
        // without requiring the user to rerun the query.
        private string _lastText;
        private IDisposable _settingsSubscription;

        public StatisticsParserControl()
        {
            InitializeComponent();
            // Loaded/Unloaded keep the unified-settings change subscription from rooting
            // a control whose Statistics Parser tab has been removed by SSMS.
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // Re-render on a live VS theme switch: the light/dark row-banding choice in
            // StatisticsViewBuilder is decided when grids are built, so it must be re-evaluated.
            // -= first guards against a double subscription if Loaded fires without a paired
            // Unloaded.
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
                _settingsSubscription = reader.SubscribeToChanges(OnSettingsChanged,
                    StatisticsParserOptions.LanguageMoniker,
                    StatisticsParserOptions.ConvertCompletionTimeToLocalTimeMoniker,
                    StatisticsParserOptions.TempTableNamesMoniker,
                    StatisticsParserOptions.FontSizeMoniker,
                    StatisticsParserOptions.SuppressZeroColumnsMoniker,
                    StatisticsParserOptions.BandedRowsMoniker);
            }).FileAndForget("StatisticsParser/SubscribeUnified");

            // Best-effort update check: throttled to once per 24h, opt-out-aware, never disrupts
            // SSMS. Runs after settings are loaded so the opt-out value is honored on first launch.
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                var result = await UpdateCheckService.CheckAsync(force: false, respectOptOut: true, CancellationToken.None);
                UpdateLog.Info("OnLoaded update check returned {0}", result.Status);
                if (result.Status != UpdateStatus.UpdateAvailable || result.Update == null)
                    return;
                if (UpdateCheckService.IsDismissed(result.Update.Version))
                {
                    UpdateLog.Info("Banner suppressed — version {0} previously dismissed", result.Update.Version);
                    return;
                }
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                ShowUpdateBanner(result.Update);
            }).FileAndForget("StatisticsParser/CheckForUpdates");
#pragma warning restore VSSDK007
        }

        private UpdateInfo _pendingUpdate;

        private void ShowUpdateBanner(UpdateInfo info)
        {
            if (info == null || info.Version == null) return;
            _pendingUpdate = info;
            UpdateBannerMessage.Text =
                "A new Statistics Parser version (" + info.Version + ") is available! ";
            if (SafeUri.TryCreateHttp(info.Url, out var navUri))
            {
                UpdateBannerLink.NavigateUri = navUri;
            }
            else if (!string.IsNullOrEmpty(info.Url))
            {
                UpdateLog.Warn("Banner: rejected non-http(s) manifest URL '{0}'; falling back to releases page", info.Url);
            }
            if (!string.IsNullOrEmpty(info.Notes))
                UpdateBanner.ToolTip = info.Notes;
            UpdateBanner.Visibility = Visibility.Visible;
            UpdateLog.Info("Banner shown for version {0}", info.Version);
        }

        private void OnUpdateWhatsNew(object sender, RequestNavigateEventArgs e)
        {
            try
            {
                if (e?.Uri != null)
                    VsShellUtilities.OpenSystemBrowser(e.Uri.AbsoluteUri);
            }
            catch { }
            e.Handled = true;
        }

        private void OnUpdateDismiss(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_pendingUpdate?.Version != null)
                    UpdateCheckService.Dismiss(_pendingUpdate.Version);
            }
            catch { }
            UpdateBanner.Visibility = Visibility.Collapsed;
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _settingsSubscription?.Dispose();
            _settingsSubscription = null;
            VSColorTheme.ThemeChanged -= OnThemeChanged;
        }

        private void OnThemeChanged(ThemeChangedEventArgs e)
        {
            // VSColorTheme.ThemeChanged is raised on the UI thread. Rebuild so
            // StatisticsViewBuilder re-picks the light/dark row band for the new theme.
            if (_lastParsed != null)
                Render(_lastText, _lastParsed);
        }

        private void OnSettingsChanged(SettingsUpdate update)
        {
            // SuppressZeroColumns and Language affect parser output — the other options just
            // change rendering. Avoid re-parsing for those, otherwise every Font Size / Temp
            // Table Names / Completion Time toggle drags the (potentially large) Messages
            // text through Parser.ParseData on the UI thread.
            bool needsReparse = update?.ChangedSettingMonikers != null
                && (update.ChangedSettingMonikers.Contains(StatisticsParserOptions.SuppressZeroColumnsMoniker)
                    || update.ChangedSettingMonikers.Contains(StatisticsParserOptions.LanguageMoniker));

#pragma warning disable VSSDK007
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                var manager = await VS.GetRequiredServiceAsync<SVsUnifiedSettingsManager, ISettingsManager>();
                var reader = manager.GetWriter("StatisticsParser");
                StatisticsParserOptions.Refresh(reader);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                ApplyFontSettings();
                if (needsReparse && _lastText != null)
                    Render(_lastText, Parser.ParseData(
                        _lastText,
                        StatisticsParserOptions.ResolveLanguage(_lastText),
                        StatisticsParserOptions.SuppressZeroColumns));
                else if (_lastParsed != null)
                    Render(_lastText, _lastParsed);
            }).FileAndForget("StatisticsParser/OnSettingsChanged");
#pragma warning restore VSSDK007
        }

        private void ApplyFontSettings()
        {
            // Pull the user's VS Environment Font baseline so Small/Normal/Large/Extra Large are
            // relative to whatever the user already configured under Tools > Options > Environment
            // > Fonts and Colors. Falls back to WPF's default 12 DIP when the resource cannot be
            // resolved (e.g. when hosted outside the VS shell during tests).
            double baseSize = 12.0;
            var sizeResource = TryFindResource(VsFonts.EnvironmentFontSizeKey);
            if (sizeResource is double d) baseSize = d;

            FontSize = baseSize * StatisticsParserOptions.ScaleFactor(StatisticsParserOptions.FontSize);

            if (TryFindResource(VsFonts.EnvironmentFontFamilyKey) is FontFamily family)
            {
                FontFamily = family;
            }
        }

        // text is the raw Messages-tab string the parsed result came from. May be null when the
        // caller has no text to hand back (e.g. an internal re-render with already-parsed data);
        // when null, OnSettingsChanged falls back to re-rendering _lastParsed without re-parsing.
        public void Render(string text, ParseResult parsed)
        {
            _lastText = text;
            _lastParsed = parsed;
            CommandManager.InvalidateRequerySuggested();
            ContentPanel.Children.Clear();

            if (parsed == null || parsed.Data == null || parsed.Data.Count == 0)
            {
                ContentPanel.Children.Add(StatisticsViewBuilder.BuildEmptyState());
            }
            else
            {
                // Headers, section labels and number formatting follow the language the input
                // was parsed in. ParseResult.Language is never null, but guard for safety.
                var lang = parsed.Language ?? ParserLanguage.English;
                var pendingTime = new List<TimeRow>();

                foreach (var row in parsed.Data)
                {
                    if (row is TimeRow t)
                    {
                        if (t.Summary)
                        {
                            FlushTimeGroup(pendingTime, lang);
                            ContentPanel.Children.Add(StatisticsViewBuilder.BuildTimeSection(new[] { t }, lang));
                            ContentPanel.Children.Add(StatisticsViewBuilder.BuildSummaryNotice());
                        }
                        else
                        {
                            pendingTime.Add(t);
                        }
                        continue;
                    }

                    FlushTimeGroup(pendingTime, lang);

                    switch (row)
                    {
                        case IoGroup g:
                            ContentPanel.Children.Add(StatisticsViewBuilder.BuildIoSection(g, lang));
                            break;
                        case RowsAffectedRow ra:
                            ContentPanel.Children.Add(StatisticsViewBuilder.BuildRowsAffected(ra, lang));
                            break;
                        case ErrorRow er:
                            ContentPanel.Children.Add(StatisticsViewBuilder.BuildError(er.Text));
                            break;
                        case CompletionTimeRow ct:
                            ContentPanel.Children.Add(StatisticsViewBuilder.BuildCompletion(ct));
                            break;
                        case InfoRow ir:
                            ContentPanel.Children.Add(StatisticsViewBuilder.BuildInfo(ir.Text));
                            break;
                    }
                }

                FlushTimeGroup(pendingTime, lang);

                ContentPanel.Children.Add(StatisticsViewBuilder.BuildSectionLabel(lang.TotalsLabel));
                if (parsed.Total.IoTotal.Data.Count > 0)
                {
                    ContentPanel.Children.Add(StatisticsViewBuilder.BuildGrandIoSection(parsed.Total.IoTotal, lang));
                }
                ContentPanel.Children.Add(StatisticsViewBuilder.BuildGrandTimeSection(
                    parsed.Total.CompileTotal, parsed.Total.ExecutionTotal, lang));
            }

#if DEBUG
            ContentPanel.Children.Add(StatisticsViewBuilder.BuildDebugVersionLine());
#endif
        }

        private void FlushTimeGroup(List<TimeRow> pending, ParserLanguage lang)
        {
            if (pending.Count == 0) return;
            ContentPanel.Children.Add(StatisticsViewBuilder.BuildTimeSection(pending, lang));
            pending.Clear();
        }

        private void OnCopyAllCanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = _lastParsed?.Data != null && _lastParsed.Data.Count > 0;
            e.Handled = true;
        }

        private void OnCopyAllExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            var text = TextReportBuilder.Build(
                _lastParsed, StatisticsParserOptions.ConvertCompletionTimeToLocalTime);
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                Clipboard.SetText(text);
            }
            catch (Exception)
            {
                // Clipboard.SetText can throw if another process holds the clipboard. Silently
                // swallow — the user can retry, and we don't have a host for an error toast here.
            }
            e.Handled = true;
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

        // Evaluated lazily at menu-open time so the supervisor's HasCurrent / HasBase state
        // is always fresh — even though it can change at any time (PromoteToBase, ClearBase,
        // a query completion that drops the cached Current data).
        private void OnSetBaseCanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = CanPromoteBase?.Invoke() ?? false;
            e.Handled = true;
        }

        private void OnSetBaseExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            PromoteBaseAction?.Invoke();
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

        // ContextMenu.Opened fires before WPF re-evaluates per-item CanExecute, so we
        // explicitly drive visibility from the same capability flags. Set/Clear collapse
        // entirely (separator follows) when both are unavailable.
        private void OnContextMenuOpened(object sender, RoutedEventArgs e)
        {
            bool canSet = CanPromoteBase?.Invoke() ?? false;
            bool canClear = CanClearBase?.Invoke() ?? false;
            SetBaseMenuItem.Visibility = canSet ? Visibility.Visible : Visibility.Collapsed;
            ClearBaseMenuItem.Visibility = canClear ? Visibility.Visible : Visibility.Collapsed;
            CompareSeparator.Visibility = (canSet || canClear) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnShowOptionsExecuted(object sender, ExecutedRoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (Package.GetGlobalService(typeof(SVsUIShell)) is IVsUIShell uiShell)
                {
                    // Invoke the built-in Tools > Options command, passing the Statistics Parser
                    // settings page as the argument so the dialog opens pre-selected on it.
                    Guid cmdSet = VSConstants.GUID_VSStandardCommandSet97;
                    object arg = StatisticsParserOptionsPageId;
                    uiShell.PostExecCommand(ref cmdSet,
                        (uint)VSConstants.VSStd97CmdID.ToolsOptions, 0, ref arg);
                }
            }
            catch (Exception)
            {
                // Opening the Options dialog is non-critical; if the shell rejects the command
                // there is no host for an error toast here, so swallow like OnCopyAllExecuted.
            }
            e.Handled = true;
        }
    }
}
