using System;
using System.IO;
using System.Runtime.InteropServices;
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
            Environment.SetEnvironmentVariable(PluginAppDomainManager.EnvSkipHdtUpdate, "1");

            var readDir = PluginAppDomainManager.ReadAndClearStartupEnvironment(out var skipUpdate);

            Assert.Equal(expectedDir, readDir);
            Assert.True(skipUpdate);
            Assert.Null(Environment.GetEnvironmentVariable(PluginAppDomainManager.EnvAppDomainAsm));
            Assert.Null(Environment.GetEnvironmentVariable(PluginAppDomainManager.EnvAppDomainType));
            Assert.Null(Environment.GetEnvironmentVariable(PluginAppDomainManager.EnvLoaderDir));
            Assert.Null(Environment.GetEnvironmentVariable(PluginAppDomainManager.EnvSkipHdtUpdate));
        }

        [Fact]
        public void LoaderFiles_RequireConsentOnceAndLeavePluginsBlocked()
        {
            CopyMarkedLoaderFiles();
            var plugin = Path.Combine(_tempRoot, "Plugins", BootstrapStager.HostFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(plugin));
            File.Copy(Path.Combine(_tempRoot, BootstrapStager.HostFileName), plugin);

            Assert.False(LoaderFileCheck.Prepare(_tempRoot, _ => false));
            Assert.True(LoaderFileCheck.Prepare(_tempRoot, names =>
            {
                Assert.Equal(BootstrapStager.RequiredFiles, names);
                return true;
            }));
            Assert.True(LoaderFileCheck.Prepare(_tempRoot, _ => throw new Exception("Unexpected second prompt")));
            Assert.Equal(3, GetPrivateProfileInt("ZoneTransfer", "ZoneId", 0, plugin + ":Zone.Identifier"));
        }

        [Fact]
        public void LoaderFiles_RejectMixedBuildBeforeUnblockingAnyFile()
        {
            CopyMarkedLoaderFiles();
            File.AppendAllText(Path.Combine(_tempRoot, BootstrapStager.CecilFileName), "changed");
            var error = Assert.Throws<InvalidDataException>(() =>
                LoaderFileCheck.Prepare(_tempRoot, _ => throw new Exception("Unexpected prompt")));
            Assert.Contains(BootstrapStager.CecilFileName, error.Message);
            var host = Path.Combine(_tempRoot, BootstrapStager.HostFileName);
            Assert.Equal(3, GetPrivateProfileInt("ZoneTransfer", "ZoneId", 0, host + ":Zone.Identifier"));
        }

        private void CopyMarkedLoaderFiles()
        {
            foreach (var name in BootstrapStager.RequiredFiles)
            {
                var path = Path.Combine(_tempRoot, name);
                File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name), path);
                Assert.True(WritePrivateProfileString("ZoneTransfer", "ZoneId", "3", path + ":Zone.Identifier"));
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool WritePrivateProfileString(string section, string key, string value, string file);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPrivateProfileInt(string section, string key, int fallback, string file);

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
        [InlineData("HearthstoneDeckTracker.exe")]
        [InlineData("Hearthstone Deck Tracker.exe")]
        [InlineData("app-1.59.7/HearthstoneDeckTracker.exe")]
        public async System.Threading.Tasks.Task HdtLocator_ResolvesVelopackStubsAndLegacyPaths(string selectedName)
        {
            var root = Path.Combine(_tempRoot, "Custom HDT");
            var selected = Path.Combine(root, selectedName);
            var current = Path.Combine(root, "current", "HearthstoneDeckTracker.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(selected));
            Directory.CreateDirectory(Path.GetDirectoryName(current));
            File.WriteAllText(selected, "stub");
            File.WriteAllText(current, "current");
            File.WriteAllText(Path.Combine(root, "Update.exe"), "updater");
            File.WriteAllText(Path.Combine(root, "current", "sq.version"), "<package><version>1.62.6</version></package>");

            Assert.Equal(current, HdtLocator.FindInstalledExePath(selected, _tempRoot));
            Assert.True(HdtUpdateService.TryGetVelopackLayout(selected, out var detectedRoot, out var updater, out var packages));
            Assert.Equal(root, detectedRoot);
            Assert.Equal(Path.Combine(root, "Update.exe"), updater);
            Assert.Equal(Path.Combine(root, "packages"), packages);
            var info = await HdtUpdateService.CheckForUpdateAsync(selected, feedUrl: null);
            Assert.False(info.RequiresInstaller);
            Assert.Equal("1.62.6", info.InstalledVersionText);
        }

        [Fact]
        public void HdtLocator_PrefersNewerLegacyVersionOverFolderTimestamp()
        {
            var root = Path.Combine(_tempRoot, "HearthstoneDeckTracker");
            var oldDir = Path.Combine(root, "app-1.59.7");
            var newDir = Path.Combine(root, "app-1.59.10");
            Directory.CreateDirectory(oldDir);
            Directory.CreateDirectory(newDir);
            const string file = "HearthstoneDeckTracker.exe";
            File.WriteAllText(Path.Combine(oldDir, file), "old");
            File.WriteAllText(Path.Combine(newDir, file), "new");
            Directory.SetLastWriteTimeUtc(newDir, DateTime.UtcNow.AddDays(-1));

            Assert.Equal(Path.Combine(newDir, file), HdtLocator.FindInstalledExePath(null, _tempRoot));
        }

        [Theory]
        [InlineData(new string[0], LauncherAction.QuickLaunch)]
        [InlineData(new[] { "--settings" }, LauncherAction.ShowSettings)]
        [InlineData(new[] { "/ui" }, LauncherAction.ShowSettings)]
        [InlineData(new[] { "--restart" }, LauncherAction.RestartWithPlugins)]
        [InlineData(new[] { "--manage" }, LauncherAction.ManagePlugins)]
        [InlineData(new[] { "--wait-update" }, LauncherAction.WaitForHdtUpdate)]
        [InlineData(new[] { "--uninstall" }, LauncherAction.Uninstall)]
        public void LauncherCli_ParsesExpectedAction(string[] args, LauncherAction expected)
        {
            Assert.Equal(expected, LauncherCli.Parse(args));
        }

        [Fact]
        public void LauncherCli_ParsesWaitUpdateOptionsAndUpdaterPaths()
        {
            var exePath = Path.Combine(_tempRoot, "HDT", "current", "HearthstoneDeckTracker.exe");
            var opts = LauncherCli.ParseOptions(new[] { "--wait-update", "--old-pid", "4321", "--hdt-exe", exePath });

            Assert.Equal(LauncherAction.WaitForHdtUpdate, opts.Action);
            Assert.Equal(4321, opts.OldPid);
            Assert.Equal(exePath, opts.HdtExePath);

            var updaterPaths = HdtLocator.GetExpectedUpdaterPaths(exePath);
            Assert.Contains(Path.Combine(_tempRoot, "HDT", "Update.exe"), updaterPaths, StringComparer.OrdinalIgnoreCase);
            Assert.Contains(Path.Combine(_tempRoot, "HDT", "current", "Update.exe"), updaterPaths, StringComparer.OrdinalIgnoreCase);
        }

        [Fact]
        public void UpdateChecker_ParsesReleaseTagsAndValidatesReleaseJson()
        {
            Assert.True(UpdateChecker.TryParseVersion("v1.2.3", out var v1));
            Assert.True(UpdateChecker.TryParseVersion("1.3.0", out var v2));
            Assert.True(v2 > v1);
            Assert.False(UpdateChecker.TryParseVersion("invalid", out _));

            // Nested author.html_url appears before top-level html_url -> must select top-level release URL.
            const string json =
                "{\"author\":{\"html_url\":\"https://github.com/author\"}," +
                "\"tag_name\":\"v1.2.0\"," +
                "\"html_url\":\"https://github.com/numbereleven-a/HDT-Plugin-Loader/releases/tag/v1.2.0\"}";
            var parsed = UpdateChecker.ParseLatestReleaseJson(json, new Version(1, 0, 2));
            Assert.True(parsed.UpdateAvailable);
            Assert.Equal("v1.2.0", parsed.LatestVersion);
            Assert.Equal("https://github.com/numbereleven-a/HDT-Plugin-Loader/releases/tag/v1.2.0", parsed.ReleaseUrl);

            var same = UpdateChecker.ParseLatestReleaseJson(json, new Version(1, 2));
            Assert.False(same.UpdateAvailable);
            Assert.Equal("v1.2.0", same.LatestVersion);
            var older = UpdateChecker.ParseLatestReleaseJson("{\"tag_name\":\"v1.2\"}", new Version(1, 2, 1));
            Assert.False(older.UpdateAvailable);
            Assert.Equal("v1.2", older.LatestVersion);
            Assert.Empty(UpdateChecker.ParseLatestReleaseJson("{}", v1).LatestVersion);

            // Unsafe non-GitHub / non-HTTPS release URL falls back safely.
            const string unsafeJson = "{\"tag_name\":\"v1.3.0\",\"html_url\":\"javascript:alert(1)\"}";
            var safeFallback = UpdateChecker.ParseLatestReleaseJson(unsafeJson, new Version(1, 0, 2));
            Assert.True(safeFallback.UpdateAvailable);
            Assert.Equal("https://github.com/numbereleven-a/HDT-Plugin-Loader/releases/latest", safeFallback.ReleaseUrl);
            Assert.False(UpdateChecker.IsSafeReleaseUrl("http://github.com/foo/bar"));
            Assert.False(UpdateChecker.IsSafeReleaseUrl("https://evil.example/releases"));
            Assert.True(UpdateChecker.IsSafeReleaseUrl("https://github.com/numbereleven-a/HDT-Plugin-Loader/releases/latest"));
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

        [Theory]
        [InlineData("app-1.59.7")]
        [InlineData("")]
        public async System.Threading.Tasks.Task HdtUpdateService_RequiresInstallerForSquirrel(string folder)
        {
            var root = Path.Combine(_tempRoot, "Hdt");
            var dir = Path.Combine(root, folder);
            Directory.CreateDirectory(dir);
            var exe = Path.Combine(dir, "HearthstoneDeckTracker.exe");
            File.Copy(typeof(HdtUpdateService).Assembly.Location, exe);
            File.WriteAllText(Path.Combine(root, "Update.exe"), "legacy");

            Assert.False(HdtUpdateService.TryGetVelopackLayout(exe, out _, out _, out _));
            var info = await HdtUpdateService.CheckForUpdateAsync(exe, feedUrl: null);
            Assert.True(info.RequiresInstaller);
            Assert.Empty(info.UpdateExePath);
            Assert.False(info.UpdateAvailable);

            info.UpdateAvailable = true;
            var result = await HdtUpdateService.DownloadAndApplyUpdateAsync(info, null, default);
            Assert.False(result.Success);
            Assert.Contains("HDT-Installer.exe", result.Error);
        }

        [Fact]
        public async System.Threading.Tasks.Task HdtUpdateService_ParsesFeedAndIgnoresUnverifiedLocalPackage()
        {
            const string feedJson =
                "{\"Assets\":[" +
                "{\"PackageId\":\"HearthstoneDeckTracker\",\"Version\":\"1.61.14\",\"Type\":\"Delta\",\"FileName\":\"HearthstoneDeckTracker-1.61.14-delta.nupkg\",\"SHA256\":\"AAA\",\"Size\":100}," +
                "{\"PackageId\":\"HearthstoneDeckTracker\",\"Version\":\"1.61.14\",\"Type\":\"Full\",\"FileName\":\"HearthstoneDeckTracker-1.61.14-full.nupkg\",\"SHA256\":\"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB\",\"Size\":200}," +
                "{\"PackageId\":\"HearthstoneDeckTracker\",\"Version\":\"1.61.13\",\"Type\":\"Full\",\"FileName\":\"HearthstoneDeckTracker-1.61.13-full.nupkg\",\"SHA256\":\"CCC\",\"Size\":190}" +
                "]}";

            var asset = HdtUpdateService.ParseLatestFullAssetFromFeed(feedJson, out var latestVer);
            Assert.NotNull(asset);
            Assert.Null(HdtUpdateService.ParseLatestFullAssetFromFeed(feedJson.Replace(asset.Sha256, ""), out _));
            Assert.Equal(new Version(1, 61, 14, 0), latestVer);
            Assert.Equal("HearthstoneDeckTracker-1.61.14-full.nupkg", asset.FileName);
            Assert.Equal(
                "https://github.com/HearthSim/HDT-Releases/releases/download/v1.61.14/HearthstoneDeckTracker-1.61.14-full.nupkg",
                HdtUpdateService.BuildAssetDownloadUrl(asset.Version, asset.FileName));

            // Offline local check: sq.version=1.61.13 + packages\HearthstoneDeckTracker-1.61.14-full.nupkg
            var hdtRoot = Path.Combine(_tempRoot, "VelopackHdt");
            var currentDir = Path.Combine(hdtRoot, "current");
            var packagesDir = Path.Combine(hdtRoot, "packages");
            Directory.CreateDirectory(currentDir);
            Directory.CreateDirectory(packagesDir);

            var hdtExe = Path.Combine(currentDir, "HearthstoneDeckTracker.exe");
            File.WriteAllBytes(hdtExe, new byte[] { 0x4D, 0x5A });
            File.WriteAllBytes(Path.Combine(hdtRoot, "Update.exe"), new byte[] { 0x4D, 0x5A });
            File.WriteAllText(
                Path.Combine(currentDir, "sq.version"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd\"><metadata><version>1.61.13</version></metadata></package>");
            var localPkg = Path.Combine(packagesDir, "HearthstoneDeckTracker-1.61.14-full.nupkg");
            File.WriteAllBytes(localPkg, new byte[] { 1, 2, 3, 4 });

            var check = await HdtUpdateService.CheckForUpdateAsync(hdtExe, feedUrl: null);
            Assert.Equal("1.61.13", check.InstalledVersionText);
            Assert.False(check.UpdateAvailable);
            Assert.False(check.AlreadyDownloaded);
        }

        [Fact]
        public void LauncherSettings_RoundTripsJson()
        {
            var path = Path.Combine(_tempRoot, "settings.json");
            var settings = new LauncherSettings
            {
                CustomHdtExePath = @"C:\Example\HearthstoneDeckTracker.exe",
                AutoRestartIfRunningWithoutLoader = true,
                AutoReattachAfterHdtUpdate = false,
                CheckHdtUpdatesOnLaunch = false,
                CheckForUpdates = false,
                Language = "ru"
            };
            settings.Save(path);

            var loaded = LauncherSettings.Load(path);
            Assert.Equal(settings.CustomHdtExePath, loaded.CustomHdtExePath);
            Assert.True(loaded.AutoRestartIfRunningWithoutLoader);
            Assert.False(loaded.AutoReattachAfterHdtUpdate);
            Assert.False(loaded.CheckHdtUpdatesOnLaunch);
            Assert.False(loaded.CheckForUpdates);
            Assert.Equal("ru", loaded.Language);
        }
    }
}
