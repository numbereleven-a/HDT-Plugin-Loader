using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace HdtPluginLoader.Core
{
    public enum UpdateWaitPhase
    {
        WaitingForOldProcessExit,
        WaitingForUpdater,
        WaitingForHdtRestart,
        Reattaching
    }

    public enum UpdateWaitOutcome
    {
        Reattached,
        AlreadyAttached,
        SilentUpdateStaged,
        Cancelled,
        TimedOut,
        Error
    }

    public sealed class UpdateWaitResult
    {
        public UpdateWaitOutcome Outcome { get; set; }
        public LaunchResult LaunchResult { get; set; }
        public string Message { get; set; } = string.Empty;
    }

    public sealed class HdtUpdateWatcher
    {
        public const string WaitUpdateMutexName = "Local\\HDT-Plugin-Loader-WaitUpdate";

        private static readonly TimeSpan DefaultOldProcessTimeout = TimeSpan.FromSeconds(25);
        private static readonly TimeSpan DefaultUpdaterTimeout = TimeSpan.FromMinutes(3);
        private static readonly TimeSpan DefaultPostUpdateRestartTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan DefaultPreRestartSettleDelay = TimeSpan.FromMilliseconds(1000);

        private readonly HdtLauncherService _launcher;
        private readonly TimeSpan _oldProcessTimeout;
        private readonly TimeSpan _updaterTimeout;
        private readonly TimeSpan _postUpdateRestartTimeout;
        private readonly TimeSpan _pollInterval;
        private readonly TimeSpan _preRestartSettleDelay;

        public HdtUpdateWatcher(
            HdtLauncherService launcher,
            TimeSpan? oldProcessTimeout = null,
            TimeSpan? updaterTimeout = null,
            TimeSpan? postUpdateRestartTimeout = null,
            TimeSpan? pollInterval = null,
            TimeSpan? preRestartSettleDelay = null)
        {
            _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
            _oldProcessTimeout = oldProcessTimeout ?? DefaultOldProcessTimeout;
            _updaterTimeout = updaterTimeout ?? DefaultUpdaterTimeout;
            _postUpdateRestartTimeout = postUpdateRestartTimeout ?? DefaultPostUpdateRestartTimeout;
            _pollInterval = pollInterval ?? DefaultPollInterval;
            _preRestartSettleDelay = preRestartSettleDelay ?? DefaultPreRestartSettleDelay;
        }

        public async Task<UpdateWaitResult> WaitAndReattachAsync(
            LauncherSettings settings,
            int? oldPid,
            string hdtExePathOverride,
            bool launchIfNoRestart,
            bool openManagerAfter,
            Action<UpdateWaitPhase> onPhaseChanged,
            CancellationToken cancellationToken)
        {
            var effectiveSettings = CreateEffectiveSettings(settings, hdtExePathOverride);
            var hdtExePath = ResolveHdtExePath(effectiveSettings, hdtExePathOverride);
            if (string.IsNullOrWhiteSpace(hdtExePath))
            {
                return new UpdateWaitResult
                {
                    Outcome = UpdateWaitOutcome.Error,
                    Message = "HearthstoneDeckTracker.exe was not found."
                };
            }

            var processName = HdtLocator.GetTargetProcessName(hdtExePath);

            try
            {
                // Phase 1: If triggered by an exiting HDT instance, wait until that old PID exits.
                if (oldPid.HasValue && oldPid.Value > 0 && IsProcessAlive(oldPid.Value))
                {
                    ReportPhase(onPhaseChanged, UpdateWaitPhase.WaitingForOldProcessExit);
                    var oldDeadline = DateTime.UtcNow + _oldProcessTimeout;
                    while (IsProcessAlive(oldPid.Value))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (DateTime.UtcNow >= oldDeadline)
                        {
                            return new UpdateWaitResult
                            {
                                Outcome = UpdateWaitOutcome.TimedOut,
                                Message = "Previous HDT process did not exit for update."
                            };
                        }

                        await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
                    }
                }

                // Phase 2: Wait for HDT's Velopack Update.exe to finish replacing current\.
                if (HdtLocator.IsHdtUpdaterRunning(hdtExePath))
                {
                    ReportPhase(onPhaseChanged, UpdateWaitPhase.WaitingForUpdater);
                    var updaterDeadline = DateTime.UtcNow + _updaterTimeout;
                    while (HdtLocator.IsHdtUpdaterRunning(hdtExePath))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (DateTime.UtcNow >= updaterDeadline)
                        {
                            return new UpdateWaitResult
                            {
                                Outcome = UpdateWaitOutcome.TimedOut,
                                Message = "Timed out waiting for HDT update to finish."
                            };
                        }

                        await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
                    }
                }

                // Phase 3: Wait briefly for Velopack to launch the updated HDT process.
                var newPid = FindNewHdtPid(processName, hdtExePath, oldPid, out var alreadyAttached);
                if (newPid == 0 && !launchIfNoRestart)
                {
                    ReportPhase(onPhaseChanged, UpdateWaitPhase.WaitingForHdtRestart);
                    var restartDeadline = DateTime.UtcNow + _postUpdateRestartTimeout;
                    while (DateTime.UtcNow < restartDeadline)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        // If Update.exe re-spawned (e.g. multi-stage apply), wait for it again.
                        if (HdtLocator.IsHdtUpdaterRunning(hdtExePath))
                        {
                            ReportPhase(onPhaseChanged, UpdateWaitPhase.WaitingForUpdater);
                            await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
                            restartDeadline = DateTime.UtcNow + _postUpdateRestartTimeout;
                            continue;
                        }

                        newPid = FindNewHdtPid(processName, hdtExePath, oldPid, out alreadyAttached);
                        if (newPid != 0)
                            break;

                        await Task.Delay(_pollInterval, cancellationToken).ConfigureAwait(false);
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (newPid != 0 && alreadyAttached)
                {
                    return new UpdateWaitResult
                    {
                        Outcome = UpdateWaitOutcome.AlreadyAttached,
                        Message = "HDT is already running with plugins enabled."
                    };
                }

                // If HDT applied a silent update on exit without restarting, restore bootstrap silently
                // without unexpectedly re-opening HDT.
                if (newPid == 0 && !launchIfNoRestart)
                {
                    if (File.Exists(hdtExePath))
                        BootstrapStager.EnsureStaged(_launcher.LoaderDirectory, hdtExePath);

                    return new UpdateWaitResult
                    {
                        Outcome = UpdateWaitOutcome.SilentUpdateStaged,
                        Message = "HDT update finished without restarting; bootstrap restored for next launch."
                    };
                }

                // Phase 4: Let updated HDT/current\ settle briefly, then stage bootstrap and restart with plugins.
                ReportPhase(onPhaseChanged, UpdateWaitPhase.Reattaching);
                if (_preRestartSettleDelay > TimeSpan.Zero)
                    await Task.Delay(_preRestartSettleDelay, cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();

                // Re-resolve HDT exe path in case an update migrated from legacy app-* to current\.
                if (!File.Exists(effectiveSettings.CustomHdtExePath))
                {
                    var refreshed = HdtLocator.Inspect(settings?.CustomHdtExePath);
                    if (refreshed.Found)
                        effectiveSettings.CustomHdtExePath = refreshed.ExePath;
                }

                var launch = _launcher.Launch(effectiveSettings, allowRestartWithoutPrompt: true, openManagerIfRunning: openManagerAfter);
                if (launch.Status == LaunchStatus.AlreadyRunningWithLoader)
                {
                    return new UpdateWaitResult
                    {
                        Outcome = UpdateWaitOutcome.AlreadyAttached,
                        LaunchResult = launch
                    };
                }

                if (launch.Status == LaunchStatus.Launched)
                {
                    return new UpdateWaitResult
                    {
                        Outcome = UpdateWaitOutcome.Reattached,
                        LaunchResult = launch
                    };
                }

                return new UpdateWaitResult
                {
                    Outcome = UpdateWaitOutcome.Error,
                    LaunchResult = launch,
                    Message = launch.Message
                };
            }
            catch (OperationCanceledException)
            {
                return new UpdateWaitResult
                {
                    Outcome = UpdateWaitOutcome.Cancelled,
                    Message = "Cancelled by user."
                };
            }
            catch (Exception ex)
            {
                return new UpdateWaitResult
                {
                    Outcome = UpdateWaitOutcome.Error,
                    Message = ex.Message
                };
            }
        }

        private static LauncherSettings CreateEffectiveSettings(LauncherSettings settings, string hdtExePathOverride)
        {
            var copy = new LauncherSettings
            {
                CustomHdtExePath = !string.IsNullOrWhiteSpace(hdtExePathOverride)
                    ? hdtExePathOverride
                    : (settings?.CustomHdtExePath ?? string.Empty),
                AutoRestartIfRunningWithoutLoader = settings?.AutoRestartIfRunningWithoutLoader ?? false,
                AutoReattachAfterHdtUpdate = settings?.AutoReattachAfterHdtUpdate ?? true,
                CheckHdtUpdatesOnLaunch = settings?.CheckHdtUpdatesOnLaunch ?? true,
                CheckForUpdates = settings?.CheckForUpdates ?? true,
                Language = settings?.Language ?? string.Empty
            };
            return copy;
        }

        private static string ResolveHdtExePath(LauncherSettings settings, string hdtExePathOverride)
        {
            if (!string.IsNullOrWhiteSpace(hdtExePathOverride))
                return hdtExePathOverride;

            var inspected = HdtLocator.Inspect(settings?.CustomHdtExePath);
            return inspected.ExePath;
        }

        private static int FindNewHdtPid(string processName, string hdtExePath, int? oldPid, out bool alreadyAttached)
        {
            alreadyAttached = false;
            var proc = HdtLocator.FindRunningHdtProcess(processName, hdtExePath, excludePid: oldPid);
            if (proc == null)
                return 0;

            using (proc)
            {
                alreadyAttached = HdtLocator.IsLoaderAttached(proc.Id);
                return proc.Id;
            }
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

        private static void ReportPhase(Action<UpdateWaitPhase> callback, UpdateWaitPhase phase)
        {
            try
            {
                callback?.Invoke(phase);
            }
            catch
            {
                // UI callback errors must not break watcher loop.
            }
        }
    }
}
