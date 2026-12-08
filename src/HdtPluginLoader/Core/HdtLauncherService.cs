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
        public int? ExitCode { get; set; }
        public bool LoaderConfirmed { get; set; }
        public bool ManageSignaled { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public sealed class HdtLauncherService
    {
        private static readonly TimeSpan DefaultAttachTimeout = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan DefaultManageSignalTimeout = TimeSpan.FromSeconds(20);

        private readonly string _loaderDir;
        private readonly TimeSpan _attachTimeout;
        private readonly TimeSpan _manageSignalTimeout;

        public HdtLauncherService(
            string loaderDir = null,
            TimeSpan? attachTimeout = null,
            TimeSpan? manageSignalTimeout = null)
        {
            _loaderDir = string.IsNullOrWhiteSpace(loaderDir)
                ? AppDomain.CurrentDomain.BaseDirectory
                : loaderDir;
            _attachTimeout = attachTimeout ?? DefaultAttachTimeout;
            _manageSignalTimeout = manageSignalTimeout ?? DefaultManageSignalTimeout;
        }

        public string LoaderDirectory => _loaderDir;

        public LaunchResult Launch(LauncherSettings settings, bool allowRestartWithoutPrompt, bool openManagerIfRunning = false, bool skipHdtUpdate = false)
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
                    {
                        var signaled = WaitAndSignalShowPluginManager(null, hdt.ProcessId, _manageSignalTimeout, out var warmExited, out _);
                        if (!signaled)
                        {
                            return new LaunchResult
                            {
                                Status = LaunchStatus.Error,
                                ProcessId = hdt.ProcessId,
                                LoaderConfirmed = !warmExited,
                                ManageSignaled = false,
                                Message = warmExited
                                    ? "HearthstoneDeckTracker.exe exited before Plugin Manager could be opened."
                                    : "Plugin Manager in HDT did not become ready in time."
                            };
                        }

                        return new LaunchResult
                        {
                            Status = LaunchStatus.AlreadyRunningWithLoader,
                            ProcessId = hdt.ProcessId,
                            LoaderConfirmed = true,
                            ManageSignaled = true
                        };
                    }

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

                if (!TryStopHdtGracefully(HdtLocator.GetTargetProcessName(hdt.ExePath), out var stopError))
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
                var psi = BootstrapStager.BuildHdtStartInfo(hdt.ExePath, _loaderDir, skipHdtUpdate: skipHdtUpdate);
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
                    var confirmed = WaitForLoaderAttach(proc, _attachTimeout, out var exitedEarly, out var exitCode);

                    if (exitedEarly)
                    {
                        return new LaunchResult
                        {
                            Status = LaunchStatus.Error,
                            ProcessId = pid,
                            ExitCode = exitCode,
                            LoaderConfirmed = false,
                            Message = exitCode.HasValue
                                ? "Target process exited before plugin loader attached (exit code " + exitCode.Value + ")."
                                : "Target process exited before plugin loader attached."
                        };
                    }

                    var manageSignaled = false;
                    if (openManagerIfRunning)
                    {
                        manageSignaled = WaitAndSignalShowPluginManager(proc, pid, _manageSignalTimeout, out var exitedDuringManage, out var manageExitCode);
                        if (!manageSignaled)
                        {
                            return new LaunchResult
                            {
                                Status = LaunchStatus.Error,
                                ProcessId = pid,
                                ExitCode = manageExitCode,
                                LoaderConfirmed = confirmed,
                                ManageSignaled = false,
                                Message = exitedDuringManage
                                    ? (manageExitCode.HasValue
                                        ? "Target process exited before Plugin Manager became ready (exit code " + manageExitCode.Value + ")."
                                        : "Target process exited before Plugin Manager became ready.")
                                    : "Timed out waiting for Plugin Manager to become ready."
                            };
                        }
                    }

                    return new LaunchResult
                    {
                        Status = LaunchStatus.Launched,
                        ProcessId = pid,
                        LoaderConfirmed = confirmed,
                        ManageSignaled = manageSignaled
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

        private static bool TryStopHdtGracefully(string processName, out string error)
        {
            error = string.Empty;
            try
            {
                var procs = Process.GetProcessesByName(string.IsNullOrWhiteSpace(processName) ? "HearthstoneDeckTracker" : processName);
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
                    Exception lastKillError = null;
                    var stillRunningPids = new System.Collections.Generic.List<int>();
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (!p.HasExited)
                            {
                                p.Kill();
                                p.WaitForExit(3000);
                                if (!p.HasExited)
                                    stillRunningPids.Add(p.Id);
                            }
                        }
                        catch (Exception ex)
                        {
                            try
                            {
                                if (!p.HasExited)
                                {
                                    lastKillError = ex;
                                    stillRunningPids.Add(p.Id);
                                }
                            }
                            catch
                            {
                                // Process exited or handle became inaccessible after exit.
                            }
                        }
                    }

                    if (stillRunningPids.Count > 0)
                    {
                        error = lastKillError != null
                            ? "Could not stop existing HDT process (PID " + string.Join(", ", stillRunningPids) + "): " + lastKillError.Message
                            : "Existing HDT process (PID " + string.Join(", ", stillRunningPids) + ") did not exit in time.";
                        return false;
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

        private static bool WaitForLoaderAttach(LaunchedProcess proc, TimeSpan timeout, out bool exitedEarly, out int? exitCode)
        {
            exitedEarly = false;
            exitCode = null;
            var deadline = DateTime.UtcNow + timeout;

            while (true)
            {
                if (HdtLocator.IsLoaderAttached(proc.Id))
                    return true;

                if (proc.TryGetExitCode(out exitCode))
                {
                    exitedEarly = true;
                    return false;
                }

                if (DateTime.UtcNow >= deadline)
                    break;

                Thread.Sleep(50);
            }

            if (HdtLocator.IsLoaderAttached(proc.Id))
                return true;

            if (proc.TryGetExitCode(out exitCode))
                exitedEarly = true;

            return false;
        }

        private static bool WaitAndSignalShowPluginManager(LaunchedProcess proc, int pid, TimeSpan timeout, out bool exitedEarly, out int? exitCode)
        {
            exitedEarly = false;
            exitCode = null;
            var deadline = DateTime.UtcNow + timeout;

            while (true)
            {
                if (HdtLocator.SignalShowPluginManager(pid))
                    return true;

                if (proc != null)
                {
                    if (proc.TryGetExitCode(out exitCode))
                    {
                        exitedEarly = true;
                        return false;
                    }
                }
                else if (!IsProcessAlive(pid))
                {
                    exitedEarly = true;
                    return false;
                }

                if (DateTime.UtcNow >= deadline)
                    break;

                Thread.Sleep(50);
            }

            if (HdtLocator.SignalShowPluginManager(pid))
                return true;

            if (proc != null && proc.TryGetExitCode(out exitCode))
                exitedEarly = true;

            return false;
        }

        private static bool IsProcessAlive(int pid)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                    return !p.HasExited;
            }
            catch
            {
                return false;
            }
        }
    }
}
