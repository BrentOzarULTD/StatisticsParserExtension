using System;

namespace StatisticsParser.Vsix.Updates
{
    internal static class SafeUri
    {
        // Gates manifest-derived URLs before they reach Hyperlink.NavigateUri /
        // OpenSystemBrowser, which would otherwise honor file://, ms-msdt:,
        // javascript:, etc. — any scheme with a registered Windows handler.
        public static bool TryCreateHttp(string raw, out Uri uri)
        {
            if (!string.IsNullOrEmpty(raw)
                && Uri.TryCreate(raw, UriKind.Absolute, out uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return true;
            }
            uri = null;
            return false;
        }
    }
}
