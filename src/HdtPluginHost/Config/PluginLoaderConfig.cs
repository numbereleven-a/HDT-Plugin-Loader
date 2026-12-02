using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml.Linq;
using HdtPluginHost.Diagnostics;

namespace HdtPluginHost.Config
{
    [DataContract]
    public sealed class PluginLoaderConfigData
    {
        [DataMember]
        public int SchemaVersion { get; set; } = 1;

        [DataMember]
        public bool ImportedLegacyPluginsXml { get; set; }

        [DataMember]
        public bool AutoEnableNewPlugins { get; set; } = true;

        [DataMember]
        public List<PluginStateEntry> Plugins { get; set; } = new List<PluginStateEntry>();
    }

    [DataContract]
    public sealed class PluginStateEntry
    {
        [DataMember]
        public string Id { get; set; } = string.Empty;

        [DataMember]
        public string FileName { get; set; } = string.Empty;

        [DataMember]
        public bool Enabled { get; set; } = true;
    }

    public sealed class PluginConfigStore
    {
        private readonly object _sync = new object();
        private readonly string _configPath;
        private readonly string _legacyPluginsXmlPath;
        private PluginLoaderConfigData _data;

        public PluginConfigStore(string configPath = null, string legacyPluginsXmlPath = null)
        {
            var appDataHdt = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "HearthstoneDeckTracker");

            _configPath = string.IsNullOrWhiteSpace(configPath)
                ? Path.Combine(appDataHdt, "hdt-plugin-loader.json")
                : configPath;

            _legacyPluginsXmlPath = string.IsNullOrWhiteSpace(legacyPluginsXmlPath)
                ? Path.Combine(appDataHdt, "plugins.xml")
                : legacyPluginsXmlPath;

            _data = LoadOrCreate();
        }

        public string ConfigPath => _configPath;

        public bool AutoEnableNewPlugins
        {
            get
            {
                lock (_sync)
                    return _data.AutoEnableNewPlugins;
            }
            set
            {
                lock (_sync)
                {
                    _data.AutoEnableNewPlugins = value;
                    SaveLocked();
                }
            }
        }

        public bool ResolveEnabledState(string pluginId, string fileName)
        {
            lock (_sync)
            {
                var entry = FindEntryLocked(pluginId, fileName);
                if (entry != null)
                {
                    if (!string.Equals(entry.Id, pluginId, StringComparison.OrdinalIgnoreCase))
                    {
                        entry.Id = pluginId;
                        entry.FileName = fileName ?? string.Empty;
                        SaveLocked();
                    }
                    return entry.Enabled;
                }

                var enabled = _data.AutoEnableNewPlugins;
                _data.Plugins.Add(new PluginStateEntry
                {
                    Id = pluginId,
                    FileName = fileName ?? string.Empty,
                    Enabled = enabled
                });
                SaveLocked();
                return enabled;
            }
        }

        public void SetEnabledState(string pluginId, string fileName, bool enabled)
        {
            lock (_sync)
            {
                var entry = FindEntryLocked(pluginId, fileName);
                if (entry == null)
                {
                    _data.Plugins.Add(new PluginStateEntry
                    {
                        Id = pluginId,
                        FileName = fileName ?? string.Empty,
                        Enabled = enabled
                    });
                }
                else
                {
                    entry.Id = pluginId;
                    entry.FileName = fileName ?? string.Empty;
                    entry.Enabled = enabled;
                }

                SaveLocked();
            }
        }

        private PluginStateEntry FindEntryLocked(string pluginId, string fileName)
        {
            if (_data.Plugins == null)
                _data.Plugins = new List<PluginStateEntry>();

            for (var i = 0; i < _data.Plugins.Count; i++)
            {
                var p = _data.Plugins[i];
                if (string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase))
                    return p;
            }

            if (!string.IsNullOrEmpty(fileName))
            {
                for (var i = 0; i < _data.Plugins.Count; i++)
                {
                    var p = _data.Plugins[i];
                    if (string.IsNullOrEmpty(p.Id)
                        && string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase))
                        return p;
                }
            }

            return null;
        }

        private PluginLoaderConfigData LoadOrCreate()
        {
            PluginLoaderConfigData loaded = null;
            if (File.Exists(_configPath))
            {
                try
                {
                    using (var fs = File.OpenRead(_configPath))
                    {
                        var ser = new DataContractJsonSerializer(typeof(PluginLoaderConfigData));
                        loaded = ser.ReadObject(fs) as PluginLoaderConfigData;
                    }
                }
                catch (Exception ex)
                {
                    HostLogger.Error("Failed to read " + _configPath + "; using defaults.", ex);
                }
            }

            if (loaded == null)
                loaded = new PluginLoaderConfigData();

            if (loaded.Plugins == null)
                loaded.Plugins = new List<PluginStateEntry>();

            if (!loaded.ImportedLegacyPluginsXml)
            {
                TryImportLegacyPluginsXml(loaded);
                loaded.ImportedLegacyPluginsXml = true;
                _data = loaded;
                SaveLocked();
            }

            return loaded;
        }

        private void TryImportLegacyPluginsXml(PluginLoaderConfigData target)
        {
            if (string.IsNullOrWhiteSpace(_legacyPluginsXmlPath) || !File.Exists(_legacyPluginsXmlPath))
                return;

            try
            {
                var doc = XDocument.Load(_legacyPluginsXmlPath);
                var pluginElements = doc.Descendants("Plugin");
                var imported = 0;
                foreach (var el in pluginElements)
                {
                    var fileName = Path.GetFileName((string)el.Element("FileName") ?? string.Empty);
                    var isEnabledRaw = (string)el.Element("IsEnabled");
                    if (string.IsNullOrWhiteSpace(fileName))
                        continue;

                    var isEnabled = !string.Equals(isEnabledRaw, "false", StringComparison.OrdinalIgnoreCase);
                    var exists = false;
                    for (var i = 0; i < target.Plugins.Count; i++)
                    {
                        if (string.Equals(target.Plugins[i].FileName, fileName, StringComparison.OrdinalIgnoreCase))
                        {
                            exists = true;
                            break;
                        }
                    }

                    if (!exists)
                    {
                        target.Plugins.Add(new PluginStateEntry
                        {
                            Id = string.Empty,
                            FileName = fileName,
                            Enabled = isEnabled
                        });
                        imported++;
                    }
                }

                if (imported > 0)
                    HostLogger.Info("Imported " + imported + " plugin state entries from legacy plugins.xml.");
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to import legacy plugins.xml (ignored).", ex);
            }
        }

        private void SaveLocked()
        {
            try
            {
                var dir = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var tempPath = _configPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var ms = new MemoryStream())
                {
                    var ser = new DataContractJsonSerializer(typeof(PluginLoaderConfigData));
                    ser.WriteObject(ms, _data);
                    File.WriteAllBytes(tempPath, ms.ToArray());
                }

                if (File.Exists(_configPath))
                    File.Replace(tempPath, _configPath, null);
                else
                    File.Move(tempPath, _configPath);
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to save plugin loader config.", ex);
            }
        }
    }
}
