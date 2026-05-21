using System;
using System.Runtime.Serialization;

namespace StatisticsParser.Vsix.Updates
{
    [DataContract]
    public sealed class UpdateState
    {
        [DataMember(Name = "lastCheckUtc", EmitDefaultValue = false)]
        public DateTime? LastCheckUtc { get; set; }

        [DataMember(Name = "latestVersion", EmitDefaultValue = false)]
        public string LatestVersion { get; set; }

        [DataMember(Name = "latestUrl", EmitDefaultValue = false)]
        public string LatestUrl { get; set; }

        [DataMember(Name = "latestNotes", EmitDefaultValue = false)]
        public string LatestNotes { get; set; }

        [DataMember(Name = "dismissedVersion", EmitDefaultValue = false)]
        public string DismissedVersion { get; set; }
    }
}
