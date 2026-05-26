using System;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Navigation;
using System.Windows.Threading;
using Community.VisualStudio.Toolkit;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Utilities.UnifiedSettings;
using StatisticsParser.Vsix.Options;
using StatisticsParser.Vsix.Updates;

namespace StatisticsParser.Vsix.Controls
{
    public partial class AboutDialog : Window
    {
        private const string CopyButtonDefaultText = "Copy Version Info";

        public AboutDialog()
        {
            InitializeComponent();
            VersionText.Text = "Version " + GetDisplayVersion();
        }

        private static string GetDisplayVersion()
        {
            try
            {
                var attr = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyFileVersionAttribute>();
                if (attr != null && !string.IsNullOrEmpty(attr.Version))
                    return attr.Version;
            }
            catch { }
            return Vsix.Version;
        }

        private void OnNavigate(object sender, RequestNavigateEventArgs e)
        {
            try
            {
                VsShellUtilities.OpenSystemBrowser(e.Uri.AbsoluteUri);
            }
            catch { }
            e.Handled = true;
        }

        private void OnCopyDiagnostics(object sender, RoutedEventArgs e)
        {
            var text = BuildDiagnostics();
            try
            {
                Clipboard.SetText(text);
                FlashCopiedFeedback();
            }
            catch { }
        }

        private void OnClose(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void OnDialogLoaded(object sender, RoutedEventArgs e)
        {
            RunUpdateCheck(force: true, respectOptOut: true);
        }

        private void OnCheckForUpdates(object sender, RoutedEventArgs e)
        {
            // Manual button — always checks, even when the option is off.
            RunUpdateCheck(force: true, respectOptOut: false);
        }

        private void RunUpdateCheck(bool force, bool respectOptOut)
        {
            UpdateStatusText.Inlines.Clear();
            UpdateStatusText.Text = "Checking for updates…";
            CheckUpdatesButton.IsEnabled = false;

#pragma warning disable VSSDK007
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                // Mirror StatisticsParserControl: load the latest opt-out value before checking
                // so the dialog reflects what's actually persisted in Tools > Options.
                try
                {
                    var manager = await VS.GetRequiredServiceAsync<SVsUnifiedSettingsManager, ISettingsManager>();
                    var reader = manager.GetWriter("StatisticsParser");
                    StatisticsParserOptions.Refresh(reader);
                }
                catch { }

                var result = await UpdateCheckService.CheckAsync(force, respectOptOut, CancellationToken.None);

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                RenderUpdateStatus(result);
                CheckUpdatesButton.IsEnabled = true;
            }).FileAndForget("StatisticsParser/AboutCheckForUpdates");
#pragma warning restore VSSDK007
        }

        private void RenderUpdateStatus(UpdateCheckResult result)
        {
            UpdateStatusText.Inlines.Clear();
            UpdateStatusText.ToolTip = null;

            if (result == null)
            {
                UpdateStatusText.Text = "Couldn't check for updates.";
                return;
            }

            switch (result.Status)
            {
                case UpdateStatus.UpToDate:
                    UpdateStatusText.Text = "You have the latest version.";
                    break;
                case UpdateStatus.UpdateAvailable when result.Update != null:
                    var info = result.Update;
                    UpdateStatusText.Inlines.Add(new Run("Version " + info.Version + " is available — "));
                    if (!SafeUri.TryCreateHttp(info.Url, out var navUri))
                    {
                        if (!string.IsNullOrEmpty(info.Url))
                            UpdateLog.Warn("About: rejected non-http(s) manifest URL '{0}'; falling back to releases page", info.Url);
                        navUri = VsixDefaults.ReleasesLatestUri;
                    }
                    var link = new Hyperlink(new Run("Download"))
                    {
                        NavigateUri = navUri,
                    };
                    link.RequestNavigate += OnNavigate;
                    UpdateStatusText.Inlines.Add(link);
                    if (!string.IsNullOrEmpty(info.Notes))
                        UpdateStatusText.ToolTip = info.Notes;
                    break;
                case UpdateStatus.Disabled:
                    UpdateStatusText.Text = "Update checks are turned off in Options.";
                    break;
                case UpdateStatus.CheckFailed:
                default:
                    UpdateStatusText.Text = "Couldn't check for updates.";
                    break;
            }
        }

        private string BuildDiagnostics()
        {
            string version = SafeGet(GetDisplayVersion);
            string ssms = SafeGet(GetSsmsVersionLine);
            string dotnet = SafeGet(() => RuntimeInformation.FrameworkDescription);
            string os = SafeGet(() => RuntimeInformation.OSDescription + " (" + RuntimeInformation.OSArchitecture + ")");
            string culture = SafeGet(() => CultureInfo.CurrentCulture.Name);

            var sb = new StringBuilder();
            sb.Append("Statistics Parser: ").AppendLine(version);
            sb.Append("SSMS:    ").AppendLine(ssms);
            sb.Append(".NET:    ").AppendLine(dotnet);
            sb.Append("OS:      ").AppendLine(os);
            sb.Append("Culture: ").AppendLine(culture);
            return sb.ToString();
        }

        private static string GetSsmsVersionLine()
        {
            try
            {
                using (var process = Process.GetCurrentProcess())
                {
                    var info = process.MainModule?.FileVersionInfo;
                    if (info != null && !string.IsNullOrWhiteSpace(info.ProductVersion))
                        return info.ProductVersion;
                }
            }
            catch { }

            return "(unavailable)";
        }

        private static string SafeGet(Func<string> getter)
        {
            try { return getter() ?? "(null)"; }
            catch (Exception ex) { return "(error: " + ex.GetType().Name + ")"; }
        }

        private void FlashCopiedFeedback()
        {
            CopyButton.Content = "Copied";
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            timer.Tick += (s, e) =>
            {
                CopyButton.Content = CopyButtonDefaultText;
                timer.Stop();
            };
            timer.Start();
        }
    }
}
