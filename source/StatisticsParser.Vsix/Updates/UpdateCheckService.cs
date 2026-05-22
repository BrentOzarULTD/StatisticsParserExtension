using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;
using StatisticsParser.Vsix.Options;

namespace StatisticsParser.Vsix.Updates
{
    internal static class UpdateCheckService
    {
        private static readonly object _stateLock = new object();

        public static Version GetCurrentVersion()
        {
            try
            {
                var attr = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyFileVersionAttribute>();
                if (attr != null && Version.TryParse(attr.Version, out var v))
                    return v;
            }
            catch { }

            if (Version.TryParse(Vsix.Version, out var fallback))
                return fallback;

            return new Version(0, 0, 0, 0);
        }

        public static bool IsDismissed(Version v)
        {
            if (v == null) return false;
            var state = LoadState();
            return !string.IsNullOrEmpty(state.DismissedVersion)
                && Version.TryParse(state.DismissedVersion, out var dismissed)
                && dismissed == v;
        }

        public static void Dismiss(Version v)
        {
            if (v == null) return;
            lock (_stateLock)
            {
                var state = UpdateStateStore.Load();
                state.DismissedVersion = v.ToString();
                UpdateStateStore.Save(state);
            }
        }

        public static async Task<UpdateCheckResult> CheckAsync(bool force, bool respectOptOut, CancellationToken ct)
        {
            UpdateLog.Info("CheckAsync start: force={0}, respectOptOut={1}", force, respectOptOut);
            try
            {
                if (respectOptOut && !StatisticsParserOptions.CheckForUpdates)
                {
                    UpdateLog.Info("Skipped — Check For Updates option is off");
                    return UpdateCheckResult.Disabled();
                }

                UpdateState state = LoadState();

                bool throttled = !force
                    && state.LastCheckUtc.HasValue
                    && (DateTime.UtcNow - state.LastCheckUtc.Value) < VsixDefaults.UpdateCheckThrottle;

                Version latestVersion = null;
                string latestUrl = null;
                string latestNotes = null;

                if (throttled
                    && Version.TryParse(state.LatestVersion, out var cached)
                    && !string.IsNullOrEmpty(state.LatestUrl))
                {
                    latestVersion = cached;
                    latestUrl = state.LatestUrl;
                    latestNotes = state.LatestNotes;
                    UpdateLog.Info("Using cached manifest from {0:o} (latest={1})", state.LastCheckUtc, latestVersion);
                }
                else
                {
                    UpdateLog.Info("Fetching manifest from {0}", VsixDefaults.ManifestUrl);
                    VersionManifest manifest = await FetchManifestAsync(ct).ConfigureAwait(false);
                    if (manifest == null
                        || string.IsNullOrEmpty(manifest.Version)
                        || !Version.TryParse(manifest.Version, out latestVersion))
                    {
                        UpdateLog.Warn(
                            "Manifest unusable: manifestNull={0}, rawVersion={1}",
                            manifest == null,
                            manifest == null ? "<null>" : (manifest.Version ?? "<null>"));
                        return force ? UpdateCheckResult.Failed() : UpdateCheckResult.UpToDate();
                    }

                    latestUrl = manifest.Url;
                    latestNotes = manifest.Notes;

                    lock (_stateLock)
                    {
                        var fresh = UpdateStateStore.Load();
                        fresh.LastCheckUtc = DateTime.UtcNow;
                        fresh.LatestVersion = latestVersion.ToString();
                        fresh.LatestUrl = latestUrl;
                        fresh.LatestNotes = latestNotes;
                        UpdateStateStore.Save(fresh);
                        UpdateLog.Info("State saved: latest={0}, lastCheck={1:o}", latestVersion, fresh.LastCheckUtc);
                    }
                }

                var current = GetCurrentVersion();
                if (latestVersion > current)
                {
                    UpdateLog.Info("Update available: current={0}, latest={1}", current, latestVersion);
                    return UpdateCheckResult.Available(new UpdateInfo(latestVersion, latestUrl, latestNotes));
                }

                UpdateLog.Info("Up to date: current={0}, latest={1}", current, latestVersion);
                return UpdateCheckResult.UpToDate();
            }
            catch (Exception ex)
            {
                UpdateLog.ErrorEx(ex, "CheckAsync threw");
                return UpdateCheckResult.Failed();
            }
        }

        private static UpdateState LoadState()
        {
            lock (_stateLock)
            {
                return UpdateStateStore.Load();
            }
        }

        private static async Task<VersionManifest> FetchManifestAsync(CancellationToken ct)
        {
            try
            {
                // GitHub raw requires TLS 1.2; net48 may default to lower without this nudge.
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

                using (var handler = new HttpClientHandler())
                using (var client = new HttpClient(handler) { Timeout = VsixDefaults.UpdateRequestTimeout })
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd(VsixDefaults.UpdateCheckUserAgent + "/" + Vsix.Version);
                    using (var response = await client.GetAsync(VsixDefaults.ManifestUrl, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                        {
                            UpdateLog.Warn(
                                "Manifest HTTP {0} ({1}) from {2}",
                                (int)response.StatusCode,
                                response.StatusCode,
                                VsixDefaults.ManifestUrl);
                            return null;
                        }
                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var ms = new MemoryStream())
                        {
                            await stream.CopyToAsync(ms).ConfigureAwait(false);
                            ms.Position = 0;
                            var serializer = new DataContractJsonSerializer(typeof(VersionManifest));
                            return (VersionManifest)serializer.ReadObject(ms);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                UpdateLog.ErrorEx(ex, "Manifest fetch threw for {0}", VsixDefaults.ManifestUrl);
                return null;
            }
        }
    }
}
