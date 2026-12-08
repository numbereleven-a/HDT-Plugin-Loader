using System;
using System.IO;
using HdtPluginHost.Config;
using Xunit;

namespace HdtPluginLoader.Tests
{
    [Collection(SharedRuntimeStateCollection.Name)]
    public sealed class PluginConfigStoreTests : IDisposable
    {
        private readonly string _tempRoot;
        private readonly string _prevLogPath;

        public PluginConfigStoreTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "HdtPluginConfigTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
            _prevLogPath = HdtPluginHost.Diagnostics.HostLogger.LogFilePath;
            HdtPluginHost.Diagnostics.HostLogger.LogFilePath = Path.Combine(_tempRoot, "test-host.log");
        }

        public void Dispose()
        {
            HdtPluginHost.Diagnostics.HostLogger.LogFilePath = _prevLogPath;
            try
            {
                if (Directory.Exists(_tempRoot))
                    Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Ignore cleanup failure.
            }
        }

        [Fact]
        public void ConfigStore_ImportsHdtArrayOfPluginSettingsFormatWithoutModifyingIt()
        {
            var configPath = Path.Combine(_tempRoot, "hdt-plugin-loader.json");
            var legacyXmlPath = Path.Combine(_tempRoot, "plugins.xml");
            const string hdtXml =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<ArrayOfPluginSettings xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
                "<PluginSettings><FileName>Plugins\\ShowPing.dll</FileName><IsEnabled>false</IsEnabled><Name>ShowPing</Name></PluginSettings>" +
                "<PluginSettings><FileName>Plugins\\TurnWarning.dll</FileName><IsEnabled>true</IsEnabled><Name>TurnWarning</Name></PluginSettings>" +
                "</ArrayOfPluginSettings>";
            File.WriteAllText(legacyXmlPath, hdtXml);

            var store = new PluginConfigStore(configPath, legacyXmlPath);

            Assert.False(store.ResolveEnabledState("ShowPing.dll|ShowPing.ShowPingPlugin", "ShowPing.dll", "ShowPing"));
            Assert.True(store.ResolveEnabledState("TurnWarning.dll|TurnWarning.TurnWarningPlugin", "TurnWarning.dll", "TurnWarning"));
            Assert.True(store.ResolveEnabledState("BrandNew.dll|BrandNew.Plugin", "BrandNew.dll", "BrandNew"));
            Assert.Equal(hdtXml, File.ReadAllText(legacyXmlPath));

            // Manual toggle persists across reloads and is never overwritten by legacy XML.
            store.SetEnabledState("ShowPing.dll|ShowPing.ShowPingPlugin", "ShowPing.dll", true, "ShowPing");
            store.SetEnabledState("TurnWarning.dll|TurnWarning.TurnWarningPlugin", "TurnWarning.dll", false, "TurnWarning");
            var reloaded = new PluginConfigStore(configPath, legacyXmlPath);
            Assert.True(reloaded.ResolveEnabledState("ShowPing.dll|ShowPing.ShowPingPlugin", "ShowPing.dll", "ShowPing"));
            Assert.False(reloaded.ResolveEnabledState("TurnWarning.dll|TurnWarning.TurnWarningPlugin", "TurnWarning.dll", "TurnWarning"));
        }

        [Fact]
        public void ConfigStore_ReconcilesV1UpgradesWhilePreservingManualDisables()
        {
            var configPath = Path.Combine(_tempRoot, "hdt-plugin-loader.json");
            var legacyXmlPath = Path.Combine(_tempRoot, "plugins.xml");

            // HDT plugins.xml had ShowPing disabled and TurnWarning enabled.
            const string hdtXml =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<ArrayOfPluginSettings>" +
                "<PluginSettings><FileName>Plugins\\ShowPing.dll</FileName><IsEnabled>false</IsEnabled><Name>ShowPing</Name></PluginSettings>" +
                "<PluginSettings><FileName>Plugins\\TurnWarning.dll</FileName><IsEnabled>true</IsEnabled><Name>TurnWarning</Name></PluginSettings>" +
                "</ArrayOfPluginSettings>";
            File.WriteAllText(legacyXmlPath, hdtXml);

            // Simulate v1.0.0 config where ImportedLegacyPluginsXml=true erroneously auto-enabled ShowPing,
            // while the user manually disabled TurnWarning in v1.0.0.
            const string v1Json =
                "{\"AutoEnableNewPlugins\":true,\"ImportedLegacyPluginsXml\":true,\"SchemaVersion\":1,\"Plugins\":[" +
                "{\"Enabled\":true,\"FileName\":\"ShowPing.dll\",\"Id\":\"ShowPing.dll|ShowPing.ShowPingPlugin\"}," +
                "{\"Enabled\":false,\"FileName\":\"TurnWarning.dll\",\"Id\":\"TurnWarning.dll|TurnWarning.TurnWarningPlugin\"}" +
                "]}";
            File.WriteAllText(configPath, v1Json);

            var upgraded = new PluginConfigStore(configPath, legacyXmlPath);

            // ShowPing was auto-enabled by buggy v1 import -> reconciled back to false from plugins.xml.
            Assert.False(upgraded.ResolveEnabledState("ShowPing.dll|ShowPing.ShowPingPlugin", "ShowPing.dll", "ShowPing"));
            // TurnWarning was manually disabled in v1 -> must stay false even though plugins.xml had true.
            Assert.False(upgraded.ResolveEnabledState("TurnWarning.dll|TurnWarning.TurnWarningPlugin", "TurnWarning.dll", "TurnWarning"));

            // If user now manually re-enables ShowPing, subsequent reloads preserve it.
            upgraded.SetEnabledState("ShowPing.dll|ShowPing.ShowPingPlugin", "ShowPing.dll", true, "ShowPing");
            var reloaded = new PluginConfigStore(configPath, legacyXmlPath);
            Assert.True(reloaded.ResolveEnabledState("ShowPing.dll|ShowPing.ShowPingPlugin", "ShowPing.dll", "ShowPing"));
        }

        [Fact]
        public void ConfigStore_StillSupportsLegacyPluginElementName()
        {
            var configPath = Path.Combine(_tempRoot, "hdt-plugin-loader.json");
            var legacyXmlPath = Path.Combine(_tempRoot, "plugins.xml");
            const string legacyXml =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<PluginSettings><Plugins>" +
                "<Plugin><FileName>Plugins\\Disabled.dll</FileName><IsEnabled>false</IsEnabled></Plugin>" +
                "</Plugins></PluginSettings>";
            File.WriteAllText(legacyXmlPath, legacyXml);

            var store = new PluginConfigStore(configPath, legacyXmlPath);
            Assert.False(store.ResolveEnabledState("Disabled.dll|Disabled.Plugin", "Disabled.dll"));
        }

        [Fact]
        public void ConfigStore_RecoversFromCorruptJson()
        {
            var configPath = Path.Combine(_tempRoot, "hdt-plugin-loader.json");
            File.WriteAllText(configPath, "{ not valid json !!!");

            var store = new PluginConfigStore(configPath, Path.Combine(_tempRoot, "missing.xml"));
            Assert.True(store.ResolveEnabledState("Sample.dll|Sample.Plugin", "Sample.dll"));
        }
    }
}
