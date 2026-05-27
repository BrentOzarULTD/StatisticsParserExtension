using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using System.Windows.Forms.Integration;
using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Utilities.UnifiedSettings;
using StatisticsParser.Core.Comparison;
using StatisticsParser.Core.Models;
using StatisticsParser.Core.Parsing;
using StatisticsParser.Vsix.Capture;
using StatisticsParser.Vsix.Controls;
using StatisticsParser.Vsix.Diagnostics;
using StatisticsParser.Vsix.Options;

namespace StatisticsParser.Vsix.InPaneTab
{
    // One supervisor per SqlScriptEditorControl (i.e., per SSMS query window). Owns up to three
    // tabs in the SSMS results tab strip — Base (frozen snapshot), Current (refreshes every F5),
    // Difference (refreshes every F5 while a base exists). The Base/Difference tabs are only
    // created after the user invokes Set Statistics Base.
    //
    // Stored in a ConditionalWeakTable keyed on docView so the supervisor (and its event
    // subscriptions) get collected together with docView when the query window closes — no
    // explicit unhook needed.
    internal sealed class TabPageSupervisor
    {
        private const string CurrentTabName = "StatsParserParseStatisticsTab";
        private const string BaseTabName = "StatsParserParseStatisticsBaseTab";
        private const string DiffTabName = "StatsParserParseStatisticsDiffTab";

        // The Current tab uses the standalone "Statistics Parser" header when no base is set,
        // and "Statistics Parser - Current" only while a base exists — so the three-tab family
        // reads consistently when the user is comparing, without renaming the tab needlessly
        // when there's nothing to compare against.
        private const string CurrentTabHeaderStandalone = "Statistics Parser";
        private const string CurrentTabHeaderInTriplet = "Statistics Parser - Current";
        private const string BaseTabHeader = "Statistics Parser - Base";
        private const string DiffTabHeader = "Statistics Parser - Difference";

        private static readonly ConditionalWeakTable<object, TabPageSupervisor> _supervisors
            = new ConditionalWeakTable<object, TabPageSupervisor>();

        private static readonly string[] _eventNamePatterns =
        {
            "Completed", "Executed", "Finished", "Stopped", "Done"
        };

        private readonly object _docView;
        private readonly AsyncPackage _package;
        private readonly StatisticsParserDiagnosticsPane _pane;

        // Current slot — always created on first parse.
        private TabPage _currentTab;
        private StatisticsParserControl _currentControl;

        // Base slot — created when the user invokes Set Statistics Base.
        private TabPage _baseTab;
        private StatisticsParserControl _baseControl;
        private ParseResult _baseParseResult;
        private string _baseText;
        private DateTime _baseCapturedAt;

        // Difference slot — created the first time we render a diff (after base is set + a parse).
        private TabPage _diffTab;
        private StatisticsDiffControl _diffControl;

        // Caches the latest Current-side parse so PromoteToBase doesn't have to re-read Messages.
        private ParseResult _currentParseResult;
        private string _currentText;

        private bool _eventsHooked;
        private bool _settingsHooked;
        private IDisposable _settingsSubscription;

        public static TabPageSupervisor GetOrCreate(object docView, AsyncPackage package, StatisticsParserDiagnosticsPane pane)
        {
            return _supervisors.GetValue(docView, dv => new TabPageSupervisor(dv, package, pane));
        }

        // BeforeQueryStatus lookup: returns false (and out null) when no supervisor exists yet,
        // so the menu callbacks don't accidentally create one and inject a tab.
        public static bool TryGet(object docView, out TabPageSupervisor supervisor)
        {
            return _supervisors.TryGetValue(docView, out supervisor);
        }

        private TabPageSupervisor(object docView, AsyncPackage package, StatisticsParserDiagnosticsPane pane)
        {
            _docView = docView;
            _package = package;
            _pane = pane;
        }

        public bool HasCurrent => _currentParseResult != null;
        public bool HasBase => _baseParseResult != null;

        // First-invocation render: ensures the Current tab exists, fills it in, selects it, and
        // hooks completion events for auto-refresh. If a base is already set, also refreshes the
        // diff tab so the user sees the comparison without needing another F5.
        public void RenderInitial(string text, ParseResult parsed)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var tabControl = ResolveTabControl();
            EnsureCurrentTab(tabControl);
            _currentParseResult = parsed;
            _currentText = text;
            _currentControl.Render(text, parsed);
            tabControl.SelectedTab = _currentTab;

            if (HasBase)
            {
                EnsureBaseTab(tabControl);
                EnsureDiffTab(tabControl);
                RefreshDiff();
            }

            if (!_eventsHooked)
            {
                HookQueryCompletionEvents();
                _eventsHooked = true;
            }
            if (!_settingsHooked)
            {
                SubscribeToSettingsChanges();
                _settingsHooked = true;
            }
        }

        // Snapshots the current parse result + text as the base. Creates a Base tab populated
        // with that snapshot and the Difference tab (initially showing zero deltas since base
        // and current are identical at promotion time). Silently replaces any existing base.
        public bool PromoteToBase()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!HasCurrent) return false;

            var tabControl = ResolveTabControl();
            EnsureBaseTab(tabControl);
            EnsureDiffTab(tabControl);

            _baseParseResult = _currentParseResult;
            _baseText = _currentText;
            _baseCapturedAt = DateTime.UtcNow;
            _baseControl.Render(_baseText, _baseParseResult);
            UpdateCurrentTabHeader();
            RefreshDiff();
            return true;
        }

        // Clears the base + diff tabs and removes them from the strip. Current is untouched.
        public bool ClearBase()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!HasBase) return false;

            var tabControl = ResolveTabControl();
            _baseParseResult = null;
            _baseText = null;
            _baseCapturedAt = default;
            if (_baseTab != null && tabControl.TabPages.Contains(_baseTab))
                tabControl.TabPages.Remove(_baseTab);
            if (_diffTab != null && tabControl.TabPages.Contains(_diffTab))
                tabControl.TabPages.Remove(_diffTab);
            _baseTab = null;
            _baseControl = null;
            _diffTab = null;
            _diffControl = null;
            UpdateCurrentTabHeader();
            return true;
        }

        // Reflects HasBase into the Current tab's header text. Called from PromoteToBase /
        // ClearBase / EnsureCurrentTab so the header stays consistent with the strip layout.
        private void UpdateCurrentTabHeader()
        {
            if (_currentTab == null) return;
            var desired = HasBase ? CurrentTabHeaderInTriplet : CurrentTabHeaderStandalone;
            if (_currentTab.Text != desired) _currentTab.Text = desired;
        }

        private TabControl ResolveTabControl()
        {
            var hostObj = GetTabPageHost(_docView)
                ?? throw new InvalidOperationException("SqlScriptEditorControl.TabPageHost is null.");

            return AsTabControl(hostObj)
                ?? throw new InvalidOperationException(
                    "TabPageHost is neither a TabControl nor a container of one: " + hostObj.GetType().FullName);
        }

        private static object GetTabPageHost(object docView)
        {
            var t = docView.GetType();

            var prop = t.GetProperty("TabPageHost",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (prop != null && prop.CanRead) return prop.GetValue(docView);

            var field = FindField(t, "tabPagesHost") ?? FindField(t, "m_tabPagesHost");
            if (field != null) return field.GetValue(docView);

            throw new InvalidOperationException(
                "Could not find TabPageHost property or tabPagesHost field on " + t.FullName);
        }

        private static TabControl AsTabControl(object obj)
        {
            if (obj is TabControl direct) return direct;
            if (obj is Control container) return FindFirstTabControl(container);
            return null;
        }

        private static TabControl FindFirstTabControl(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if (child is TabControl tc) return tc;
                var deep = FindFirstTabControl(child);
                if (deep != null) return deep;
            }
            return null;
        }

        // Re-adds the existing TabPage instance if SSMS removed it from the strip on a new query;
        // creates a fresh TabPage + WPF control only on first use.
        private void EnsureCurrentTab(TabControl tabControl)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_currentTab != null && tabControl.TabPages.Contains(_currentTab))
            {
                UpdateCurrentTabHeader();
                return;
            }
            if (_currentTab != null)
            {
                ReinsertTab(tabControl, _currentTab, CurrentSlot);
                UpdateCurrentTabHeader();
                return;
            }
            _currentControl = new StatisticsParserControl();
            WireCompareCallbacks(_currentControl);
            _currentTab = WrapAsTabPage(_currentControl, CurrentTabName, HeaderForCurrent());
            ReinsertTab(tabControl, _currentTab, CurrentSlot);
        }

        private void EnsureBaseTab(TabControl tabControl)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_baseTab != null && tabControl.TabPages.Contains(_baseTab)) return;
            if (_baseTab != null)
            {
                ReinsertTab(tabControl, _baseTab, BaseSlot);
                return;
            }
            _baseControl = new StatisticsParserControl();
            WireCompareCallbacks(_baseControl);
            _baseTab = WrapAsTabPage(_baseControl, BaseTabName, BaseTabHeader);
            ReinsertTab(tabControl, _baseTab, BaseSlot);
        }

        private void EnsureDiffTab(TabControl tabControl)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_diffTab != null && tabControl.TabPages.Contains(_diffTab)) return;
            if (_diffTab != null)
            {
                ReinsertTab(tabControl, _diffTab, DiffSlot);
                return;
            }
            _diffControl = new StatisticsDiffControl();
            WireCompareCallbacks(_diffControl);
            _diffTab = WrapAsTabPage(_diffControl, DiffTabName, DiffTabHeader);
            ReinsertTab(tabControl, _diffTab, DiffSlot);
        }

        private string HeaderForCurrent() => HasBase ? CurrentTabHeaderInTriplet : CurrentTabHeaderStandalone;

        // Capability flags are evaluated lazily at menu-open time so the menu reflects fresh
        // state every right-click. The action callbacks marshal back to the UI thread via the
        // toolkit JTF since WPF event handlers always run on it; we still guard with
        // ThreadHelper.ThrowIfNotOnUIThread inside PromoteToBase / ClearBase.
        // WPF command bindings and ContextMenu.Opened always raise on the UI thread, but the
        // VSTHRD010 analyzer can't see through the lambda. The explicit ThrowIfNotOnUIThread
        // both proves it to the analyzer and fails loudly if the assumption ever breaks.
        private void WireCompareCallbacks(StatisticsParserControl control)
        {
            control.CanPromoteBase = () => { ThreadHelper.ThrowIfNotOnUIThread(); return HasCurrent; };
            control.CanClearBase = () => { ThreadHelper.ThrowIfNotOnUIThread(); return HasBase; };
            control.PromoteBaseAction = () => { ThreadHelper.ThrowIfNotOnUIThread(); SafeInvokePromote(); };
            control.ClearBaseAction = () => { ThreadHelper.ThrowIfNotOnUIThread(); SafeInvokeClear(); };
        }

        private void WireCompareCallbacks(StatisticsDiffControl control)
        {
            // The diff tab intentionally only exposes Clear (no Set) on its context menu —
            // promoting a snapshot belongs to the Base / Current tabs.
            control.CanClearBase = () => { ThreadHelper.ThrowIfNotOnUIThread(); return HasBase; };
            control.ClearBaseAction = () => { ThreadHelper.ThrowIfNotOnUIThread(); SafeInvokeClear(); };
        }

        private void SafeInvokePromote()
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                PromoteToBase();
            }
            catch (Exception ex)
            {
                _pane?.WriteFailure("TabPageSupervisor.PromoteToBase via context menu", ex);
            }
        }

        private void SafeInvokeClear()
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                ClearBase();
            }
            catch (Exception ex)
            {
                _pane?.WriteFailure("TabPageSupervisor.ClearBase via context menu", ex);
            }
        }

        // Slot ordinals: Base < Current < Diff (when present). The reinsert helper inserts the
        // tab so the relative ordering across our owned tabs is stable, regardless of what SSMS
        // re-added between query runs.
        private enum Slot { Base = 0, Current = 1, Diff = 2 }
        private static Slot BaseSlot => Slot.Base;
        private static Slot CurrentSlot => Slot.Current;
        private static Slot DiffSlot => Slot.Diff;

        private void ReinsertTab(TabControl tabControl, TabPage tab, Slot slot)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (tabControl.TabPages.Contains(tab)) return;

            // Find the index of the first owned tab with a higher slot value; insert before it.
            int insertAt = tabControl.TabPages.Count;
            for (int i = 0; i < tabControl.TabPages.Count; i++)
            {
                var existing = tabControl.TabPages[i];
                Slot? existingSlot =
                    existing == _baseTab ? (Slot?)Slot.Base :
                    existing == _currentTab ? (Slot?)Slot.Current :
                    existing == _diffTab ? (Slot?)Slot.Diff :
                    null;
                if (existingSlot.HasValue && (int)existingSlot.Value > (int)slot)
                {
                    insertAt = i;
                    break;
                }
            }
            tabControl.TabPages.Insert(insertAt, tab);
        }

        private static TabPage WrapAsTabPage(System.Windows.UIElement wpfControl, string name, string header)
        {
            var host = new ElementHost
            {
                Dock = DockStyle.Fill,
                Child = wpfControl,
            };
            var page = new TabPage(header) { Name = name };
            page.Controls.Add(host);
            return page;
        }

        private void HookQueryCompletionEvents()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                int hooked = HookEventsOn(_docView);

                var resultsControlField = FindField(_docView.GetType(), "m_sqlResultsControl");
                var resultsControl = resultsControlField?.GetValue(_docView);
                if (resultsControl != null)
                    hooked += HookEventsOn(resultsControl);

                if (hooked == 0)
                    _pane?.WriteFailure(
                        "Auto-refresh disabled: no query-completion events matched the name heuristic",
                        new InvalidOperationException(
                            "Searched docView and m_sqlResultsControl for events containing 'Completed', " +
                            "'Executed', 'Finished', 'Stopped', or 'Done'."));
            }
            catch (Exception ex)
            {
                _pane?.WriteFailure("HookQueryCompletionEvents", ex);
            }
        }

        private int HookEventsOn(object instance)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            int hooked = 0;
            for (var t = instance.GetType(); t != null && t != typeof(object); t = t.BaseType)
            {
                EventInfo[] events;
                try
                {
                    events = t.GetEvents(BindingFlags.Public | BindingFlags.NonPublic |
                                         BindingFlags.Instance | BindingFlags.DeclaredOnly);
                }
                catch { continue; }

                foreach (var evt in events)
                {
                    if (evt.EventHandlerType == null) continue;
                    bool match = _eventNamePatterns.Any(p =>
                        evt.Name.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (!match) continue;

                    try
                    {
                        var handler = BuildHandler(evt.EventHandlerType);
                        evt.AddEventHandler(instance, handler);
                        hooked++;
                    }
                    catch (Exception ex)
                    {
                        _pane?.WriteFailure("AddEventHandler " + t.Name + "." + evt.Name, ex);
                    }
                }
            }
            return hooked;
        }

        private Delegate BuildHandler(Type delegateType)
        {
            var invokeMethod = delegateType.GetMethod("Invoke")
                ?? throw new InvalidOperationException("Delegate type has no Invoke method.");
            var parameters = invokeMethod.GetParameters();
            if (parameters.Length != 2)
                throw new InvalidOperationException("Unsupported event signature (need 2 parameters).");

            var senderParam = Expression.Parameter(parameters[0].ParameterType, "sender");
            var argsParam = Expression.Parameter(parameters[1].ParameterType, "args");

            var thisConst = Expression.Constant(this);
            var handlerMethod = typeof(TabPageSupervisor).GetMethod(
                nameof(OnQueryCompletionEvent), BindingFlags.NonPublic | BindingFlags.Instance);

            var senderObj = parameters[0].ParameterType == typeof(object)
                ? (Expression)senderParam
                : Expression.Convert(senderParam, typeof(object));

            var argsObj = typeof(EventArgs).IsAssignableFrom(parameters[1].ParameterType)
                ? (parameters[1].ParameterType == typeof(EventArgs)
                    ? (Expression)argsParam
                    : Expression.Convert(argsParam, typeof(EventArgs)))
                : Expression.Constant(EventArgs.Empty, typeof(EventArgs));

            var callHandler = Expression.Call(thisConst, handlerMethod, senderObj, argsObj);
            return Expression.Lambda(delegateType, callHandler, senderParam, argsParam).Compile();
        }

        private void OnQueryCompletionEvent(object sender, EventArgs e)
        {
            _ = _package.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);
                    await RefreshAsync();
                }
                catch (Exception ex)
                {
                    try
                    {
                        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);
                        _pane?.WriteFailure("OnQueryCompletionEvent", ex);
                    }
                    catch { }
                }
            });
        }

        private async System.Threading.Tasks.Task RefreshAsync()
        {
            await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);

            TabControl tabControl;
            try { tabControl = ResolveTabControl(); }
            catch (Exception ex)
            {
                _pane?.WriteFailure("RefreshAsync.ResolveTabControl", ex);
                return;
            }

            MessagesCaptureResult capture;
            try
            {
                capture = await MessagesTabReader.GetMessagesTextAsync(_package, _package.DisposalToken);
            }
            catch (Exception ex)
            {
                _pane?.WriteFailure("RefreshAsync.MessagesTabReader", ex);
                return;
            }

            if (capture.Status != MessagesCaptureStatus.Ok)
            {
                if (capture.Status != MessagesCaptureStatus.EmptyMessages && capture.Error != null)
                    _pane?.WriteFailure("Auto-refresh capture (" + capture.Status + ")", capture.Error);
                return;
            }

            ParseResult parsed;
            try
            {
                parsed = Parser.ParseData(
                    capture.Text,
                    StatisticsParserOptions.ResolveLanguage(capture.Text),
                    StatisticsParserOptions.SuppressZeroColumns);
            }
            catch (Exception ex)
            {
                _pane?.WriteFailure("RefreshAsync.Parser", ex);
                return;
            }

            EnsureCurrentTab(tabControl);
            _currentParseResult = parsed;
            _currentText = capture.Text;
            _currentControl.Render(capture.Text, parsed);

            if (HasBase)
            {
                EnsureBaseTab(tabControl);
                // Base tab content is frozen — re-render with the cached snapshot only if SSMS
                // tossed the WPF control along with the tab (i.e., we just rebuilt it).
                if (_baseControl != null && _baseTab != null && tabControl.TabPages.Contains(_baseTab))
                    _baseControl.Render(_baseText, _baseParseResult);
                EnsureDiffTab(tabControl);
                RefreshDiff();
            }
        }

        // Parse-affecting settings (Language, SuppressZeroColumns) change what the parser
        // produces, so they invalidate both cached ParseResults. The Base WPF control is
        // frozen — it never refreshes on its own — so the supervisor owns the re-parse +
        // re-render path for it. The Current and Diff WPF controls also self-refresh from
        // their own subscriptions; the duplicate work is intentional, since the supervisor
        // is the only one tracking the original captured text for both sides at once.
        private void SubscribeToSettingsChanges()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
#pragma warning disable VSSDK007
            _package.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    var manager = await VS.GetRequiredServiceAsync<SVsUnifiedSettingsManager, ISettingsManager>();
                    var reader = manager.GetWriter("StatisticsParser");
                    _settingsSubscription = reader.SubscribeToChanges(OnSettingsChanged,
                        StatisticsParserOptions.LanguageMoniker,
                        StatisticsParserOptions.SuppressZeroColumnsMoniker);
                }
                catch (Exception ex)
                {
                    await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);
                    _pane?.WriteFailure("TabPageSupervisor.SubscribeToSettingsChanges", ex);
                }
            }).FileAndForget("StatisticsParser/TabPageSupervisor/Subscribe");
#pragma warning restore VSSDK007
        }

        private void OnSettingsChanged(SettingsUpdate update)
        {
#pragma warning disable VSSDK007
            _package.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    var manager = await VS.GetRequiredServiceAsync<SVsUnifiedSettingsManager, ISettingsManager>();
                    var reader = manager.GetWriter("StatisticsParser");
                    StatisticsParserOptions.Refresh(reader);
                    await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);

                    if (_baseText != null)
                    {
                        _baseParseResult = Parser.ParseData(
                            _baseText,
                            StatisticsParserOptions.ResolveLanguage(_baseText),
                            StatisticsParserOptions.SuppressZeroColumns);
                        _baseControl?.Render(_baseText, _baseParseResult);
                    }
                    if (_currentText != null)
                    {
                        _currentParseResult = Parser.ParseData(
                            _currentText,
                            StatisticsParserOptions.ResolveLanguage(_currentText),
                            StatisticsParserOptions.SuppressZeroColumns);
                    }
                    if (HasBase) RefreshDiff();
                }
                catch (Exception ex)
                {
                    try
                    {
                        await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);
                        _pane?.WriteFailure("TabPageSupervisor.OnSettingsChanged", ex);
                    }
                    catch { }
                }
            }).FileAndForget("StatisticsParser/TabPageSupervisor/SettingsChanged");
#pragma warning restore VSSDK007
        }

        private void RefreshDiff()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!HasBase || _diffControl == null || _currentParseResult == null) return;
            try
            {
                var diff = Comparer.Compare(_baseParseResult, _currentParseResult, _baseCapturedAt);
                _diffControl.RenderDiff(diff);
            }
            catch (Exception ex)
            {
                _pane?.WriteFailure("RefreshDiff", ex);
            }
        }

        private static FieldInfo FindField(Type t, string name)
        {
            for (var cursor = t; cursor != null; cursor = cursor.BaseType)
            {
                var f = cursor.GetField(name,
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (f != null) return f;
            }
            return null;
        }
    }
}
