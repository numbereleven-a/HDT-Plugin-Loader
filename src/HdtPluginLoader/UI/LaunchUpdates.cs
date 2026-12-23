using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using HdtPluginLoader.Core;

namespace HdtPluginLoader.UI
{
    internal static class LaunchUpdates
    {
        // Check before handing off to either update dialog, which may launch HDT itself.
        public static async Task<bool> HandleAsync(LauncherSettings settings, HdtLauncherService launcher,
            bool openManager, Window owner = null)
        {
            if (!UnblockWindow.Prepare(launcher.LoaderDirectory, owner))
                return true;

            var hdt = HdtLocator.Inspect(settings.CustomHdtExePath);
            if (WaitIfUpdating(hdt))
                return true;

            if (!hdt.Found || hdt.IsRunning || !settings.CheckHdtUpdatesOnLaunch)
                return false;

            var update = await HdtUpdateService.CheckForUpdateAsync(hdt.ExePath);
            if (owner != null && !owner.IsLoaded)
                return true;

            // HDT may have started on its own while the release feed was loading.
            var latest = HdtLocator.Inspect(settings.CustomHdtExePath);
            if (WaitIfUpdating(latest))
                return true;
            if (!update.UpdateAvailable || latest.IsRunning || !latest.Found || latest.Version != hdt.Version ||
                !string.Equals(latest.ExePath, hdt.ExePath, StringComparison.OrdinalIgnoreCase))
                return false;

            var window = new HdtUpdatePromptWindow(update, settings, launcher, openManager);
            Show(window, owner);
            if (window.ErrorMessage != null)
                throw new InvalidOperationException(window.ErrorMessage);
            return true;

            bool WaitIfUpdating(HdtInstallationInfo target)
            {
                if (!target.Found || target.IsLoaderAttached || !HdtLocator.IsHdtUpdaterRunning(target.ExePath))
                    return false;

                WaitForUpdate(settings, launcher, target.IsRunning ? target.ProcessId : (int?)null,
                    target.ExePath, true, openManager, owner);
                return true;
            }
        }

        public static void WaitForUpdate(LauncherSettings settings, HdtLauncherService launcher, int? oldPid,
            string exePath, bool launchIfNoRestart, bool openManager, Window owner = null)
        {
            using (var mutex = new Mutex(false, HdtUpdateWatcher.WaitUpdateMutexName, out var created))
            {
                if (!created)
                    return;

                var window = new UpdateWaitWindow(settings, launcher, oldPid, exePath, launchIfNoRestart, openManager);
                Show(window, owner);
                if (window.ErrorMessage != null)
                    throw new InvalidOperationException(window.ErrorMessage);
            }
        }

        private static void Show(Window window, Window owner)
        {
            if (owner != null)
            {
                window.Owner = owner;
                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            window.ShowDialog();
        }
    }
}
