using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HdtPluginLoader.Core;

namespace HdtPluginLoader.UI
{
    internal sealed class HdtUpdatePromptWindow : Window
    {
        private readonly HdtUpdateCheckInfo _updateInfo;
        private readonly LauncherSettings _settings;
        private readonly HdtLauncherService _launcher;
        private readonly bool _openManagerAfter;

        private readonly TextBlock _headingText;
        private readonly TextBlock _detailsText;
        private readonly ProgressBar _progressBar;
        private readonly Button _updateButton;
        private readonly Button _skipButton;
        private readonly Button _cancelButton;

        private CancellationTokenSource _downloadCts;
        private bool _isBusy;
        private bool _isApplying;
        private bool _launchWithoutUpdateAfterCancel;
        private bool _isClosed;

        public string ErrorMessage { get; private set; }

        public HdtUpdatePromptWindow(
            HdtUpdateCheckInfo updateInfo,
            LauncherSettings settings,
            HdtLauncherService launcher,
            bool openManagerAfter)
        {
            _updateInfo = updateInfo ?? throw new ArgumentNullException(nameof(updateInfo));
            _settings = settings ?? new LauncherSettings();
            _launcher = launcher ?? new HdtLauncherService();
            _openManagerAfter = openManagerAfter;

            Title = "HDT Plugin Loader";
            Width = 500;
            Height = _updateInfo.RequiresInstaller ? 255 : 225;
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

            _headingText = new TextBlock
            {
                Text = AppLocalization.T(
                    "Доступно обновление Hearthstone Deck Tracker",
                    "Hearthstone Deck Tracker Update Available"),
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            };
            Grid.SetRow(_headingText, 0);
            root.Children.Add(_headingText);

            _detailsText = new TextBlock
            {
                Text = BuildInitialPromptText(),
                FontSize = 12.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0xC5, 0xCF, 0xDE)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 12)
            };
            Grid.SetRow(_detailsText, 1);
            root.Children.Add(_detailsText);

            _progressBar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Height = 8,
                VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromRgb(0x2D, 0x33, 0x42)),
                Foreground = new SolidColorBrush(Color.FromRgb(0x46, 0x82, 0xF5)),
                BorderThickness = new Thickness(0),
                Visibility = Visibility.Collapsed
            };
            Grid.SetRow(_progressBar, 2);
            root.Children.Add(_progressBar);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };

            _updateButton = CreateButton(
                _updateInfo.RequiresInstaller
                    ? AppLocalization.T("Скачать установщик", "Download Installer")
                    : AppLocalization.T("Обновить и запустить", "Update & Launch"),
                OnUpdateClick,
                isAccent: true);
            _updateButton.IsDefault = true;

            _skipButton = CreateButton(
                AppLocalization.T("Не обновлять", "Launch Without Updating"),
                OnSkipClick);

            _cancelButton = CreateButton(
                AppLocalization.T("Отмена", "Cancel"),
                OnCancelClick);
            _cancelButton.Margin = new Thickness(0);
            _cancelButton.IsCancel = true;

            buttons.Children.Add(_updateButton);
            buttons.Children.Add(_skipButton);
            buttons.Children.Add(_cancelButton);

            Grid.SetRow(buttons, 3);
            root.Children.Add(buttons);

            Content = root;

            Closing += (_, e) =>
            {
                if (_isApplying)
                {
                    e.Cancel = true;
                    return;
                }

                _launchWithoutUpdateAfterCancel = false;
                try { _downloadCts?.Cancel(); } catch { }
            };
            Closed += (_, __) =>
            {
                _isClosed = true;
                _downloadCts?.Dispose();
                _downloadCts = null;
            };
        }

        private string BuildInitialPromptText()
        {
            if (_updateInfo.RequiresInstaller)
                return string.Format(AppLocalization.T(
                    "HDT {0} → {1}\n\nДля обновления этой версии нужен официальный установщик. Запустите скачанный HDT-Installer.exe, затем закройте HDT и снова откройте лаунчер.",
                    "HDT {0} → {1}\n\nThis version requires the official installer. Run the downloaded HDT-Installer.exe, then close HDT and reopen the launcher."),
                    _updateInfo.InstalledVersionText, _updateInfo.LatestVersionText);

            var sizeNote = string.Empty;
            if (_updateInfo.AlreadyDownloaded)
            {
                sizeNote = AppLocalization.T(" (уже скачано)", " (already downloaded)");
            }
            else if (_updateInfo.ExpectedSize > 0)
            {
                var mb = (_updateInfo.ExpectedSize / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture);
                sizeNote = AppLocalization.T(" (" + mb + " МБ)", " (" + mb + " MB)");
            }

            return string.Format(
                AppLocalization.T(
                    "Текущая версия: {0}  →  Новая версия: {1}{2}\n\nОбновить HDT перед запуском и сразу открыть его с плагинами?",
                    "Installed version: {0}  →  New version: {1}{2}\n\nUpdate HDT before launching and start directly with plugins?"),
                _updateInfo.InstalledVersionText,
                _updateInfo.LatestVersionText,
                sizeNote);
        }

        private async void OnUpdateClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
                return;

            if (_updateInfo.RequiresInstaller)
            {
                if (LauncherWindow.OpenUrl("https://github.com/HearthSim/HDT-Releases/releases/latest/download/HDT-Installer.exe"))
                    Close();
                else
                    _detailsText.Text = AppLocalization.T(
                        "Не удалось открыть браузер. Скачайте HDT-Installer.exe со страницы релизов HearthSim/HDT-Releases на GitHub.",
                        "Could not open the browser. Download HDT-Installer.exe from HearthSim/HDT-Releases on GitHub.");
                return;
            }

            _isBusy = true;
            _launchWithoutUpdateAfterCancel = false;
            _downloadCts = new CancellationTokenSource();

            _updateButton.Visibility = Visibility.Collapsed;
            _cancelButton.Visibility = Visibility.Collapsed;
            _skipButton.Content = AppLocalization.T("Отменить и запустить без обновления", "Cancel & Launch Without Update");
            _skipButton.Margin = new Thickness(0);
            _progressBar.Visibility = Visibility.Visible;
            _progressBar.IsIndeterminate = _updateInfo.AlreadyDownloaded;
            _detailsText.Text = _updateInfo.AlreadyDownloaded
                ? AppLocalization.T("Установка обновления HDT… Пожалуйста, подождите.", "Installing HDT update… Please wait.")
                : AppLocalization.T("Скачивание обновления HDT…", "Downloading HDT update…");

            var result = await HdtUpdateService.DownloadAndApplyUpdateAsync(
                _updateInfo,
                OnUpdateProgress,
                _downloadCts.Token);

            _isApplying = false;
            if (_isClosed)
                return;

            if (result.Cancelled)
            {
                if (_launchWithoutUpdateAfterCancel)
                {
                    await LaunchHdtDirectlyAsync(skipHdtUpdate: true);
                    return;
                }

                Close();
                return;
            }

            if (!result.Success)
            {
                ErrorMessage = string.IsNullOrWhiteSpace(result.Error)
                    ? AppLocalization.T("Не удалось обновить HDT.", "Failed to update HDT.")
                    : AppLocalization.T("Ошибка обновления HDT: ", "HDT update failed: ") + result.Error;

                Close();
                return;
            }

            _skipButton.IsEnabled = false;
            _progressBar.IsIndeterminate = true;
            _detailsText.Text = AppLocalization.T(
                "HDT обновлён до " + _updateInfo.LatestVersionText + " — запускаю с плагинами…",
                "HDT updated to " + _updateInfo.LatestVersionText + " — launching with plugins…");

            await LaunchHdtDirectlyAsync(skipHdtUpdate: false);
        }

        private async void OnSkipClick(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
            {
                if (_isApplying)
                    return;

                _launchWithoutUpdateAfterCancel = true;
                _skipButton.IsEnabled = false;
                try { _downloadCts?.Cancel(); } catch { }
                return;
            }

            _isBusy = true;
            await LaunchHdtDirectlyAsync(skipHdtUpdate: true);
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            if (_isApplying)
                return;

            _launchWithoutUpdateAfterCancel = false;
            try { _downloadCts?.Cancel(); } catch { }

            Close();
        }

        private void OnUpdateProgress(HdtUpdateProgress progress)
        {
            if (_isClosed || progress == null)
                return;

            Dispatcher.BeginInvoke((Action)(() =>
            {
                if (_isClosed)
                    return;

                if (progress.IsApplying)
                {
                    _isApplying = true;
                    _skipButton.IsEnabled = false;
                    _progressBar.IsIndeterminate = true;
                    _detailsText.Text = AppLocalization.T(
                        "Установка обновления HDT (не закрывайте окно)…",
                        "Installing HDT update (please do not close this window)…");
                    return;
                }

                if (progress.Percent.HasValue)
                {
                    _progressBar.IsIndeterminate = false;
                    _progressBar.Value = progress.Percent.Value;
                    var dlMb = (progress.BytesDownloaded / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture);
                    var totMb = (progress.TotalBytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture);
                    var pct = ((int)Math.Round(progress.Percent.Value)).ToString(CultureInfo.InvariantCulture);
                    _detailsText.Text = AppLocalization.T(
                        string.Format("Скачивание обновления HDT {0}… {1} / {2} МБ ({3}%)", _updateInfo.LatestVersionText, dlMb, totMb, pct),
                        string.Format("Downloading HDT {0}… {1} / {2} MB ({3}%)", _updateInfo.LatestVersionText, dlMb, totMb, pct));
                }
                else
                {
                    _progressBar.IsIndeterminate = true;
                }
            }));
        }

        private async Task LaunchHdtDirectlyAsync(bool skipHdtUpdate)
        {
            if (_isClosed)
                return;

            _updateButton.IsEnabled = false;
            _skipButton.IsEnabled = false;
            _cancelButton.IsEnabled = false;
            _progressBar.Visibility = Visibility.Visible;
            _progressBar.IsIndeterminate = true;
            _detailsText.Text = AppLocalization.T(
                "Запуск Hearthstone Deck Tracker с плагинами…",
                "Launching Hearthstone Deck Tracker with plugins…");

            var launch = await Task.Run(() =>
                _launcher.Launch(_settings, allowRestartWithoutPrompt: _settings.AutoRestartIfRunningWithoutLoader, openManagerIfRunning: _openManagerAfter, skipHdtUpdate: skipHdtUpdate));

            if (_isClosed)
                return;

            if (launch.Status != LaunchStatus.Launched && launch.Status != LaunchStatus.AlreadyRunningWithLoader)
                ErrorMessage = string.IsNullOrWhiteSpace(launch.Message)
                    ? AppLocalization.T("Не удалось запустить HDT.", "Failed to launch HDT.")
                    : launch.Message;
            Close();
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
