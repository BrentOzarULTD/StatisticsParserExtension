using System;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using StatisticsParser.Core.Models;
using StatisticsParser.Vsix.Diagnostics;

namespace StatisticsParser.Vsix.InPaneTab
{
    // Thin entry point: resolves the active SQL query window's docView, hands off to the
    // per-docView TabPageSupervisor which owns the TabPages, the WPF controls, and the
    // auto-refresh event hooks.
    internal static class ResultsTabInjector
    {
        public static bool TryShow(
            AsyncPackage package,
            string text,
            ParseResult parsed,
            StatisticsParserDiagnosticsPane pane)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (package == null) throw new ArgumentNullException(nameof(package));

            try
            {
                var docView = GetActiveDocView(package)
                    ?? throw new InvalidOperationException(
                        "No active SQL query document. Open a .sql window and run a query first.");

                var supervisor = TabPageSupervisor.GetOrCreate(docView, package, pane);
                supervisor.RenderInitial(text, parsed);
                return true;
            }
            catch (Exception ex)
            {
                pane?.WriteFailure("ResultsTabInjector.TryShow", ex);
                return false;
            }
        }

        public static bool TryPromoteBase(AsyncPackage package, StatisticsParserDiagnosticsPane pane)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (package == null) throw new ArgumentNullException(nameof(package));
            try
            {
                var docView = GetActiveDocView(package);
                if (docView == null) return false;
                if (!TabPageSupervisor.TryGet(docView, out var supervisor) || !supervisor.HasCurrent)
                    return false;
                return supervisor.PromoteToBase();
            }
            catch (Exception ex)
            {
                pane?.WriteFailure("ResultsTabInjector.TryPromoteBase", ex);
                return false;
            }
        }

        public static bool TryClearBase(AsyncPackage package, StatisticsParserDiagnosticsPane pane)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (package == null) throw new ArgumentNullException(nameof(package));
            try
            {
                var docView = GetActiveDocView(package);
                if (docView == null) return false;
                if (!TabPageSupervisor.TryGet(docView, out var supervisor))
                    return false;
                return supervisor.ClearBase();
            }
            catch (Exception ex)
            {
                pane?.WriteFailure("ResultsTabInjector.TryClearBase", ex);
                return false;
            }
        }

        // BeforeQueryStatus-only path: must never create a supervisor (TryGet, not GetOrCreate)
        // and must never throw — OLE menu fires constantly.
        public static (bool HasCurrent, bool HasBase) QueryState(AsyncPackage package)
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (package == null) return (false, false);
                var docView = GetActiveDocView(package);
                if (docView == null) return (false, false);
                if (!TabPageSupervisor.TryGet(docView, out var supervisor)) return (false, false);
                return (supervisor.HasCurrent, supervisor.HasBase);
            }
            catch
            {
                return (false, false);
            }
        }

        private static object GetActiveDocView(IServiceProvider sp)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var monitor = (IVsMonitorSelection)sp.GetService(typeof(SVsShellMonitorSelection))
                ?? throw new InvalidOperationException("SVsShellMonitorSelection unavailable.");

            ErrorHandler.ThrowOnFailure(monitor.GetCurrentElementValue(
                (uint)VSConstants.VSSELELEMID.SEID_DocumentFrame, out object frameObj));

            var frame = frameObj as IVsWindowFrame;
            if (frame == null) return null;

            ErrorHandler.ThrowOnFailure(frame.GetProperty((int)__VSFPROPID.VSFPROPID_DocView, out object docView));
            return docView;
        }
    }
}
