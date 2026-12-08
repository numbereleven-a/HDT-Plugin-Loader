using System;
using System.IO;
using System.Reflection;
using System.Windows.Controls;
using Hearthstone_Deck_Tracker.Plugins;

namespace HdtPluginHost.Runtime
{
    public sealed class PluginRecord
    {
        public string PluginId { get; set; } = string.Empty;
        public string SourcePath { get; set; } = string.Empty;
        public string LoadedPath { get; set; } = string.Empty;
        public string SourceDirectory => string.IsNullOrEmpty(SourcePath) ? string.Empty : Path.GetDirectoryName(SourcePath) ?? string.Empty;
        public string FileName => string.IsNullOrEmpty(SourcePath) ? string.Empty : Path.GetFileName(SourcePath);
        public string PluginTypeName { get; set; } = string.Empty;

        public IPlugin Instance { get; set; }
        public Assembly Assembly { get; set; }
        public MenuItem MenuItem { get; set; }

        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Author { get; set; } = string.Empty;
        public string ButtonText { get; set; } = "Settings";
        public Version Version { get; set; }

        private volatile bool _isEnabled;
        private volatile bool _isLoaded;

        public bool IsEnabled
        {
            get => _isEnabled;
            set => _isEnabled = value;
        }

        public bool IsLoaded
        {
            get => _isLoaded;
            set => _isLoaded = value;
        }

        internal int LoadGeneration { get; set; }
        public bool WasRewritten { get; set; }
        public string LastError { get; set; } = string.Empty;

        public string DisplayVersion => Version != null ? Version.ToString() : "0.0";

        public void RefreshMetadataFromInstance()
        {
            if (Instance == null)
                return;

            Name = SafeRead(() => Instance.Name, Path.GetFileNameWithoutExtension(SourcePath));
            Description = SafeRead(() => Instance.Description, string.Empty);
            Author = SafeRead(() => Instance.Author, string.Empty);
            ButtonText = SafeRead(() => Instance.ButtonText, "Settings");
            if (string.IsNullOrWhiteSpace(ButtonText))
                ButtonText = "Settings";
            Version = SafeRead(() => Instance.Version, null);
        }

        public MenuItem SafeGetMenuItem()
        {
            if (Instance == null)
                return null;

            try
            {
                MenuItem = Instance.MenuItem;
                return MenuItem;
            }
            catch
            {
                return MenuItem;
            }
        }

        private static T SafeRead<T>(Func<T> getter, T fallback)
        {
            try
            {
                var value = getter();
                return value != null ? value : fallback;
            }
            catch
            {
                return fallback;
            }
        }
    }
}
