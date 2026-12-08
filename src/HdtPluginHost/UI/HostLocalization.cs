using System;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace HdtPluginHost.UI
{
    internal static class HostLocalization
    {
        [DataContract]
        private sealed class PartialLauncherSettings
        {
            [DataMember]
            public string Language { get; set; }

            [DataMember]
            public bool AutoReattachAfterHdtUpdate { get; set; } = true;

            [OnDeserializing]
            private void OnDeserializing(StreamingContext context)
            {
                AutoReattachAfterHdtUpdate = true;
            }
        }

        private static readonly object Sync = new object();
        private static readonly string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HDT-Plugin-Loader",
            "launcher-settings.json");

        private static DateTime _cachedWriteUtc = DateTime.MinValue;
        private static bool _cachedFileExisted;
        private static bool _cachedIsRussian = GetSystemIsRussian();
        private static bool _cachedAutoReattachAfterHdtUpdate = true;

        public static bool IsRussian
        {
            get
            {
                RefreshCacheLocked();
                return _cachedIsRussian;
            }
        }

        public static bool AutoReattachAfterHdtUpdate
        {
            get
            {
                RefreshCacheLocked();
                return _cachedAutoReattachAfterHdtUpdate;
            }
        }

        public static string T(string ru, string en) => IsRussian ? ru : en;

        private static void RefreshCacheLocked()
        {
            lock (Sync)
            {
                try
                {
                    var exists = File.Exists(SettingsPath);
                    if (!exists)
                    {
                        if (_cachedFileExisted)
                        {
                            _cachedFileExisted = false;
                            _cachedWriteUtc = DateTime.MinValue;
                            _cachedIsRussian = GetSystemIsRussian();
                            _cachedAutoReattachAfterHdtUpdate = true;
                        }
                        return;
                    }

                    var writeUtc = File.GetLastWriteTimeUtc(SettingsPath);
                    if (_cachedFileExisted && writeUtc == _cachedWriteUtc)
                        return;

                    PartialLauncherSettings parsed = null;
                    using (var fs = File.OpenRead(SettingsPath))
                    {
                        var ser = new DataContractJsonSerializer(typeof(PartialLauncherSettings));
                        parsed = ser.ReadObject(fs) as PartialLauncherSettings;
                    }

                    _cachedFileExisted = true;
                    _cachedWriteUtc = writeUtc;
                    _cachedIsRussian = ResolveLanguageFlag(parsed?.Language);
                    _cachedAutoReattachAfterHdtUpdate = parsed?.AutoReattachAfterHdtUpdate ?? true;
                }
                catch
                {
                    // Keep last known preferences.
                }
            }
        }

        internal static bool ResolveLanguageFlag(string languageSetting)
        {
            if (string.Equals(languageSetting, "ru", StringComparison.OrdinalIgnoreCase))
                return true;
            if (string.Equals(languageSetting, "en", StringComparison.OrdinalIgnoreCase))
                return false;
            return GetSystemIsRussian();
        }

        private static bool GetSystemIsRussian()
        {
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
                .Equals("ru", StringComparison.OrdinalIgnoreCase);
        }
    }
}
