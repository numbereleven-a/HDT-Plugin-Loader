using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Xml.Linq;
using HdtPluginHost.Diagnostics;

namespace HdtPluginHost.Config
{
    [DataContract]
    public sealed class PluginLoaderConfigData
    {
        [DataMember]
        public int SchemaVersion { get; set; } = 2;

        [DataMember]
        public bool ImportedLegacyPluginsXml { get; set; }

        [DataMember]
        public bool ImportedLegacyPluginSettingsV2 { get; set; }

        [DataMember]
        public bool AutoEnableNewPlugins { get; set; } = true;

        [DataMember]
        public List<PluginStateEntry> Plugins { get; set; } = new List<PluginStateEntry>();

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            AutoEnableNewPlugins = true;
            Plugins = new List<PluginStateEntry>();
        }
    }

    [DataContract]
    public sealed class PluginStateEntry
    {
        [DataMember]
        public string Id { get; set; } = string.Empty;

        [DataMember]
        public string FileName { get; set; } = string.Empty;

        [DataMember]
        public string Name { get; set; } = string.Empty;

        [DataMember]
        public bool Enabled { get; set; } = true;

        [DataMember]
        public bool UserModified { get; set; }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            Id = string.Empty;
            FileName = string.Empty;
            Name = string.Empty;
            Enabled = true;
        }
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

        public bool ResolveEnabledState(string pluginId, string fileName, string pluginName = null)
        {
            lock (_sync)
            {
                var entry = FindEntryLocked(pluginId, fileName, pluginName);
                if (entry != null)
                {
                    var dirty = false;
                    if (!string.Equals(entry.Id, pluginId, StringComparison.OrdinalIgnoreCase))
                    {
                        entry.Id = pluginId;
                        dirty = true;
                    }
                    if (!string.IsNullOrEmpty(fileName) && !string.Equals(entry.FileName, fileName, StringComparison.OrdinalIgnoreCase))
                    {
                        entry.FileName = fileName;
                        dirty = true;
                    }
                    if (!string.IsNullOrEmpty(pluginName) && !string.Equals(entry.Name, pluginName, StringComparison.OrdinalIgnoreCase))
                    {
                        entry.Name = pluginName;
                        dirty = true;
                    }
                    if (dirty)
                        SaveLocked();
                    return entry.Enabled;
                }

                var enabled = _data.AutoEnableNewPlugins;
                _data.Plugins.Add(new PluginStateEntry
                {
                    Id = pluginId,
                    FileName = fileName ?? string.Empty,
                    Name = pluginName ?? string.Empty,
                    Enabled = enabled,
                    UserModified = false
                });
                SaveLocked();
                return enabled;
            }
        }

        public void SetEnabledState(string pluginId, string fileName, bool enabled, string pluginName = null)
        {
            lock (_sync)
            {
                var entry = FindEntryLocked(pluginId, fileName, pluginName);
                if (entry == null)
                {
                    _data.Plugins.Add(new PluginStateEntry
                    {
                        Id = pluginId,
                        FileName = fileName ?? string.Empty,
                        Name = pluginName ?? string.Empty,
                        Enabled = enabled,
                        UserModified = true
                    });
                }
                else
                {
                    entry.Id = pluginId;
                    entry.FileName = fileName ?? string.Empty;
                    if (!string.IsNullOrEmpty(pluginName))
                        entry.Name = pluginName;
                    entry.Enabled = enabled;
                    entry.UserModified = true;
                }

                SaveLocked();
            }
        }

        private PluginStateEntry FindEntryLocked(string pluginId, string fileName, string pluginName)
        {
            if (_data.Plugins == null)
                _data.Plugins = new List<PluginStateEntry>();

            // 1. Exact PluginId match
            for (var i = 0; i < _data.Plugins.Count; i++)
            {
                var p = _data.Plugins[i];
                if (string.Equals(p.Id, pluginId, StringComparison.OrdinalIgnoreCase))
                    return p;
            }

            // 2. Imported legacy placeholder (empty Id) matching FileName + Name (for multi-plugin DLLs)
            if (!string.IsNullOrEmpty(fileName) && !string.IsNullOrEmpty(pluginName))
            {
                for (var i = 0; i < _data.Plugins.Count; i++)
                {
                    var p = _data.Plugins[i];
                    if (string.IsNullOrEmpty(p.Id)
                        && string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(p.Name, pluginName, StringComparison.OrdinalIgnoreCase))
                        return p;
                }
            }

            // 3. Imported legacy placeholder (empty Id) matching FileName (when Name was absent or single-plugin DLL)
            if (!string.IsNullOrEmpty(fileName))
            {
                for (var i = 0; i < _data.Plugins.Count; i++)
                {
                    var p = _data.Plugins[i];
                    if (string.IsNullOrEmpty(p.Id)
                        && string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase)
                        && (string.IsNullOrEmpty(p.Name) || string.IsNullOrEmpty(pluginName)))
                        return p;
                }

                // Fallback when legacy Name changed slightly between versions for a single-plugin DLL
                var singleByFile = _data.Plugins
                    .Where(p => string.IsNullOrEmpty(p.Id) && string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (singleByFile.Count == 1)
                    return singleByFile[0];
            }

            return null;
        }

        private PluginLoaderConfigData LoadOrCreate()
        {
            PluginLoaderConfigData loaded = null;
            var fileExisted = File.Exists(_configPath);
            if (fileExisted)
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
                loaded = new PluginLoaderConfigData { SchemaVersion = 2 };

            if (loaded.Plugins == null)
                loaded.Plugins = new List<PluginStateEntry>();

            var needsV2Migration = !loaded.ImportedLegacyPluginSettingsV2 || loaded.SchemaVersion < 2;
            if (needsV2Migration)
            {
                var upgradingFromV1 = fileExisted && loaded.ImportedLegacyPluginsXml && loaded.SchemaVersion < 2;
                TryImportLegacyPluginsXml(loaded, upgradingFromV1);
                loaded.SchemaVersion = 2;
                loaded.ImportedLegacyPluginsXml = true;
                loaded.ImportedLegacyPluginSettingsV2 = true;
                _data = loaded;
                SaveLocked();
            }

            return loaded;
        }

        private void TryImportLegacyPluginsXml(PluginLoaderConfigData target, bool upgradingFromV1)
        {
            if (string.IsNullOrWhiteSpace(_legacyPluginsXmlPath) || !File.Exists(_legacyPluginsXmlPath))
                return;

            try
            {
                var doc = XDocument.Load(_legacyPluginsXmlPath);
                // HDT's XmlSerializer writes <ArrayOfPluginSettings><PluginSettings>...</PluginSettings></ArrayOfPluginSettings>;
                // also support legacy/custom <Plugin> element names for backwards compatibility.
                var pluginElements = doc.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "PluginSettings", StringComparison.Ordinal)
                             || string.Equals(e.Name.LocalName, "Plugin", StringComparison.Ordinal))
                    .Where(e => e.Element("FileName") != null || e.Element("IsEnabled") != null)
                    .ToList();

                var imported = 0;
                var updated = 0;
                foreach (var el in pluginElements)
                {
                    var rawFileName = ((string)el.Element("FileName") ?? string.Empty).Trim();
                    var fileName = ExtractFileName(rawFileName);
                    var legacyName = ((string)el.Element("Name") ?? string.Empty).Trim();
                    var isEnabledRaw = ((string)el.Element("IsEnabled") ?? string.Empty).Trim();
                    if (string.IsNullOrWhiteSpace(fileName))
                        continue;

                    var isEnabled = !string.Equals(isEnabledRaw, "false", StringComparison.OrdinalIgnoreCase);

                    var matches = FindMatchingEntriesForLegacyImport(target.Plugins, fileName, legacyName);
                    if (matches.Count == 0)
                    {
                        target.Plugins.Add(new PluginStateEntry
                        {
                            Id = string.Empty,
                            FileName = fileName,
                            Name = legacyName,
                            Enabled = isEnabled,
                            UserModified = false
                        });
                        imported++;
                        continue;
                    }

                    // When upgrading from schema v1 (where ArrayOfPluginSettings/PluginSettings was skipped),
                    // reconcile previously auto-enabled entries with legacy IsEnabled=false while strictly
                    // preserving any manual user toggles (UserModified=true or already disabled in v1).
                    if (upgradingFromV1 && !isEnabled)
                    {
                        foreach (var existing in matches)
                        {
                            if (!existing.UserModified && existing.Enabled)
                            {
                                existing.Enabled = false;
                                if (string.IsNullOrEmpty(existing.Name) && !string.IsNullOrEmpty(legacyName))
                                    existing.Name = legacyName;
                                updated++;
                            }
                        }
                    }
                }

                if (imported > 0 || updated > 0)
                    HostLogger.Info("Imported legacy plugins.xml states (added=" + imported + ", reconciled=" + updated + ").");
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to import legacy plugins.xml (ignored).", ex);
            }
        }

        private static List<PluginStateEntry> FindMatchingEntriesForLegacyImport(
            List<PluginStateEntry> entries,
            string fileName,
            string legacyName)
        {
            if (!string.IsNullOrEmpty(legacyName))
            {
                var exactNameMatches = entries
                    .Where(p => string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase)
                             && string.Equals(p.Name, legacyName, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (exactNameMatches.Count > 0)
                    return exactNameMatches;

                // In schema v1, Name was not stored on entries; match by Id suffix or FileName if unambiguous.
                var idMatches = entries
                    .Where(p => string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase)
                             && string.IsNullOrEmpty(p.Name)
                             && !string.IsNullOrEmpty(p.Id)
                             && p.Id.IndexOf(legacyName.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();
                if (idMatches.Count > 0)
                    return idMatches;
            }

            var fallback = entries
                .Where(p => string.Equals(p.FileName, fileName, StringComparison.OrdinalIgnoreCase)
                         && (string.IsNullOrEmpty(legacyName) || string.IsNullOrEmpty(p.Name)))
                .ToList();

            if (!string.IsNullOrEmpty(legacyName) && fallback.Count != 1)
                return new List<PluginStateEntry>();

            return fallback;
        }

        private static string ExtractFileName(string rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                return string.Empty;

            var normalized = rawPath.Replace('/', '\\');
            return Path.GetFileName(normalized);
        }

        private void SaveLocked()
        {
            string tempPath = null;
            try
            {
                var dir = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                tempPath = _configPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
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
                if (!string.IsNullOrEmpty(tempPath))
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                }
                HostLogger.Error("Failed to save plugin loader config.", ex);
            }
        }
    }
}
