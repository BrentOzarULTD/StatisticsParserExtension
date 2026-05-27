using System;
using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio.Shell;
using StatisticsParser.Vsix.Diagnostics;
using StatisticsParser.Vsix.InPaneTab;
using Task = System.Threading.Tasks.Task;

namespace StatisticsParser.Vsix.Commands
{
    [Command(PackageGuids.guidStatisticsParserCmdSetString, PackageIds.cmdidClearStatisticsBase)]
    internal sealed class ClearStatisticsBaseCommand : BaseCommand<ClearStatisticsBaseCommand>
    {
        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await Package.JoinableTaskFactory.SwitchToMainThreadAsync();
            var pane = StatisticsParserDiagnosticsPane.GetOrCreate(Package);
            try
            {
                ResultsTabInjector.TryClearBase(Package, pane);
            }
            catch (Exception ex)
            {
                pane.WriteFailure("ClearStatisticsBaseCommand.ExecuteAsync", ex);
            }
        }

        protected override void BeforeQueryStatus(EventArgs e)
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var state = ResultsTabInjector.QueryState(Package);
                Command.Visible = state.HasBase;
                Command.Enabled = state.HasBase;
            }
            catch
            {
                Command.Visible = false;
                Command.Enabled = false;
            }
        }
    }
}
