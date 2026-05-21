using System;

namespace StatisticsParser.Vsix.Updates
{
    public sealed class UpdateInfo
    {
        public UpdateInfo(Version version, string url, string notes)
        {
            Version = version;
            Url = url;
            Notes = notes;
        }

        public Version Version { get; }
        public string Url { get; }
        public string Notes { get; }
    }
}
