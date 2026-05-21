using System.Runtime.Serialization;

namespace StatisticsParser.Vsix.Updates
{
    [DataContract]
    public sealed class VersionManifest
    {
        [DataMember(Name = "version")]
        public string Version { get; set; }

        [DataMember(Name = "url")]
        public string Url { get; set; }

        [DataMember(Name = "notes")]
        public string Notes { get; set; }
    }
}
