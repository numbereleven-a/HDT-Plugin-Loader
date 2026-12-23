using System;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using HdtPluginLoader.Core;
using HdtPluginLoader.UI;

namespace HdtPluginLoader
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var settings = LauncherSettings.Load();
            AppLocalization.ApplyLanguage(settings.Language);

            var cli = LauncherCli.ParseOptions(e.Args);
            var action = cli.Action;
            if (action == LauncherAction.QuickLaunch && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                action = LauncherAction.ShowSettings;

            var loaderDir = AppDomain.CurrentDomain.BaseDirectory;
            var launcher = new HdtLauncherService(loaderDir);

            switch (action)
            {
                case LauncherAction.ShowSettings:
                    ShowSettingsWindow(settings, launcher);
                    return;

                case LauncherAction.Uninstall:
                    var ok = RunUninstall(settings);
                    Shutdown(ok ? 0 : 1);
                    return;

                case LauncherAction.WaitForHdtUpdate:
                    try
                    {
                        if (UnblockWindow.Prepare(loaderDir))
                            LaunchUpdates.WaitForUpdate(settings, launcher, cli.OldPid, cli.HdtExePath,
                                launchIfNoRestart: false, openManager: false);
                        Shutdown(0);
                    }
                    catch (Exception ex)
                    {
                        ShowSettingsWindow(settings, launcher, ex.Message, exitCode: 1);
                    }
                    return;

                case LauncherAction.RestartWithPlugins:
                    RunLaunchAndExitAsync(settings, launcher, allowRestart: true, openManager: false);
                    return;

                case LauncherAction.ManagePlugins:
                    RunLaunchAndExitAsync(settings, launcher, allowRestart: settings.AutoRestartIfRunningWithoutLoader, openManager: true);
                    return;

                default:
                    RunLaunchAndExitAsync(settings, launcher, allowRestart: settings.AutoRestartIfRunningWithoutLoader, openManager: false);
                    return;
            }
        }

        private async void RunLaunchAndExitAsync(LauncherSettings settings, HdtLauncherService launcher, bool allowRestart, bool openManager)
        {
            try
            {
                if (await LaunchUpdates.HandleAsync(settings, launcher, openManager))
                {
                    Shutdown(0);
                    return;
                }

                var result = launcher.Launch(settings, allowRestartWithoutPrompt: allowRestart, openManagerIfRunning: openManager);

                switch (result.Status)
                {
                    case LaunchStatus.Launched:
                    case LaunchStatus.AlreadyRunningWithLoader:
                        Shutdown(0);
                        return;

                    case LaunchStatus.RunningWithoutLoader:
                    {
                        var answer = MessageBox.Show(
                            AppLocalization.T(
                                "Hearthstone Deck Tracker уже запущен без загрузчика плагинов.\n\nПерезапустить HDT с поддержкой плагинов?\n(Нажмите «Отмена», чтобы открыть настройки загрузчика.)",
                                "Hearthstone Deck Tracker is already running without the plugin loader.\n\nRestart HDT with plugins enabled?\n(Click Cancel to open loader settings.)"),
                            "HDT Plugin Loader",
                            MessageBoxButton.YesNoCancel,
                            MessageBoxImage.Question);

                        if (answer == MessageBoxResult.Yes)
                        {
                            var retry = launcher.Launch(settings, allowRestartWithoutPrompt: true, openManagerIfRunning: openManager);
                            if (retry.Status == LaunchStatus.Launched || retry.Status == LaunchStatus.AlreadyRunningWithLoader)
                            {
                                Shutdown(0);
                                return;
                            }

                            MessageBox.Show(retry.Message, "HDT Plugin Loader", MessageBoxButton.OK, MessageBoxImage.Error);
                            ShowSettingsWindow(settings, launcher, retry.Message, exitCode: 1);
                            return;
                        }

                        if (answer == MessageBoxResult.Cancel)
                        {
                            ShowSettingsWindow(settings, launcher);
                            return;
                        }

                        Shutdown(0);
                        return;
                    }

                    case LaunchStatus.HdtNotFound:
                    case LaunchStatus.LoaderFilesMissing:
                    case LaunchStatus.Error:
                    default:
                        ShowSettingsWindow(settings, launcher, result.Message, exitCode: 1);
                        return;
                }
            }
            catch (Exception ex)
            {
                ShowSettingsWindow(settings, launcher, ex.Message, exitCode: 1);
            }
        }

        private void ShowSettingsWindow(LauncherSettings settings, HdtLauncherService launcher, string initialBanner = null, int exitCode = 0)
        {
            var window = new LauncherWindow(settings, launcher, initialBanner);
            MainWindow = window;
            window.Closed += (_, __) => Shutdown(exitCode);
            window.Show();
        }

        private static bool RunUninstall(LauncherSettings settings)
        {
            var success = true;
            try
            {
                var exePath = Assembly.GetExecutingAssembly().Location;
                SystemIntegration.SetLoaderAutostart(false, exePath);
            }
            catch
            {
                success = false;
            }

            try
            {
                var hdt = HdtLocator.Inspect(settings?.CustomHdtExePath);
                if (hdt.Found && !BootstrapStager.RemoveStaged(hdt.ExePath, out _))
                    success = false;
            }
            catch
            {
                success = false;
            }

            return success;
        }
    }
}
