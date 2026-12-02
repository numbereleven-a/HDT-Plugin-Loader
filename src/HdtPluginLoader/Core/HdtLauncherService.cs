using System;
using System.Diagnostics;
using System.Threading;

namespace HdtPluginLoader.Core
{
    public enum LaunchStatus
    {
        Launched,
        AlreadyRunningWithLoader,
        RunningWithoutLoader,
        HdtNotFound,
        LoaderFilesMissing,
        Error
    }

    public sealed class LaunchResult
    {
        public LaunchStatus Status { get; set; }
        public int ProcessId { get; set; }
        public bool LoaderConfirmed { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public sealed class HdtLauncherService
    {
        private readonly string _loaderDir;

        public HdtLauncherService(string loaderDir = null)
        {
            _loaderDir = string.IsNullOrWhiteSpace(loaderDir)
                ? AppDomain.CurrentDomain.BaseDirectory
                : loaderDir;
        }

        public string LoaderDirectory => _loaderDir;

        public LaunchResult Launch(LauncherSettings settings, bool allowRestartWithoutPrompt, bool openManagerIfRunning = false)
        {
            var missing = BootstrapStager.CheckRequiredLoaderFiles(_loaderDir);
            if (missing.Length > 0)
            {
                return new LaunchResult
                {
                    Status = LaunchStatus.LoaderFilesMissing,
                    Message = "Missing required files: " + string.Join(", ", missing)
                };
            }

            var hdt = HdtLocator.Inspect(settings?.CustomHdtExePath);
            if (!hdt.Found)
            {
                return new LaunchResult
                {
                    Status = LaunchStatus.HdtNotFound,
                    Message = "HearthstoneDeckTracker.exe was not found."
                };
            }

            if (hdt.IsRunning)
            {
                if (hdt.IsLoaderAttached)
                {
                    HdtLocator.FocusProcessWindow(hdt.ProcessId);
                    if (openManagerIfRunning)
                        HdtLocator.SignalShowPluginManager(hdt.ProcessId);

                    return new LaunchResult
                    {
                        Status = LaunchStatus.AlreadyRunningWithLoader,
                        ProcessId = hdt.ProcessId,
                        LoaderConfirmed = true
                    };
                }

                if (!allowRestartWithoutPrompt)
                {
                    return new LaunchResult
                    {
                        Status = LaunchStatus.RunningWithoutLoader,
                        ProcessId = hdt.ProcessId
                    };
                }

                if (!TryStopHdtGracefully(out var stopError))
                {
                    return new LaunchResult
                    {
                        Status = LaunchStatus.Error,
                        Message = stopError
                    };
                }
            }

            var stage = BootstrapStager.EnsureStaged(_loaderDir, hdt.ExePath);
            if (!stage.Success)
            {
                return new LaunchResult
                {
                    Status = LaunchStatus.Error,
                    Message = "Failed to stage bootstrap DLL: " + stage.Error
                };
            }

            try
            {
                var psi = BootstrapStager.BuildHdtStartInfo(hdt.ExePath, _loaderDir);
                using (var proc = BootstrapStager.StartDetachedProcess(psi))
                {
                    if (proc == null)
                    {
                        return new LaunchResult
                        {
                            Status = LaunchStatus.Error,
                            Message = "Failed to start HearthstoneDeckTracker.exe."
                        };
                    }

                    var pid = proc.Id;
                    var confirmed = WaitForLoaderAttach(proc, TimeSpan.FromSeconds(6));

                    if (openManagerIfRunning && confirmed)
                    {
                        // Give UI a moment if user explicitly asked for --manage on cold start.
                        Thread.Sleep(500);
                        HdtLocator.SignalShowPluginManager(pid);
                    }

                    return new LaunchResult
                    {
                        Status = LaunchStatus.Launched,
                        ProcessId = pid,
                        LoaderConfirmed = confirmed
                    };
                }
            }
            catch (Exception ex)
            {
                return new LaunchResult
                {
                    Status = LaunchStatus.Error,
                    Message = ex.Message
                };
            }
        }

        private static bool TryStopHdtGracefully(out string error)
        {
            error = string.Empty;
            try
            {
                var procs = Process.GetProcessesByName("HearthstoneDeckTracker");
                try
                {
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (!p.HasExited)
                                p.CloseMainWindow();
                        }
                        catch
                        {
                            // Ignore close failures on individual handles.
                        }
                    }

                    var deadline = DateTime.UtcNow.AddSeconds(8);
                    while (DateTime.UtcNow < deadline)
                    {
                        var anyAlive = false;
                        foreach (var p in procs)
                        {
                            try
                            {
                                if (!p.HasExited)
                                {
                                    anyAlive = true;
                                    break;
                                }
                            }
                            catch
                            {
                                // Process exited.
                            }
                        }

                        if (!anyAlive)
                            break;

                        Thread.Sleep(150);
                    }

                    // Fallback termination only if graceful close stalled.
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (!p.HasExited)
                            {
                                p.Kill();
                                p.WaitForExit(3000);
                            }
                        }
                        catch
                        {
                            // Ignore if already exited.
                        }
                    }
                }
                finally
                {
                    foreach (var p in procs)
                        p.Dispose();
                }

                // Wait briefly for OS file handles in HDT current\ to release.
                Thread.Sleep(300);
                return true;
            }
            catch (Exception ex)
            {
                error = "Could not stop existing HDT process: " + ex.Message;
                return false;
            }
        }

        private static bool WaitForLoaderAttach(Process proc, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    if (proc.HasExited)
                        return false;
                }
                catch
                {
                    return false;
                }

                if (HdtLocator.IsLoaderAttached(proc.Id))
                    return true;

                Thread.Sleep(100);
            }

            return false;
        }
    }
}
