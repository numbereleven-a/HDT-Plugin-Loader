using System;
using System.CodeDom.Compiler;
using System.IO;
using System.Linq;
using HdtPluginLoader.Core;
using HdtPluginLoader.UI;
using Microsoft.CSharp;
using Xunit;

namespace HdtPluginLoader.Tests
{
    public sealed class LauncherProcessTests : IDisposable
    {
        private readonly string _tempRoot;

        public LauncherProcessTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "HdtLauncherProcTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
        }

        [Fact]
        public void Launch_ReportsErrorAndExitCodeWhenChildExitsBeforeAttach()
        {
            var loaderDir = PrepareFakeLoaderDir();
            var hdtDir = Path.Combine(_tempRoot, "hdt-crash");
            Directory.CreateDirectory(hdtDir);
            var fakeExe = Path.Combine(hdtDir, "FakeHdtCrash.exe");

            CompileExe(fakeExe, @"
using System;
class Program
{
    static int Main()
    {
        return 17;
    }
}");

            var service = new HdtLauncherService(loaderDir, attachTimeout: TimeSpan.FromSeconds(3));
            var settings = new LauncherSettings { CustomHdtExePath = fakeExe };

            var result = service.Launch(settings, allowRestartWithoutPrompt: false);

            Assert.Equal(LaunchStatus.Error, result.Status);
            Assert.False(result.LoaderConfirmed);
            Assert.Equal(17, result.ExitCode);
            Assert.Contains("17", result.Message);
        }

        [Fact]
        public void Launch_ManageWaitsForDelayedShowManagerEventAndDeliversSignal()
        {
            var loaderDir = PrepareFakeLoaderDir();
            var hdtDir = Path.Combine(_tempRoot, "hdt-manage");
            Directory.CreateDirectory(hdtDir);
            var fakeExe = Path.Combine(hdtDir, "FakeHdtManage.exe");
            var signalMarker = Path.Combine(_tempRoot, "manage-signaled.txt");

            CompileExe(fakeExe, @"
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
class Program
{
    static int Main()
    {
        var pid = Process.GetCurrentProcess().Id;
        using (var pidMutex = new Mutex(true, ""Local\\HDT-Plugin-Loader-PID-"" + pid))
        {
            // Simulate slow HDT startup: ShowManager event becomes available 1.2s after PID marker.
            Thread.Sleep(1200);
            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ""Local\\HDT-Plugin-Loader-ShowManager-"" + pid))
            {
                if (showEvent.WaitOne(5000))
                {
                    File.WriteAllText(@""" + signalMarker.Replace("\"", "\"\"") + @""", ""SIGNALED"");
                }
            }
        }
        return 0;
    }
}");

            var service = new HdtLauncherService(
                loaderDir,
                attachTimeout: TimeSpan.FromSeconds(5),
                manageSignalTimeout: TimeSpan.FromSeconds(5));
            var settings = new LauncherSettings { CustomHdtExePath = fakeExe };

            var result = service.Launch(settings, allowRestartWithoutPrompt: false, openManagerIfRunning: true);

            Assert.Equal(LaunchStatus.Launched, result.Status);
            Assert.True(result.LoaderConfirmed);
            Assert.True(result.ManageSignaled);

            // Give child a moment to flush marker file after waking from WaitOne.
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (!File.Exists(signalMarker) && DateTime.UtcNow < deadline)
                System.Threading.Thread.Sleep(50);

            Assert.True(File.Exists(signalMarker));
            Assert.Equal("SIGNALED", File.ReadAllText(signalMarker));
        }

        [Fact]
        public void Launch_ManageReportsErrorWhenManagerEventNeverAppears()
        {
            var loaderDir = PrepareFakeLoaderDir();
            var hdtDir = Path.Combine(_tempRoot, "hdt-manage-timeout");
            Directory.CreateDirectory(hdtDir);
            var fakeExe = Path.Combine(hdtDir, "FakeHdtNoManager.exe");

            CompileExe(fakeExe, @"
using System;
using System.Diagnostics;
using System.Threading;
class Program
{
    static int Main()
    {
        var pid = Process.GetCurrentProcess().Id;
        using (var pidMutex = new Mutex(true, ""Local\\HDT-Plugin-Loader-PID-"" + pid))
        {
            Thread.Sleep(1500);
        }
        return 0;
    }
}");

            var service = new HdtLauncherService(
                loaderDir,
                attachTimeout: TimeSpan.FromSeconds(3),
                manageSignalTimeout: TimeSpan.FromMilliseconds(400));
            var settings = new LauncherSettings { CustomHdtExePath = fakeExe };

            var result = service.Launch(settings, allowRestartWithoutPrompt: false, openManagerIfRunning: true);
            try
            {
                Assert.Equal(LaunchStatus.Error, result.Status);
                Assert.True(result.LoaderConfirmed);
                Assert.False(result.ManageSignaled);
            }
            finally
            {
                TryKillProcess(result.ProcessId);
            }
        }

        private static void TryKillProcess(int pid)
        {
            if (pid <= 0)
                return;
            try
            {
                using (var p = System.Diagnostics.Process.GetProcessById(pid))
                {
                    if (!p.HasExited)
                    {
                        p.Kill();
                        p.WaitForExit(2000);
                    }
                }
            }
            catch
            {
                // Ignore if already exited.
            }
        }

        [Fact]
        public void LauncherWindow_VersionMatchesAssemblyInformationalVersion()
        {
            var loaderAsm = typeof(HdtLauncherService).Assembly;
            var display = LauncherWindow.GetVersionString(loaderAsm);
            var parsed = LauncherWindow.GetCurrentAppVersion(loaderAsm);

            Assert.True(UpdateChecker.TryParseVersion(display, out var fromDisplay));
            Assert.Equal(fromDisplay, parsed);
        }

        [Fact]
        public void HdtLocator_MatchesRunningProcessAfterMigrationFromDeletedLegacyPath()
        {
            var root = Path.Combine(_tempRoot, "custom-install");
            var legacy = Path.Combine(root, "app-1.59.7", "HearthstoneDeckTracker.exe");
            var current = Path.Combine(root, "current", "HearthstoneDeckTracker.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(current));
            File.WriteAllText(Path.Combine(root, "Update.exe"), "updater");
            CompileExe(current, "class Fake { static void Main() { System.Threading.Thread.Sleep(5000); } }");
            using (var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(current)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            }))
            {
                try
                {
                    var result = HdtLocator.Inspect(legacy);
                    Assert.Equal(current, result.ExePath);
                    Assert.True(result.IsRunning);
                    Assert.Equal(child.Id, result.ProcessId);
                }
                finally
                {
                    TryKillProcess(child.Id);
                }
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task UpdateWatcher_RestoresBootstrapInCurrentAfterSilentMigration()
        {
            var legacy = Path.Combine(_tempRoot, "app-1.59.7", "HearthstoneDeckTracker.exe");
            var current = Path.Combine(_tempRoot, "current");
            Directory.CreateDirectory(current);
            File.WriteAllText(Path.Combine(current, "HearthstoneDeckTracker.exe"), "current");
            File.WriteAllText(Path.Combine(_tempRoot, "Update.exe"), "updater");
            var watcher = new HdtUpdateWatcher(new HdtLauncherService(PrepareFakeLoaderDir()),
                postUpdateRestartTimeout: TimeSpan.Zero);
            var result = await watcher.WaitAndReattachAsync(null, null, legacy, false, false, null, default);
            Assert.Equal(UpdateWaitOutcome.SilentUpdateStaged, result.Outcome);
            Assert.True(File.Exists(Path.Combine(current, BootstrapStager.BootstrapFileName)));
        }

        [Fact]
        public async System.Threading.Tasks.Task UpdateWatcher_WaitsForUpdaterAndReattachesToRestartedHdt()
        {
            var loaderDir = PrepareFakeLoaderDir();
            var hdtRoot = Path.Combine(_tempRoot, "hdt-update-restart");
            var currentDir = Path.Combine(hdtRoot, "current");
            Directory.CreateDirectory(currentDir);

            var fakeHdtExe = Path.Combine(currentDir, "FakeHdtPostUpdate.exe");
            var fakeUpdateExe = Path.Combine(hdtRoot, "Update.exe");
            var stagedBootstrap = Path.Combine(currentDir, BootstrapStager.BootstrapFileName);

            // Fake HDT: creates PID mutex only when launched with HDT_PLUGIN_LOADER_DIR (simulating loader attach).
            CompileExe(fakeHdtExe, @"
using System;
using System.Diagnostics;
using System.Threading;
class Program
{
    static int Main()
    {
        var pid = Process.GetCurrentProcess().Id;
        var hasLoader = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(""HDT_PLUGIN_LOADER_DIR""));
        Mutex pidMutex = null;
        if (hasLoader)
            pidMutex = new Mutex(true, ""Local\\HDT-Plugin-Loader-PID-"" + pid);
        try
        {
            Thread.Sleep(15000);
        }
        finally
        {
            if (pidMutex != null) pidMutex.Dispose();
        }
        return 0;
    }
}");

            // Fake Velopack Update.exe: wipes staged bootstrap, sleeps briefly, launches FakeHdt without loader, exits.
            CompileExe(fakeUpdateExe, @"
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
class Program
{
    static int Main()
    {
        var staged = @""" + stagedBootstrap.Replace("\"", "\"\"") + @""";
        var hdtExe = @""" + fakeHdtExe.Replace("\"", "\"\"") + @""";
        Thread.Sleep(400);
        if (File.Exists(staged))
            File.Delete(staged);
        Process.Start(new ProcessStartInfo(hdtExe) { UseShellExecute = false });
        Thread.Sleep(200);
        return 0;
    }
}");

            // Pre-stage bootstrap so we verify Update.exe wipes it and watcher restores it.
            Assert.True(BootstrapStager.EnsureStaged(loaderDir, fakeHdtExe).Success);
            Assert.True(File.Exists(stagedBootstrap));

            var phases = new System.Collections.Generic.List<UpdateWaitPhase>();
            int reattachedPid = 0;

            using (var updater = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fakeUpdateExe) { UseShellExecute = false }))
            {
                try
                {
                    Assert.True(HdtLocator.IsHdtUpdaterRunning(fakeHdtExe));
                    Assert.Null(HdtLocator.FindRunningHdtProcess("Update", Path.Combine(currentDir, "Update.exe")));
                    Assert.True(HdtPluginHost.HostEntry.IsHdtUpdaterRunning(fakeHdtExe));

                    var service = new HdtLauncherService(loaderDir, attachTimeout: TimeSpan.FromSeconds(5));
                    var watcher = new HdtUpdateWatcher(
                        service,
                        oldProcessTimeout: TimeSpan.FromSeconds(3),
                        updaterTimeout: TimeSpan.FromSeconds(10),
                        postUpdateRestartTimeout: TimeSpan.FromSeconds(5),
                        pollInterval: TimeSpan.FromMilliseconds(50),
                        preRestartSettleDelay: TimeSpan.FromMilliseconds(150));

                    var settings = new LauncherSettings { CustomHdtExePath = fakeHdtExe };
                    var result = await watcher.WaitAndReattachAsync(
                        settings,
                        oldPid: null,
                        hdtExePathOverride: fakeHdtExe,
                        launchIfNoRestart: false,
                        openManagerAfter: false,
                        onPhaseChanged: p => phases.Add(p),
                        cancellationToken: System.Threading.CancellationToken.None);

                    reattachedPid = result.LaunchResult?.ProcessId ?? 0;

                    Assert.Equal(UpdateWaitOutcome.Reattached, result.Outcome);
                    Assert.NotNull(result.LaunchResult);
                    Assert.Equal(LaunchStatus.Launched, result.LaunchResult.Status);
                    Assert.True(result.LaunchResult.LoaderConfirmed);
                    Assert.True(File.Exists(stagedBootstrap));
                    Assert.Contains(UpdateWaitPhase.WaitingForUpdater, phases);
                    Assert.Contains(UpdateWaitPhase.Reattaching, phases);
                }
                finally
                {
                    TryKillProcess(reattachedPid);
                    TryKillAllByName("FakeHdtPostUpdate");
                    if (updater != null)
                        TryKillProcess(updater.Id);
                }
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task UpdateWatcher_RestoresBootstrapSilentlyWhenUpdaterDoesNotRestartHdt()
        {
            var loaderDir = PrepareFakeLoaderDir();
            var hdtRoot = Path.Combine(_tempRoot, "hdt-update-silent");
            var currentDir = Path.Combine(hdtRoot, "current");
            Directory.CreateDirectory(currentDir);

            var fakeHdtExe = Path.Combine(currentDir, "FakeHdtSilent.exe");
            var fakeUpdateExe = Path.Combine(hdtRoot, "Update.exe");
            var stagedBootstrap = Path.Combine(currentDir, BootstrapStager.BootstrapFileName);

            File.WriteAllBytes(fakeHdtExe, new byte[] { 0x4D, 0x5A });
            Assert.True(BootstrapStager.EnsureStaged(loaderDir, fakeHdtExe).Success);

            CompileExe(fakeUpdateExe, @"
using System.IO;
using System.Threading;
class Program
{
    static int Main()
    {
        var staged = @""" + stagedBootstrap.Replace("\"", "\"\"") + @""";
        Thread.Sleep(250);
        if (File.Exists(staged))
            File.Delete(staged);
        return 0;
    }
}");

            using (var updater = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fakeUpdateExe) { UseShellExecute = false }))
            {
                try
                {
                    var service = new HdtLauncherService(loaderDir, attachTimeout: TimeSpan.FromSeconds(3));
                    var watcher = new HdtUpdateWatcher(
                        service,
                        oldProcessTimeout: TimeSpan.FromSeconds(2),
                        updaterTimeout: TimeSpan.FromSeconds(5),
                        postUpdateRestartTimeout: TimeSpan.FromMilliseconds(300),
                        pollInterval: TimeSpan.FromMilliseconds(50),
                        preRestartSettleDelay: TimeSpan.FromMilliseconds(50));

                    var result = await watcher.WaitAndReattachAsync(
                        new LauncherSettings { CustomHdtExePath = fakeHdtExe },
                        oldPid: null,
                        hdtExePathOverride: fakeHdtExe,
                        launchIfNoRestart: false,
                        openManagerAfter: false,
                        onPhaseChanged: null,
                        cancellationToken: System.Threading.CancellationToken.None);

                    Assert.Equal(UpdateWaitOutcome.SilentUpdateStaged, result.Outcome);
                    Assert.True(File.Exists(stagedBootstrap));

                    File.Delete(Path.Combine(loaderDir, BootstrapStager.BootstrapFileName));
                    var failed = await watcher.WaitAndReattachAsync(null, null, fakeHdtExe, false, false, null, default);
                    Assert.Equal(UpdateWaitOutcome.Error, failed.Outcome);
                    Assert.Contains(BootstrapStager.BootstrapFileName, failed.Message);
                }
                finally
                {
                    if (updater != null)
                        TryKillProcess(updater.Id);
                }
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task UpdateWatcher_ReportsUnconfirmedAttach()
        {
            var exe = Path.Combine(_tempRoot, "FakeHdtNoAttach.exe");
            CompileExe(exe, "class Fake { static void Main() { System.Threading.Thread.Sleep(3000); } }");
            var service = new HdtLauncherService(PrepareFakeLoaderDir(), attachTimeout: TimeSpan.FromMilliseconds(150));
            var watcher = new HdtUpdateWatcher(service, preRestartSettleDelay: TimeSpan.Zero);
            var result = await watcher.WaitAndReattachAsync(null, null, exe, true, false, null, default);
            try
            {
                Assert.Equal(UpdateWaitOutcome.Error, result.Outcome);
                Assert.False(result.LaunchResult.LoaderConfirmed);
                Assert.NotEmpty(result.Message);
            }
            finally
            {
                TryKillProcess(result.LaunchResult?.ProcessId ?? 0);
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task UpdateWatcher_TimesOutWhenUpdaterStartsDuringRestartWait()
        {
            var exe = Path.Combine(_tempRoot, "FakeHdtDelayedUpdate.exe");
            var updater = Path.Combine(_tempRoot, "Update.exe");
            CompileExe(updater, "class Fake { static void Main() { System.Threading.Thread.Sleep(5000); } }");
            var watcher = new HdtUpdateWatcher(new HdtLauncherService(_tempRoot),
                updaterTimeout: TimeSpan.FromMilliseconds(250), pollInterval: TimeSpan.FromMilliseconds(50));
            System.Diagnostics.Process process = null;
            using (var cts = new System.Threading.CancellationTokenSource(3000))
            try
            {
                var result = await watcher.WaitAndReattachAsync(null, null, exe, false, false, phase =>
                {
                    if (phase == UpdateWaitPhase.WaitingForHdtRestart && process == null)
                        process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(updater) { UseShellExecute = false });
                }, cts.Token);
                Assert.Equal(UpdateWaitOutcome.TimedOut, result.Outcome);
            }
            finally
            {
                TryKillProcess(process?.Id ?? 0);
                process?.Dispose();
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task UpdateWatcher_CancelsImmediatelyWhenRequested()
        {
            var loaderDir = PrepareFakeLoaderDir();
            var hdtRoot = Path.Combine(_tempRoot, "hdt-update-cancel");
            var currentDir = Path.Combine(hdtRoot, "current");
            Directory.CreateDirectory(currentDir);

            var fakeHdtExe = Path.Combine(currentDir, "FakeHdtCancel.exe");
            var fakeUpdateExe = Path.Combine(hdtRoot, "Update.exe");
            File.WriteAllBytes(fakeHdtExe, new byte[] { 0x4D, 0x5A });

            CompileExe(fakeUpdateExe, @"
using System.Threading;
class Program
{
    static int Main()
    {
        Thread.Sleep(15000);
        return 0;
    }
}");

            using (var updater = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fakeUpdateExe) { UseShellExecute = false }))
            using (var cts = new System.Threading.CancellationTokenSource(250))
            {
                try
                {
                    var service = new HdtLauncherService(loaderDir, attachTimeout: TimeSpan.FromSeconds(3));
                    var watcher = new HdtUpdateWatcher(
                        service,
                        updaterTimeout: TimeSpan.FromSeconds(15),
                        pollInterval: TimeSpan.FromMilliseconds(50));

                    var result = await watcher.WaitAndReattachAsync(
                        new LauncherSettings { CustomHdtExePath = fakeHdtExe },
                        oldPid: null,
                        hdtExePathOverride: fakeHdtExe,
                        launchIfNoRestart: true,
                        openManagerAfter: false,
                        onPhaseChanged: null,
                        cancellationToken: cts.Token);

                    Assert.Equal(UpdateWaitOutcome.Cancelled, result.Outcome);
                }
                finally
                {
                    if (updater != null)
                        TryKillProcess(updater.Id);
                }
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task HdtUpdateService_AppliesLocalPackageViaUpdateExeAndPassesExpectedArgs()
        {
            var hdtRoot = Path.Combine(_tempRoot, "hdt-apply-test");
            var currentDir = Path.Combine(hdtRoot, "current");
            var packagesDir = Path.Combine(hdtRoot, "packages");
            Directory.CreateDirectory(currentDir);
            Directory.CreateDirectory(packagesDir);

            var fakeHdtExe = Path.Combine(currentDir, "HearthstoneDeckTracker.exe");
            var fakeUpdateExe = Path.Combine(hdtRoot, "Update.exe");
            var localPkg = Path.Combine(packagesDir, "HearthstoneDeckTracker-1.61.14-full.nupkg");
            var argsLog = Path.Combine(_tempRoot, "update-apply-args.txt");

            File.WriteAllBytes(fakeHdtExe, new byte[] { 0x4D, 0x5A });
            File.WriteAllBytes(localPkg, new byte[] { 10, 20, 30, 40 });
            File.WriteAllText(
                Path.Combine(currentDir, "sq.version"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><package><metadata><version>1.61.13</version></metadata></package>");

            CompileExe(fakeUpdateExe, @"
using System;
using System.IO;
class Program
{
    static int Main(string[] args)
    {
        File.WriteAllText(@""" + argsLog.Replace("\"", "\"\"") + @""", string.Join("" "", args));
        return 0;
    }
}");

            var check = await HdtUpdateService.CheckForUpdateAsync(fakeHdtExe, feedUrl: null);
            Assert.False(check.UpdateAvailable);
            check.UpdateAvailable = true;
            check.LocalPackagePath = localPkg;
            check.ExpectedSize = new FileInfo(localPkg).Length;
            var rejected = await HdtUpdateService.DownloadAndApplyUpdateAsync(check, null, default);
            Assert.False(rejected.Success);
            Assert.False(File.Exists(argsLog));

            using (var sha = System.Security.Cryptography.SHA256.Create())
                check.ExpectedSha256 = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(localPkg))).Replace("-", "");
            File.WriteAllBytes(localPkg, new byte[] { 10, 20, 30, 41 });
            Assert.False((await HdtUpdateService.DownloadAndApplyUpdateAsync(check, null, default)).Success);
            Assert.False(File.Exists(argsLog));
            File.WriteAllBytes(localPkg, new byte[] { 10, 20, 30, 40 });

            var sawApplying = false;
            var apply = await HdtUpdateService.DownloadAndApplyUpdateAsync(
                check,
                p => { if (p.IsApplying) sawApplying = true; },
                System.Threading.CancellationToken.None);

            Assert.True(apply.Success, apply.Error);
            Assert.True(sawApplying);
            Assert.True(File.Exists(argsLog));
            var captured = File.ReadAllText(argsLog);
            Assert.Contains("apply", captured);
            Assert.Contains("--silent", captured);
            Assert.Contains("--norestart", captured);
            Assert.Contains("--package", captured);
            Assert.Contains("HearthstoneDeckTracker-1.61.14-full.nupkg", captured);
        }

        private static void TryKillAllByName(string processName)
        {
            try
            {
                foreach (var p in System.Diagnostics.Process.GetProcessesByName(processName))
                {
                    using (p)
                    {
                        try
                        {
                            if (!p.HasExited)
                            {
                                p.Kill();
                                p.WaitForExit(2000);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private string PrepareFakeLoaderDir()
        {
            var dir = Path.Combine(_tempRoot, "loader-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            CompileDll(Path.Combine(dir, BootstrapStager.BootstrapFileName), @"
using System;
namespace HdtPluginBootstrap
{
    public sealed class PluginAppDomainManager : AppDomainManager
    {
    }
}");
            File.WriteAllBytes(Path.Combine(dir, BootstrapStager.HostFileName), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(dir, BootstrapStager.ShimFileName), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(dir, BootstrapStager.HarmonyFileName), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(dir, BootstrapStager.CecilFileName), new byte[] { 1, 2, 3 });
            return dir;
        }

        private static void CompileDll(string outputDll, string source)
        {
            using (var provider = new CSharpCodeProvider())
            {
                var parameters = new CompilerParameters
                {
                    GenerateExecutable = false,
                    OutputAssembly = outputDll
                };
                parameters.ReferencedAssemblies.Add("System.dll");

                var results = provider.CompileAssemblyFromSource(parameters, source);
                if (results.Errors.HasErrors)
                {
                    var errors = string.Join(Environment.NewLine, results.Errors.Cast<CompilerError>().Select(e => e.ToString()));
                    throw new InvalidOperationException("Failed to compile helper dll:" + Environment.NewLine + errors);
                }
            }
        }

        private static void CompileExe(string outputExe, string source)
        {
            using (var provider = new CSharpCodeProvider())
            {
                var parameters = new CompilerParameters
                {
                    GenerateExecutable = true,
                    OutputAssembly = outputExe
                };
                parameters.ReferencedAssemblies.Add("System.dll");

                var results = provider.CompileAssemblyFromSource(parameters, source);
                if (results.Errors.HasErrors)
                {
                    var errors = string.Join(Environment.NewLine, results.Errors.Cast<CompilerError>().Select(e => e.ToString()));
                    throw new InvalidOperationException("Failed to compile helper exe:" + Environment.NewLine + errors);
                }
            }
        }
    }
}
