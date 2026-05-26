using System;
using System.IO;
using System.Runtime.Serialization.Json;

namespace StatisticsParser.Vsix.Updates
{
    internal static class UpdateStateStore
    {
        public static string StatePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            VsixDefaults.AppDataFolderName,
            VsixDefaults.UpdateStateFileName);

        public static UpdateState Load()
        {
            string path = StatePath;
            try
            {
                if (!File.Exists(path)) return new UpdateState();

                using (var fs = File.OpenRead(path))
                {
                    var serializer = new DataContractJsonSerializer(typeof(UpdateState));
                    return (UpdateState)serializer.ReadObject(fs) ?? new UpdateState();
                }
            }
            catch (Exception ex)
            {
                UpdateLog.ErrorEx(ex, "UpdateStateStore.Load failed for {0}", path);
                return new UpdateState();
            }
        }

        public static void Save(UpdateState state)
        {
            if (state == null) return;
            string path = StatePath;
            try
            {
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                using (var fs = File.Create(path))
                {
                    var serializer = new DataContractJsonSerializer(typeof(UpdateState));
                    serializer.WriteObject(fs, state);
                }
            }
            catch (Exception ex)
            {
                // Best-effort. Update notification is non-essential; never disrupt SSMS.
                UpdateLog.ErrorEx(ex, "UpdateStateStore.Save failed for {0}", path);
            }
        }
    }
}
