using System;
using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio.Shell;
using StatisticsParser.Vsix.Diagnostics;
using StatisticsParser.Vsix.InPaneTab;
using Task = System.Threading.Tasks.Task;

namespace StatisticsParser.Vsix.Commands
{
    [Command(PackageGuids.guidStatisticsParserCmdSetString, PackageIds.cmdidSetStatisticsBase)]
    internal sealed class SetStatisticsBaseCommand : BaseCommand<SetStatisticsBaseCommand>
    {
        protected override async Task ExecuteAsync(OleMenuCmdEventArgs e)
        {
            await Package.JoinableTaskFactory.SwitchToMainThreadAsync();
            var pane = StatisticsParserDiagnosticsPane.GetOrCreate(Package);
            try
            {
                ResultsTabInjector.TryPromoteBase(Package, pane);
            }
            catch (Exception ex)
            {
                pane.WriteFailure("SetStatisticsBaseCommand.ExecuteAsync", ex);
            }
        }

        protected override void BeforeQueryStatus(EventArgs e)
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var state = ResultsTabInjector.QueryState(Package);
                Command.Visible = state.HasCurrent;
                Command.Enabled = state.HasCurrent;
            }
            catch
            {
                Command.Visible = false;
                Command.Enabled = false;
            }
        }
    }
}
