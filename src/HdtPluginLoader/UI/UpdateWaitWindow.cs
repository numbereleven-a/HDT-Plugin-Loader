using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HdtPluginLoader.Core;

namespace HdtPluginLoader.UI
{
    internal sealed class UpdateWaitWindow : Window
    {
        private readonly LauncherSettings _settings;
        private readonly HdtLauncherService _launcher;
        private readonly int? _oldPid;
        private readonly string _hdtExePathOverride;
        private readonly bool _launchIfNoRestart;
        private readonly bool _openManagerAfter;
        private readonly Action<string> _onErrorShowSettings;

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly TextBlock _statusText;
        private readonly Button _launchNowButton;
        private readonly Button _cancelButton;

        private volatile bool _launchWithoutWaitingRequested;
        private bool _isClosing;

        public int ResultExitCode { get; private set; }

        public UpdateWaitWindow(
            LauncherSettings settings,
            HdtLauncherService launcher,
            int? oldPid,
            string hdtExePathOverride,
            bool launchIfNoRestart,
            bool openManagerAfter,
            Action<string> onErrorShowSettings = null)
        {
            _settings = settings ?? new LauncherSettings();
            _launcher = launcher ?? new HdtLauncherService();
            _oldPid = oldPid;
            _hdtExePathOverride = hdtExePathOverride;
            _launchIfNoRestart = launchIfNoRestart;
            _openManagerAfter = openManagerAfter;
            _onErrorShowSettings = onErrorShowSettings;

            Title = "HDT Plugin Loader";
            Width = 460;
            Height = 195;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x2B));
            Foreground = new SolidColorBrush(Color.FromRgb(0xEC, 0xF0, 0xF5));
            TryApplyWindowIcon();

            var root = new Grid { Margin = new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var heading = new TextBlock
            {
                Text = AppLocalization.T(
                    "Обновление Hearthstone Deck Tracker",
                    "Updating Hearthstone Deck Tracker"),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            };
            Grid.SetRow(heading, 0);
            root.Children.Add(heading);

            _statusText = new TextBlock
            {
                Text = AppLocalization.T(
                    "HDT обновляется… После завершения плагины подключатся автоматически.",
                    "HDT is updating… Plugins will re-attach automatically once it finishes."),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0xB8, 0xC4, 0xD6)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 12)
            };
            Grid.SetRow(_statusText, 1);
            root.Children.Add(_statusText);

            var progress = new ProgressBar
            {
                IsIndeterminate = true,
                Height = 6,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x33, 0x42)),
                Foreground = new SolidColorBrush(Color.FromRgb(0x46, 0x82, 0xF5)),
                BorderThickness = new Thickness(0)
            };
            Grid.SetRow(progress, 2);
            root.Children.Add(progress);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };

            _launchNowButton = CreateButton(
                AppLocalization.T("Запустить без ожидания", "Launch Without Waiting"),
                OnLaunchWithoutWaitingClick,
                isAccent: true);
            _cancelButton = CreateButton(
                AppLocalization.T("Отмена", "Cancel"),
                OnCancelClick);
            _cancelButton.Margin = new Thickness(0);

            buttons.Children.Add(_launchNowButton);
            buttons.Children.Add(_cancelButton);
            Grid.SetRow(buttons, 3);
            root.Children.Add(buttons);

            Content = root;

            Loaded += (_, __) => _ = RunWatcherAsync();
            Closing += (_, __) =>
            {
                _isClosing = true;
                try { _cts.Cancel(); } catch { }
            };
            Closed += (_, __) => _cts.Dispose();
        }

        private async Task RunWatcherAsync()
        {
            var watcher = new HdtUpdateWatcher(_launcher);
            var waitResult = await watcher.WaitAndReattachAsync(
                _settings,
                _oldPid,
                _hdtExePathOverride,
                _launchIfNoRestart,
                _openManagerAfter,
                UpdatePhaseText,
                _cts.Token);

            if (_launchWithoutWaitingRequested && waitResult.Outcome == UpdateWaitOutcome.Cancelled)
            {
                await LaunchImmediatelyAsync();
                return;
            }

            if (_isClosing)
                return;

            switch (waitResult.Outcome)
            {
                case UpdateWaitOutcome.Reattached:
                case UpdateWaitOutcome.AlreadyAttached:
                case UpdateWaitOutcome.SilentUpdateStaged:
                case UpdateWaitOutcome.Cancelled:
                    ResultExitCode = 0;
                    Close();
                    return;

                default:
                    ResultExitCode = 1;
                    var err = string.IsNullOrWhiteSpace(waitResult.Message)
                        ? AppLocalization.T("Не удалось переподключить плагины после обновления HDT.", "Failed to re-attach plugins after HDT update.")
                        : waitResult.Message;
                    _onErrorShowSettings?.Invoke(err);
                    Close();
                    return;
            }
        }

        private async Task LaunchImmediatelyAsync()
        {
            if (_isClosing)
                return;

            _launchNowButton.IsEnabled = false;
            _cancelButton.IsEnabled = false;
            _statusText.Text = AppLocalization.T(
                "Запуск HDT с плагинами без ожидания обновления…",
                "Launching HDT with plugins without waiting for update…");

            var effectiveSettings = new LauncherSettings
            {
                CustomHdtExePath = !string.IsNullOrWhiteSpace(_hdtExePathOverride)
                    ? _hdtExePathOverride
                    : (_settings.CustomHdtExePath ?? string.Empty),
                AutoRestartIfRunningWithoutLoader = _settings.AutoRestartIfRunningWithoutLoader,
                AutoReattachAfterHdtUpdate = _settings.AutoReattachAfterHdtUpdate,
                CheckHdtUpdatesOnLaunch = _settings.CheckHdtUpdatesOnLaunch,
                CheckForUpdates = _settings.CheckForUpdates,
                Language = _settings.Language
            };

            var launch = await Task.Run(() =>
                _launcher.Launch(effectiveSettings, allowRestartWithoutPrompt: true, openManagerIfRunning: _openManagerAfter));

            if (_isClosing)
                return;

            if (launch.Status == LaunchStatus.Launched || launch.Status == LaunchStatus.AlreadyRunningWithLoader)
            {
                ResultExitCode = 0;
                Close();
            }
            else
            {
                ResultExitCode = 1;
                _onErrorShowSettings?.Invoke(launch.Message);
                Close();
            }
        }

        private void OnLaunchWithoutWaitingClick(object sender, RoutedEventArgs e)
        {
            _launchWithoutWaitingRequested = true;
            _launchNowButton.IsEnabled = false;
            _cancelButton.IsEnabled = false;
            try { _cts.Cancel(); } catch { }
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            _launchWithoutWaitingRequested = false;
            try { _cts.Cancel(); } catch { }
            ResultExitCode = 0;
            Close();
        }

        private void UpdatePhaseText(UpdateWaitPhase phase)
        {
            if (_isClosing)
                return;

            Dispatcher.BeginInvoke((Action)(() =>
            {
                if (_isClosing || _launchWithoutWaitingRequested)
                    return;

                switch (phase)
                {
                    case UpdateWaitPhase.WaitingForOldProcessExit:
                        _statusText.Text = AppLocalization.T(
                            "Ожидание завершения старого процесса HDT перед обновлением…",
                            "Waiting for previous HDT process to close for update…");
                        break;

                    case UpdateWaitPhase.WaitingForUpdater:
                        _statusText.Text = AppLocalization.T(
                            "HDT обновляется… После завершения плагины подключатся автоматически.",
                            "HDT is updating… Plugins will re-attach automatically once it finishes.");
                        break;

                    case UpdateWaitPhase.WaitingForHdtRestart:
                        _statusText.Text = AppLocalization.T(
                            "Обновление почти завершено — ожидание перезапуска HDT…",
                            "Update almost finished — waiting for HDT to restart…");
                        break;

                    case UpdateWaitPhase.Reattaching:
                        _statusText.Text = AppLocalization.T(
                            "HDT обновился — подключаю загрузчик плагинов…",
                            "HDT updated — re-attaching plugin loader…");
                        _launchNowButton.IsEnabled = false;
                        break;
                }
            }));
        }

        private static Button CreateButton(string text, RoutedEventHandler onClick, bool isAccent = false)
        {
            var btn = new Button
            {
                Content = text,
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 8, 0),
                Foreground = Brushes.White,
                Background = new SolidColorBrush(isAccent
                    ? Color.FromRgb(0x2F, 0x6F, 0xED)
                    : Color.FromRgb(0x2F, 0x36, 0x45)),
                BorderBrush = new SolidColorBrush(isAccent
                    ? Color.FromRgb(0x46, 0x82, 0xF5)
                    : Color.FromRgb(0x45, 0x4E, 0x63)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            btn.Click += onClick;
            return btn;
        }

        private void TryApplyWindowIcon()
        {
            try
            {
                Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
                    new Uri("pack://application:,,,/Assets/app.ico", UriKind.Absolute));
            }
            catch
            {
                // Keep default icon if resource lookup fails.
            }
        }
    }
}
