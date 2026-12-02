using System;
using System.IO;
using HdtPluginHost.Config;
using Xunit;

namespace HdtPluginLoader.Tests
{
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
        public void ConfigStore_ImportsLegacyPluginsXmlOnceWithoutModifyingIt()
        {
            var configPath = Path.Combine(_tempRoot, "hdt-plugin-loader.json");
            var legacyXmlPath = Path.Combine(_tempRoot, "plugins.xml");
            const string legacyXml =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                "<PluginSettings><Plugins>" +
                "<Plugin><FileName>Plugins\\ShowPing.dll</FileName><IsEnabled>false</IsEnabled></Plugin>" +
                "<Plugin><FileName>Plugins\\TurnWarning.dll</FileName><IsEnabled>true</IsEnabled></Plugin>" +
                "</Plugins></PluginSettings>";
            File.WriteAllText(legacyXmlPath, legacyXml);

            var store = new PluginConfigStore(configPath, legacyXmlPath);

            Assert.False(store.ResolveEnabledState("ShowPing.dll|ShowPing.ShowPingPlugin", "ShowPing.dll"));
            Assert.True(store.ResolveEnabledState("TurnWarning.dll|TurnWarning.TurnWarningPlugin", "TurnWarning.dll"));
            Assert.True(store.ResolveEnabledState("BrandNew.dll|BrandNew.Plugin", "BrandNew.dll"));
            Assert.Equal(legacyXml, File.ReadAllText(legacyXmlPath));

            // Toggle and verify persistence across reloads.
            store.SetEnabledState("TurnWarning.dll|TurnWarning.TurnWarningPlugin", "TurnWarning.dll", false);
            var reloaded = new PluginConfigStore(configPath, legacyXmlPath);
            Assert.False(reloaded.ResolveEnabledState("TurnWarning.dll|TurnWarning.TurnWarningPlugin", "TurnWarning.dll"));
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
