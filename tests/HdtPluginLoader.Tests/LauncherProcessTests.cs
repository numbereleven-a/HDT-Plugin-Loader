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
