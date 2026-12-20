using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HdtPluginLoader.Core;
using Microsoft.Win32;

namespace HdtPluginLoader.UI
{
    internal sealed class LauncherWindow : Window
    {
        private readonly LauncherSettings _settings;
        private readonly HdtLauncherService _launcher;

        private TextBlock _hdtStatusText;
        private TextBlock _hdtPathText;
        private TextBlock _pluginsCountText;
        private TextBlock _autostartWarningText;
        private TextBlock _bannerText;
        private Border _bannerBorder;
        private Button _primaryLaunchButton;
        private Button _managePluginsButton;
        private CheckBox _autostartCheck;
        private CheckBox _autoRestartCheck;
        private CheckBox _checkHdtUpdatesOnLaunchCheck;
        private CheckBox _autoReattachUpdateCheck;
        private ComboBox _langCombo;
        private bool _updatingUi;
        private bool _launchInProgress;
        private bool _isClosed;
        private TextBlock _loaderUpdates;
        private UpdateCheckResult _loaderRelease;
        private bool _checkingLoader;

        public LauncherWindow(LauncherSettings settings, HdtLauncherService launcher, string initialBanner = null)
        {
            _settings = settings ?? new LauncherSettings();
            _launcher = launcher ?? new HdtLauncherService();

            Width = 620;
            Height = 610;
            MinWidth = 520;
            MinHeight = 490;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x2B));
            Foreground = new SolidColorBrush(Color.FromRgb(0xEC, 0xF0, 0xF5));
            TryApplyWindowIcon();

            Closed += (_, __) => _isClosed = true;

            BuildLayout();
            if (!string.IsNullOrWhiteSpace(initialBanner))
                ShowBanner(initialBanner, isError: true);
            RefreshStatus();

            if (_settings.CheckForUpdates)
                _ = CheckUpdatesAsync();
        }

        private void BuildLayout()
        {
            Title = "HDT Plugin Loader v" + GetVersionString();

            var root = new Grid { Margin = new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Header
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            _langCombo = new ComboBox
            {
                Height = 24,
                Padding = new Thickness(6, 0, 2, 0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            _langCombo.Items.Add(new ComboBoxItem { Content = "Auto", Tag = "" });
            _langCombo.Items.Add(new ComboBoxItem { Content = "Русский", Tag = "ru" });
            _langCombo.Items.Add(new ComboBoxItem { Content = "English", Tag = "en" });
            SelectLanguageCombo();
            _langCombo.SelectionChanged += OnLanguageChanged;
            DockPanel.SetDock(_langCombo, Dock.Right);
            header.Children.Add(_langCombo);

            var titleStack = new StackPanel();
            var title = new TextBlock
            {
                Text = "HDT Plugin Loader",
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            };
            title.Inlines.Add(new Run("  v" + GetVersionString())
            {
                FontSize = 14,
                Foreground = Brushes.LightSteelBlue
            });
            titleStack.Children.Add(title);
            _loaderUpdates = new TextBlock
            {
                Foreground = Brushes.LightSteelBlue,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 3, 0, 0)
            };
            RenderLoaderUpdates();
            titleStack.Children.Add(_loaderUpdates);
            header.Children.Add(titleStack);

            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // Launch and settings messages
            _bannerBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x26, 0x28)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xC9, 0x51, 0x5A)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 10),
                Visibility = Visibility.Collapsed
            };
            _bannerText = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = Brushes.White
            };
            _bannerBorder.Child = _bannerText;
            var body = new StackPanel();
            var scroll = new ScrollViewer
            {
                Content = body,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);
            body.Children.Add(_bannerBorder);

            // Status Card
            var statusCard = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x16, 0x19, 0x20)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x32, 0x39, 0x48)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var statusStack = new StackPanel();
            _hdtStatusText = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
            _hdtPathText = new TextBlock
            {
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x98, 0xA6, 0xBA)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            _pluginsCountText = new TextBlock
            {
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.FromRgb(0xC5, 0xCF, 0xDE)),
                Margin = new Thickness(0, 6, 0, 0)
            };
            statusStack.Children.Add(_hdtStatusText);
            statusStack.Children.Add(_hdtPathText);
            statusStack.Children.Add(_pluginsCountText);
            statusCard.Child = statusStack;
            body.Children.Add(statusCard);

            // Options & Action Controls
            var optionsStack = new StackPanel();

            var primaryRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            _primaryLaunchButton = CreateButton(
                AppLocalization.T("Запустить HDT с плагинами", "Launch HDT with Plugins"),
                OnLaunchClick,
                isAccent: true);
            _managePluginsButton = CreateButton(
                AppLocalization.T("Управление плагинами в HDT", "Manage Plugins in HDT"),
                OnManagePluginsClick);
            var openPluginsBtn = CreateButton(
                AppLocalization.T("Папка Plugins", "Plugins Folder"),
                OnOpenPluginsFolderClick);
            primaryRow.Children.Add(_primaryLaunchButton);
            primaryRow.Children.Add(_managePluginsButton);
            primaryRow.Children.Add(openPluginsBtn);
            optionsStack.Children.Add(primaryRow);

            var toolsRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            toolsRow.Children.Add(CreateButton(
                AppLocalization.T("Ярлык на рабочий стол", "Create Desktop Shortcut"),
                OnCreateShortcutClick));
            toolsRow.Children.Add(CreateButton(
                AppLocalization.T("Указать HDT вручную...", "Browse HDT..."),
                OnBrowseHdtClick));
            toolsRow.Children.Add(CreateButton(
                AppLocalization.T("Обновить статус", "Refresh"),
                (_, __) => RefreshStatus()));
            optionsStack.Children.Add(toolsRow);

            _autostartCheck = new CheckBox
            {
                Content = AppLocalization.T("Запускать HDT с плагинами при входе в Windows", "Launch HDT with plugins at Windows startup"),
                Foreground = Brushes.White,
                Margin = new Thickness(0, 4, 0, 4)
            };
            _autostartCheck.Checked += OnAutostartToggled;
            _autostartCheck.Unchecked += OnAutostartToggled;
            optionsStack.Children.Add(_autostartCheck);

            _autostartWarningText = new TextBlock
            {
                Text = AppLocalization.T(
                    "Совет: отключите встроенный автозапуск в настройках самого HDT, чтобы Windows не запускала HDT без плагинов.",
                    "Tip: disable HDT's own 'Start with Windows' setting so Windows does not start HDT without plugins."),
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xC6, 0x62)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(20, 0, 0, 6),
                Visibility = Visibility.Collapsed
            };
            optionsStack.Children.Add(_autostartWarningText);

            _autoRestartCheck = new CheckBox
            {
                Content = AppLocalization.T(
                    "Автоматически перезапускать HDT, если он уже открыт без плагинов",
                    "Automatically restart HDT if already running without plugins"),
                Foreground = Brushes.White,
                Margin = new Thickness(0, 4, 0, 4)
            };
            _autoRestartCheck.Checked += OnAutoRestartToggled;
            _autoRestartCheck.Unchecked += OnAutoRestartToggled;
            optionsStack.Children.Add(_autoRestartCheck);

            _checkHdtUpdatesOnLaunchCheck = new CheckBox
            {
                Content = AppLocalization.T(
                    "Проверять обновления HDT перед запуском и предлагать обновиться",
                    "Check for HDT updates before launching and prompt to update"),
                Foreground = Brushes.White,
                Margin = new Thickness(0, 4, 0, 4)
            };
            _checkHdtUpdatesOnLaunchCheck.Checked += OnCheckHdtUpdatesOnLaunchToggled;
            _checkHdtUpdatesOnLaunchCheck.Unchecked += OnCheckHdtUpdatesOnLaunchToggled;
            optionsStack.Children.Add(_checkHdtUpdatesOnLaunchCheck);

            _autoReattachUpdateCheck = new CheckBox
            {
                Content = AppLocalization.T(
                    "Автоматически переподключать плагины после автообновления HDT",
                    "Automatically re-attach plugins after HDT auto-updates"),
                Foreground = Brushes.White,
                Margin = new Thickness(0, 4, 0, 6)
            };
            _autoReattachUpdateCheck.Checked += OnAutoReattachUpdateToggled;
            _autoReattachUpdateCheck.Unchecked += OnAutoReattachUpdateToggled;
            optionsStack.Children.Add(_autoReattachUpdateCheck);

            optionsStack.Children.Add(new TextBlock
            {
                Text = AppLocalization.T(
                    "Подсказка: при обычном двойном клике по HDT-Plugin-Loader.exe сразу запускается HDT с плагинами. Чтобы открыть это окно позже, используйте меню «PLUGINS → Настройки лаунчера...» в HDT или удерживайте Shift при запуске.",
                    "Tip: double-clicking HDT-Plugin-Loader.exe launches HDT directly. To open this window again, use 'PLUGINS → Loader Settings...' inside HDT or hold Shift while launching."),
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x8D, 0x9B, 0xB0)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0)
            });

            body.Children.Add(optionsStack);

            // Footer
            var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
            var uninstallBtn = CreateButton(
                AppLocalization.T("Очистить интеграцию с HDT", "Clean Up HDT Integration"),
                OnUninstallClick);
            uninstallBtn.ToolTip = new TextBlock
            {
                MaxWidth = 360,
                TextWrapping = TextWrapping.Wrap,
                Text = AppLocalization.T(
                    "Отключает автозапуск лаунчера при входе в Windows и удаляет из папки HDT файл HdtPluginBootstrap.dll.\n\n" +
                    "Плагины и их настройки сохранятся. При следующем запуске HDT через лаунчер файл восстановится.",
                    "Disables the loader at Windows startup and removes HdtPluginBootstrap.dll from the HDT folder.\n\n" +
                    "Your plugins and settings are kept. The loader restores the file the next time it starts HDT.")
            };
            ToolTipService.SetShowDuration(uninstallBtn, 15000);
            uninstallBtn.Margin = new Thickness(0);
            DockPanel.SetDock(uninstallBtn, Dock.Left);
            footer.Children.Add(uninstallBtn);

            var closeBtn = CreateButton(AppLocalization.T("Закрыть", "Close"), (_, __) => Close());
            closeBtn.Margin = new Thickness(0);
            DockPanel.SetDock(closeBtn, Dock.Right);
            footer.Children.Add(closeBtn);

            var supportBtn = CreateButton(AppLocalization.T("Поддержать", "Donate"),
                (_, __) => new SupportWindow { Owner = this, Icon = Icon }.ShowDialog());
            supportBtn.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(supportBtn, Dock.Right);
            footer.Children.Add(supportBtn);

            var github = new Hyperlink(new Run("GitHub"))
            {
                NavigateUri = new Uri("https://github.com/numbereleven-a/HDT-Plugin-Loader"),
                Foreground = new SolidColorBrush(Color.FromRgb(0x9E, 0xC5, 0xFF)),
                ToolTip = new Image
                {
                    Source = new BitmapImage(new Uri("pack://application:,,,/Assets/GitHub.png")),
                    Width = 205,
                    Height = 205
                }
            };
            github.RequestNavigate += (_, e) => { OpenUrl(e.Uri.AbsoluteUri); e.Handled = true; };
            var githubLink = new TextBlock(github)
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0)
            };
            DockPanel.SetDock(githubLink, Dock.Right);
            footer.Children.Add(githubLink);

            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            Content = root;
        }

        private void RefreshStatus()
        {
            _updatingUi = true;
            try
            {
                var hdt = HdtLocator.Inspect(_settings.CustomHdtExePath);
                var pluginsDir = HdtLocator.GetDefaultPluginsDirectory();
                var portableDir = Path.Combine(_launcher.LoaderDirectory, "Plugins");
                var dllCount = HdtLocator.CountPluginDlls(pluginsDir, portableDir);

                if (!hdt.Found)
                {
                    _hdtStatusText.Text = AppLocalization.T("Hearthstone Deck Tracker не найден", "Hearthstone Deck Tracker not found");
                    _hdtStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x7A, 0x7A));
                    _hdtPathText.Text = AppLocalization.T("Нажмите «Указать HDT вручную...»", "Click 'Browse HDT...' to select HearthstoneDeckTracker.exe");
                    _primaryLaunchButton.IsEnabled = false;
                    _managePluginsButton.IsEnabled = false;
                }
                else if (hdt.IsRunning && hdt.IsLoaderAttached)
                {
                    _hdtStatusText.Text = AppLocalization.T(
                        "HDT v" + hdt.Version + " запущен (плагины активны, PID " + hdt.ProcessId + ")",
                        "HDT v" + hdt.Version + " running (plugins active, PID " + hdt.ProcessId + ")");
                    _hdtStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x5A, 0xE0, 0x93));
                    _hdtPathText.Text = hdt.ExePath;
                    _primaryLaunchButton.Content = AppLocalization.T("Показать окно HDT", "Focus HDT Window");
                    _primaryLaunchButton.IsEnabled = true;
                    _managePluginsButton.IsEnabled = true;
                }
                else if (hdt.IsRunning)
                {
                    _hdtStatusText.Text = AppLocalization.T(
                        "HDT v" + hdt.Version + " запущен БЕЗ плагинов (PID " + hdt.ProcessId + ")",
                        "HDT v" + hdt.Version + " running WITHOUT plugins (PID " + hdt.ProcessId + ")");
                    _hdtStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xF5, 0xC6, 0x62));
                    _hdtPathText.Text = hdt.ExePath;
                    _primaryLaunchButton.Content = AppLocalization.T("Перезапустить HDT с плагинами", "Restart HDT with Plugins");
                    _primaryLaunchButton.IsEnabled = true;
                    _managePluginsButton.IsEnabled = false;
                }
                else
                {
                    _hdtStatusText.Text = AppLocalization.T(
                        "HDT v" + hdt.Version + " найден (не запущен)",
                        "HDT v" + hdt.Version + " found (not running)");
                    _hdtStatusText.Foreground = Brushes.White;
                    _hdtPathText.Text = hdt.ExePath;
                    _primaryLaunchButton.Content = AppLocalization.T("Запустить HDT с плагинами", "Launch HDT with Plugins");
                    _primaryLaunchButton.IsEnabled = true;
                    _managePluginsButton.IsEnabled = false;
                }

                _pluginsCountText.Text = string.Format(
                    AppLocalization.T("Файлов .dll в папке Plugins: {0}  ({1})", ".dll files in Plugins folder: {0}  ({1})"),
                    dllCount,
                    pluginsDir);

                var autostart = SystemIntegration.IsLoaderAutostartEnabled();
                _autostartCheck.IsChecked = autostart;
                _autostartWarningText.Visibility = autostart && SystemIntegration.IsHdtNativeAutostartEnabled()
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                _autoRestartCheck.IsChecked = _settings.AutoRestartIfRunningWithoutLoader;
                _checkHdtUpdatesOnLaunchCheck.IsChecked = _settings.CheckHdtUpdatesOnLaunch;
                _autoReattachUpdateCheck.IsChecked = _settings.AutoReattachAfterHdtUpdate;
            }
            finally
            {
                _updatingUi = false;
            }
        }

        private async void OnLaunchClick(object sender, RoutedEventArgs e)
        {
            if (_launchInProgress)
                return;

            _launchInProgress = true;
            var layout = (Grid)Content;
            layout.IsEnabled = false;
            try
            {
                if (await LaunchUpdates.HandleAsync(_settings, _launcher, openManager: false, owner: this))
                    return;

                var res = await Task.Run(() => _launcher.Launch(_settings, allowRestartWithoutPrompt: true));
                if (_isClosed)
                    return;

                if (res.Status == LaunchStatus.AlreadyRunningWithLoader
                    || res.Status == LaunchStatus.Launched)
                {
                    ShowBanner(
                        AppLocalization.T("HDT запущен с поддержкой плагинов.", "HDT is running with plugin support."),
                        isError: false);
                }
                else
                {
                    ShowBanner(res.Message, isError: true);
                }
            }
            catch (Exception ex)
            {
                if (!_isClosed)
                    ShowBanner(ex.Message, isError: true);
            }
            finally
            {
                _launchInProgress = false;
                if (!_isClosed)
                {
                    layout.IsEnabled = true;
                    RefreshStatus();
                }
            }
        }

        private void OnManagePluginsClick(object sender, RoutedEventArgs e)
        {
            var hdt = HdtLocator.Inspect(_settings.CustomHdtExePath);
            if (hdt.IsRunning && hdt.IsLoaderAttached)
            {
                HdtLocator.FocusProcessWindow(hdt.ProcessId);
                HdtLocator.SignalShowPluginManager(hdt.ProcessId);
            }
        }

        private void OnOpenPluginsFolderClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var dir = HdtLocator.GetDefaultPluginsDirectory();
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowBanner(ex.Message, isError: true);
            }
        }

        private void OnCreateShortcutClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var exe = Assembly.GetExecutingAssembly().Location;
                var path = SystemIntegration.CreateDesktopShortcut(exe);
                ShowBanner(
                    AppLocalization.T("Ярлык создан: ", "Shortcut created: ") + path,
                    isError: false);
            }
            catch (Exception ex)
            {
                ShowBanner(ex.Message, isError: true);
            }
        }

        private void OnBrowseHdtClick(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Select HearthstoneDeckTracker.exe",
                Filter = "Hearthstone Deck Tracker|HearthstoneDeckTracker.exe;Hearthstone Deck Tracker.exe|Executable (*.exe)|*.exe"
            };
            if (dlg.ShowDialog(this) == true)
            {
                _settings.CustomHdtExePath = HdtLocator.ResolveHdtExecutable(dlg.FileName);
                SaveSettingsSafe();
                RefreshStatus();
            }
        }

        private void OnAutostartToggled(object sender, RoutedEventArgs e)
        {
            if (_updatingUi)
                return;

            try
            {
                var enabled = _autostartCheck.IsChecked == true;
                SystemIntegration.SetLoaderAutostart(enabled, Assembly.GetExecutingAssembly().Location);
                RefreshStatus();
            }
            catch (Exception ex)
            {
                ShowBanner(ex.Message, isError: true);
                RefreshStatus();
            }
        }

        private void OnAutoRestartToggled(object sender, RoutedEventArgs e)
        {
            if (_updatingUi)
                return;

            _settings.AutoRestartIfRunningWithoutLoader = _autoRestartCheck.IsChecked == true;
            SaveSettingsSafe();
        }

        private void OnCheckHdtUpdatesOnLaunchToggled(object sender, RoutedEventArgs e)
        {
            if (_updatingUi)
                return;

            _settings.CheckHdtUpdatesOnLaunch = _checkHdtUpdatesOnLaunchCheck.IsChecked == true;
            SaveSettingsSafe();
        }

        private void OnAutoReattachUpdateToggled(object sender, RoutedEventArgs e)
        {
            if (_updatingUi)
                return;

            _settings.AutoReattachAfterHdtUpdate = _autoReattachUpdateCheck.IsChecked == true;
            SaveSettingsSafe();
        }

        private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingUi)
                return;

            if (_langCombo.SelectedItem is ComboBoxItem item)
            {
                var lang = item.Tag as string ?? string.Empty;
                if (!string.Equals(_settings.Language, lang, StringComparison.OrdinalIgnoreCase))
                {
                    _settings.Language = lang;
                    SaveSettingsSafe();
                    AppLocalization.ApplyLanguage(lang);
                    BuildLayout();
                    RefreshStatus();
                }
            }
        }

        private void SaveSettingsSafe()
        {
            try
            {
                _settings.Save();
            }
            catch (Exception ex)
            {
                ShowBanner(
                    AppLocalization.T("Не удалось сохранить настройки: ", "Failed to save settings: ") + ex.Message,
                    isError: true);
            }
        }

        private void OnUninstallClick(object sender, RoutedEventArgs e)
        {
            var hdt = HdtLocator.Inspect(_settings.CustomHdtExePath);
            if (hdt.IsRunning && hdt.IsLoaderAttached)
            {
                ShowBanner(
                    AppLocalization.T("Сначала закройте HDT, чтобы удалить HdtPluginBootstrap.dll.", "Close HDT first before removing HdtPluginBootstrap.dll."),
                    isError: true);
                return;
            }

            try
            {
                SystemIntegration.SetLoaderAutostart(false, Assembly.GetExecutingAssembly().Location);
                if (!hdt.Found)
                {
                    ShowBanner(AppLocalization.T(
                        "Автозапуск лаунчера отключён. HDT не найден. Удаление HdtPluginBootstrap.dll пропущено.",
                        "Loader autostart is disabled. HDT was not found. Skipped removal of HdtPluginBootstrap.dll."),
                        isError: true);
                }
                else if (!BootstrapStager.RemoveStaged(hdt.ExePath, out var err))
                {
                    ShowBanner(err, isError: true);
                }
                else
                {
                    ShowBanner(AppLocalization.T(
                        "Интеграция с HDT очищена. Автозапуск лаунчера отключён.",
                        "HDT integration cleaned up. Loader autostart is disabled."), isError: false);
                }
                RefreshStatus();
            }
            catch (Exception ex)
            {
                ShowBanner(ex.Message, isError: true);
            }
        }

        private async Task CheckUpdatesAsync()
        {
            if (_checkingLoader)
                return;

            _checkingLoader = true;
            RenderLoaderUpdates();
            _loaderRelease = await UpdateChecker.CheckLatestAsync(GetCurrentAppVersion());
            _checkingLoader = false;
            if (!_isClosed)
                RenderLoaderUpdates();
        }

        private void RenderLoaderUpdates()
        {
            var line = _loaderUpdates.Inlines;
            line.Clear();
            if (_checkingLoader)
            {
                line.Add(AppLocalization.T("Проверяем версию загрузчика на GitHub…", "Checking the loader version on GitHub…"));
                return;
            }

            var check = new Hyperlink(new Run(AppLocalization.T("Проверить обновления", "Check for updates")))
            {
                Foreground = Brushes.LightSkyBlue
            };
            check.Click += async (_, __) => await CheckUpdatesAsync();
            line.Add(check);
            if (_loaderRelease == null)
                return;

            line.Add("   ·   ");
            if (string.IsNullOrEmpty(_loaderRelease.LatestVersion))
            {
                line.Add(new Run(AppLocalization.T("Не удалось проверить версию на GitHub", "Could not check GitHub"))
                    { Foreground = Brushes.SandyBrown });
            }
            else if (_loaderRelease.UpdateAvailable)
            {
                var release = new Hyperlink(new Run(AppLocalization.T("Открыть релиз ", "Open release ") + _loaderRelease.LatestVersion))
                {
                    Foreground = Brushes.LightGreen,
                    ToolTip = AppLocalization.T("Открыть релиз на GitHub", "Open release on GitHub")
                };
                release.Click += (_, __) =>
                {
                    if (!OpenUrl(_loaderRelease.ReleaseUrl))
                        ShowBanner(AppLocalization.T("Не удалось открыть GitHub.", "Could not open GitHub."), isError: true);
                };
                line.Add(release);
            }
            else
            {
                line.Add("GitHub " + _loaderRelease.LatestVersion + AppLocalization.T(" — обновлений нет", " — no updates"));
            }
        }

        private void ShowBanner(string message, bool isError)
        {
            _bannerText.Text = message;
            _bannerBorder.Background = new SolidColorBrush(isError
                ? Color.FromRgb(0x3A, 0x26, 0x28)
                : Color.FromRgb(0x1E, 0x33, 0x29));
            _bannerBorder.BorderBrush = new SolidColorBrush(isError
                ? Color.FromRgb(0xC9, 0x51, 0x5A)
                : Color.FromRgb(0x47, 0xB8, 0x7A));
            _bannerBorder.Visibility = Visibility.Visible;
        }

        private void SelectLanguageCombo()
        {
            _updatingUi = true;
            try
            {
                foreach (ComboBoxItem item in _langCombo.Items)
                {
                    if (string.Equals(item.Tag as string ?? string.Empty, _settings.Language ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                    {
                        _langCombo.SelectedItem = item;
                        return;
                    }
                }
                _langCombo.SelectedIndex = 0;
            }
            finally
            {
                _updatingUi = false;
            }
        }

        private static Button CreateButton(string text, RoutedEventHandler onClick, bool isAccent = false)
        {
            var btn = new Button
            {
                Content = text,
                Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(0, 0, 8, 6),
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

        public static Version GetCurrentAppVersion(Assembly assembly = null)
        {
            var asm = assembly ?? Assembly.GetExecutingAssembly();
            var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            if (infoAttr != null && UpdateChecker.TryParseVersion(infoAttr.InformationalVersion, out var parsed))
                return parsed;

            return asm.GetName().Version ?? new Version(1, 0, 0, 0);
        }

        public static string GetVersionString(Assembly assembly = null)
        {
            var asm = assembly ?? Assembly.GetExecutingAssembly();
            var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            if (!string.IsNullOrWhiteSpace(infoAttr?.InformationalVersion))
            {
                var raw = infoAttr.InformationalVersion.Trim();
                var plusIndex = raw.IndexOf('+');
                if (plusIndex > 0)
                    raw = raw.Substring(0, plusIndex);
                if (!string.IsNullOrWhiteSpace(raw))
                    return raw;
            }

            var v = asm.GetName().Version;
            return v == null ? "1.0.0" : v.Major + "." + v.Minor + "." + Math.Max(0, v.Build);
        }

        internal static bool OpenUrl(string url)
        {
            try
            {
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                    || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                    return false;

                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
