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
        // Override for tests / local manual verification. Default points at the published manifest
        // on GitHub's raw CDN (Option B — avoids the rate-limited GitHub API).
        public static string ManifestUrl =
            "https://raw.githubusercontent.com/BrentOzarULTD/StatisticsParserExtension/main/latest-version.json";

        private static readonly TimeSpan ThrottleInterval = TimeSpan.FromHours(24);
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
        private const string UserAgent = "StatisticsParser-Vsix";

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
            try
            {
                if (respectOptOut && !StatisticsParserOptions.CheckForUpdates)
                    return UpdateCheckResult.Disabled();

                UpdateState state = LoadState();

                bool throttled = !force
                    && state.LastCheckUtc.HasValue
                    && (DateTime.UtcNow - state.LastCheckUtc.Value) < ThrottleInterval;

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
                }
                else
                {
                    VersionManifest manifest = await FetchManifestAsync(ct).ConfigureAwait(false);
                    if (manifest == null
                        || string.IsNullOrEmpty(manifest.Version)
                        || !Version.TryParse(manifest.Version, out latestVersion))
                    {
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
                    }
                }

                var current = GetCurrentVersion();
                if (latestVersion > current)
                    return UpdateCheckResult.Available(new UpdateInfo(latestVersion, latestUrl, latestNotes));

                return UpdateCheckResult.UpToDate();
            }
            catch
            {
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
                using (var client = new HttpClient(handler) { Timeout = RequestTimeout })
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent + "/" + Vsix.Version);
                    using (var response = await client.GetAsync(ManifestUrl, ct).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode) return null;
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
            catch
            {
                return null;
            }
        }
    }
}
