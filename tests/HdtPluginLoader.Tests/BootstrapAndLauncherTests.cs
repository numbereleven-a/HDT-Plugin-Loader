using System;
using System.IO;
using HdtPluginBootstrap;
using HdtPluginLoader.Core;
using Xunit;

namespace HdtPluginLoader.Tests
{
    public sealed class BootstrapAndLauncherTests : IDisposable
    {
        private readonly string _tempRoot;

        public BootstrapAndLauncherTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "HdtLauncherTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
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
        public void PluginAppDomainManager_ClearsAppDomainEnvVarsImmediately()
        {
            var expectedDir = Path.Combine(_tempRoot, "loader");
            Environment.SetEnvironmentVariable(PluginAppDomainManager.EnvAppDomainAsm, "HdtPluginBootstrap");
            Environment.SetEnvironmentVariable(PluginAppDomainManager.EnvAppDomainType, "HdtPluginBootstrap.PluginAppDomainManager");
            Environment.SetEnvironmentVariable(PluginAppDomainManager.EnvLoaderDir, expectedDir);

            var readDir = PluginAppDomainManager.ReadAndClearStartupEnvironment();

            Assert.Equal(expectedDir, readDir);
            Assert.Null(Environment.GetEnvironmentVariable(PluginAppDomainManager.EnvAppDomainAsm));
            Assert.Null(Environment.GetEnvironmentVariable(PluginAppDomainManager.EnvAppDomainType));
            Assert.Null(Environment.GetEnvironmentVariable(PluginAppDomainManager.EnvLoaderDir));
        }

        [Fact]
        public void BootstrapStager_StagesRecoversAfterVelopackWipeAndCleansUp()
        {
            var loaderDir = Path.Combine(_tempRoot, "loader");
            var hdtCurrentDir = Path.Combine(_tempRoot, "hdt", "current");
            Directory.CreateDirectory(loaderDir);
            Directory.CreateDirectory(hdtCurrentDir);

            var bootstrapSrc = Path.Combine(loaderDir, BootstrapStager.BootstrapFileName);
            var hdtExe = Path.Combine(hdtCurrentDir, "HearthstoneDeckTracker.exe");
            File.WriteAllBytes(bootstrapSrc, new byte[] { 1, 2, 3, 4, 5 });
            File.WriteAllBytes(hdtExe, new byte[] { 0x4D, 0x5A });

            // 1. Initial stage
            var s1 = BootstrapStager.EnsureStaged(loaderDir, hdtExe);
            Assert.True(s1.Success);
            Assert.True(s1.CopiedNewFile);
            Assert.True(File.Exists(s1.StagedPath));

            // 2. Identical hash -> no copy needed
            var s2 = BootstrapStager.EnsureStaged(loaderDir, hdtExe);
            Assert.True(s2.Success);
            Assert.False(s2.CopiedNewFile);

            // 3. Simulate Velopack wiping current\
            File.Delete(s1.StagedPath);
            var s3 = BootstrapStager.EnsureStaged(loaderDir, hdtExe);
            Assert.True(s3.Success);
            Assert.True(s3.CopiedNewFile);

            // 4. Updated bootstrap bytes -> overwrites staged file
            File.WriteAllBytes(bootstrapSrc, new byte[] { 9, 8, 7, 6 });
            var s4 = BootstrapStager.EnsureStaged(loaderDir, hdtExe);
            Assert.True(s4.Success);
            Assert.True(s4.CopiedNewFile);
            Assert.Equal(new byte[] { 9, 8, 7, 6 }, File.ReadAllBytes(s4.StagedPath));

            // 5. Uninstall removes staged DLL cleanly
            Assert.True(BootstrapStager.RemoveStaged(hdtExe, out var err));
            Assert.Equal(string.Empty, err);
            Assert.False(File.Exists(s4.StagedPath));

            // 6. StartInfo sets scoped env vars & builds valid Unicode environment block
            var psi = BootstrapStager.BuildHdtStartInfo(hdtExe, loaderDir);
            Assert.False(psi.UseShellExecute);
            Assert.Equal(PluginAppDomainManager.BootstrapAssemblyName, psi.EnvironmentVariables[PluginAppDomainManager.EnvAppDomainAsm]);
            Assert.Equal(PluginAppDomainManager.BootstrapTypeName, psi.EnvironmentVariables[PluginAppDomainManager.EnvAppDomainType]);
            Assert.Equal(Path.GetFullPath(loaderDir), psi.EnvironmentVariables[PluginAppDomainManager.EnvLoaderDir]);

            var envBlockBytes = BootstrapStager.BuildUnicodeEnvironmentBlock(psi.EnvironmentVariables);
            var envBlockStr = System.Text.Encoding.Unicode.GetString(envBlockBytes);
            Assert.EndsWith("\0\0", envBlockStr);
            Assert.Contains(PluginAppDomainManager.EnvAppDomainAsm + "=" + PluginAppDomainManager.BootstrapAssemblyName + "\0", envBlockStr, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(PluginAppDomainManager.EnvLoaderDir + "=" + Path.GetFullPath(loaderDir) + "\0", envBlockStr, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void HdtLocator_FindsVelopackCurrentAndFallsBackToLegacyAppFolder()
        {
            var fakeLocalAppData = Path.Combine(_tempRoot, "LocalAppData");
            var legacyExe = Path.Combine(fakeLocalAppData, "HearthstoneDeckTracker", "app-1.50.0", "HearthstoneDeckTracker.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(legacyExe));
            File.WriteAllBytes(legacyExe, new byte[] { 0x4D, 0x5A });

            Assert.Equal(legacyExe, HdtLocator.FindInstalledExePath(null, fakeLocalAppData));

            var currentExe = Path.Combine(fakeLocalAppData, "HearthstoneDeckTracker", "current", "HearthstoneDeckTracker.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(currentExe));
            File.WriteAllBytes(currentExe, new byte[] { 0x4D, 0x5A });

            Assert.Equal(currentExe, HdtLocator.FindInstalledExePath(null, fakeLocalAppData));
        }

        [Theory]
        [InlineData(new string[0], LauncherAction.QuickLaunch)]
        [InlineData(new[] { "--settings" }, LauncherAction.ShowSettings)]
        [InlineData(new[] { "/ui" }, LauncherAction.ShowSettings)]
        [InlineData(new[] { "--restart" }, LauncherAction.RestartWithPlugins)]
        [InlineData(new[] { "--manage" }, LauncherAction.ManagePlugins)]
        [InlineData(new[] { "--uninstall" }, LauncherAction.Uninstall)]
        public void LauncherCli_ParsesExpectedAction(string[] args, LauncherAction expected)
        {
            Assert.Equal(expected, LauncherCli.Parse(args));
        }

        [Fact]
        public void UpdateChecker_ParsesReleaseTags()
        {
            Assert.True(UpdateChecker.TryParseVersion("v1.2.3", out var v1));
            Assert.True(UpdateChecker.TryParseVersion("1.3.0", out var v2));
            Assert.True(v2 > v1);
            Assert.False(UpdateChecker.TryParseVersion("invalid", out _));
        }

        [Fact]
        public void MenuInjector_IgnoresBubbledChildSubmenuOpenedEvents()
        {
            var rootMenu = new object();
            var childPluginSubmenu = new object();

            Assert.False(HdtPluginHost.UI.HdtMenuInjector.ShouldRebuildOnSubmenuOpened(rootMenu, childPluginSubmenu, menuDirty: true));
            Assert.False(HdtPluginHost.UI.HdtMenuInjector.ShouldRebuildOnSubmenuOpened(rootMenu, rootMenu, menuDirty: false));
            Assert.True(HdtPluginHost.UI.HdtMenuInjector.ShouldRebuildOnSubmenuOpened(rootMenu, rootMenu, menuDirty: true));
        }

        [Fact]
        public void LauncherSettings_RoundTripsJson()
        {
            var path = Path.Combine(_tempRoot, "settings.json");
            var settings = new LauncherSettings
            {
                CustomHdtExePath = @"C:\Example\HearthstoneDeckTracker.exe",
                AutoRestartIfRunningWithoutLoader = true,
                CheckForUpdates = false,
                Language = "ru"
            };
            settings.Save(path);

            var loaded = LauncherSettings.Load(path);
            Assert.Equal(settings.CustomHdtExePath, loaded.CustomHdtExePath);
            Assert.True(loaded.AutoRestartIfRunningWithoutLoader);
            Assert.False(loaded.CheckForUpdates);
            Assert.Equal("ru", loaded.Language);
        }
    }
}
