using System;
using System.IO;
using System.Runtime.Serialization.Json;

namespace StatisticsParser.Vsix.Updates
{
    internal static class UpdateStateStore
    {
        private const string AppFolderName = "StatisticsParser";
        private const string StateFileName = "update-state.json";

        public static string StatePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppFolderName,
            StateFileName);

        public static UpdateState Load()
        {
            try
            {
                string path = StatePath;
                if (!File.Exists(path)) return new UpdateState();

                using (var fs = File.OpenRead(path))
                {
                    var serializer = new DataContractJsonSerializer(typeof(UpdateState));
                    return (UpdateState)serializer.ReadObject(fs) ?? new UpdateState();
                }
            }
            catch
            {
                return new UpdateState();
            }
        }

        public static void Save(UpdateState state)
        {
            if (state == null) return;
            try
            {
                string path = StatePath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                using (var fs = File.Create(path))
                {
                    var serializer = new DataContractJsonSerializer(typeof(UpdateState));
                    serializer.WriteObject(fs, state);
                }
            }
            catch
            {
                // Best-effort. Update notification is non-essential; never disrupt SSMS.
            }
        }
    }
}
