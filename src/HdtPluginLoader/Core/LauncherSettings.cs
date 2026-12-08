using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace HdtPluginLoader.Core
{
    [DataContract]
    public sealed class LauncherSettings
    {
        [DataMember]
        public string CustomHdtExePath { get; set; } = string.Empty;

        [DataMember]
        public bool AutoRestartIfRunningWithoutLoader { get; set; }

        [DataMember]
        public bool AutoReattachAfterHdtUpdate { get; set; } = true;

        [DataMember]
        public bool CheckHdtUpdatesOnLaunch { get; set; } = true;

        [DataMember]
        public bool CheckForUpdates { get; set; } = true;

        [DataMember]
        public string Language { get; set; } = string.Empty;

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            CustomHdtExePath = string.Empty;
            AutoReattachAfterHdtUpdate = true;
            CheckHdtUpdatesOnLaunch = true;
            CheckForUpdates = true;
            Language = string.Empty;
        }

        public static string DefaultPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HDT-Plugin-Loader",
            "launcher-settings.json");

        public static LauncherSettings Load(string path = null)
        {
            var filePath = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
            if (!File.Exists(filePath))
                return new LauncherSettings();

            try
            {
                using (var fs = File.OpenRead(filePath))
                {
                    var ser = new DataContractJsonSerializer(typeof(LauncherSettings));
                    return (ser.ReadObject(fs) as LauncherSettings) ?? new LauncherSettings();
                }
            }
            catch
            {
                return new LauncherSettings();
            }
        }

        public void Save(string path = null)
        {
            var filePath = string.IsNullOrWhiteSpace(path) ? DefaultPath : path;
            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tempPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var ms = new MemoryStream())
                {
                    var ser = new DataContractJsonSerializer(typeof(LauncherSettings));
                    ser.WriteObject(ms, this);
                    File.WriteAllBytes(tempPath, ms.ToArray());
                }

                if (File.Exists(filePath))
                    File.Replace(tempPath, filePath, null);
                else
                    File.Move(tempPath, filePath);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }
    }
}
