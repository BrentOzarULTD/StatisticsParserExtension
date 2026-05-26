using System;

namespace StatisticsParser.Vsix
{
    internal static class VsixDefaults
    {
        // Mutable on purpose: tests / manual verification override at runtime.
        // Default points at the published manifest on GitHub's raw CDN (Option B — avoids the rate-limited GitHub API).
        public static string ManifestUrl =
#if DEBUG
            "https://raw.githubusercontent.com/BrentOzarULTD/StatisticsParserExtension/dev/latest-version.json";
#else
            "https://raw.githubusercontent.com/BrentOzarULTD/StatisticsParserExtension/main/latest-version.json";
#endif

        public const string ReleasesLatestUrl = "https://github.com/BrentOzarULTD/StatisticsParserExtension/releases/latest";

        // Uri-typed sibling for XAML {x:Static} bindings — NavigateUri can't bind to a string.
        public static readonly Uri ReleasesLatestUri = new Uri(ReleasesLatestUrl, UriKind.Absolute);

        public static readonly TimeSpan UpdateCheckThrottle =
#if DEBUG
            TimeSpan.FromMinutes(2);
#else
            TimeSpan.FromHours(24);
#endif

        public static readonly TimeSpan UpdateRequestTimeout = TimeSpan.FromSeconds(8);

        public const string UpdateCheckUserAgent = "StatisticsParser-Vsix";

        public const string AppDataFolderName =
#if DEBUG
            "StatisticsParserSSMSExtension.Debug";
#else
            "StatisticsParserSSMSExtension";
#endif

        public const string UpdateStateFileName = "update-state.json";
    }
}
