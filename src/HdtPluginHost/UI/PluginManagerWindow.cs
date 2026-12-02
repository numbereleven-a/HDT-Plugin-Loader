using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HdtPluginHost.Diagnostics;
using HdtPluginHost.Runtime;

namespace HdtPluginHost.UI
{
    internal sealed class PluginManagerWindow : Window
    {
        private static readonly bool IsRussian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("ru", StringComparison.OrdinalIgnoreCase);

        private readonly PluginHostManager _manager;
        private readonly string _hdtVersion;
        private readonly StackPanel _listPanel;
        private readonly TextBlock _statusText;

        public PluginManagerWindow(PluginHostManager manager, string hdtVersion)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _hdtVersion = string.IsNullOrWhiteSpace(hdtVersion) ? "unknown" : hdtVersion;

            Title = T("HDT Plugin Loader — Управление плагинами", "HDT Plugin Loader — Manage Plugins");
            Width = 680;
            Height = 520;
            MinWidth = 540;
            MinHeight = 360;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x22, 0x2B));
            Foreground = new SolidColorBrush(Color.FromRgb(0xEC, 0xF0, 0xF5));
            try
            {
                Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
                    new Uri("pack://application:,,,/HdtPluginHost;component/Assets/app.ico", UriKind.Absolute));
            }
            catch
            {
                // Keep default icon if resource lookup fails.
            }

            var root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Header
            var headerPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            headerPanel.Children.Add(new TextBlock
            {
                Text = T("Установленные плагины HDT", "Installed HDT Plugins"),
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            });

            _statusText = new TextBlock
            {
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0xA6, 0xB3, 0xC6)),
                Margin = new Thickness(0, 3, 0, 0)
            };
            headerPanel.Children.Add(_statusText);
            Grid.SetRow(headerPanel, 0);
            root.Children.Add(headerPanel);

            // Plugin list
            var scrollBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x16, 0x19, 0x20)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x32, 0x39, 0x48)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8)
            };

            _listPanel = new StackPanel();
            scrollBorder.Child = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _listPanel
            };
            Grid.SetRow(scrollBorder, 1);
            root.Children.Add(scrollBorder);

            // Footer buttons
            var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
            var leftButtons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(leftButtons, Dock.Left);

            leftButtons.Children.Add(CreateButton(T("Обновить список", "Rescan"), OnRescanClick));
            leftButtons.Children.Add(CreateButton(T("Папка плагинов", "Plugins Folder"), OnOpenPluginsFolderClick));
            leftButtons.Children.Add(CreateButton(T("Лог", "Open Log"), OnOpenLogClick));
            leftButtons.Children.Add(CreateButton(T("Настройки лаунчера", "Loader Settings"), OnOpenLoaderSettingsClick));
            footer.Children.Add(leftButtons);

            var closeBtn = CreateButton(T("Закрыть", "Close"), (_, __) => Close(), isAccent: true);
            closeBtn.Margin = new Thickness(0);
            DockPanel.SetDock(closeBtn, Dock.Right);
            footer.Children.Add(closeBtn);

            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            Content = root;

            _manager.PluginsChanged += OnPluginsChanged;
            Closed += (_, __) => _manager.PluginsChanged -= OnPluginsChanged;

            RebuildList();
        }

        private void OnPluginsChanged()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke((Action)RebuildList);
                return;
            }
            RebuildList();
        }

        private void RebuildList()
        {
            var plugins = _manager.GetPluginsSnapshot();
            var activeCount = plugins.Count(p => p.IsEnabled && p.IsLoaded);
            var hooks = _manager.EventBridgeStatus;

            _statusText.Text = string.Format(
                T("HDT {0}  •  Хуки событий: {1}/{2}  •  Активно плагинов: {3} из {4}",
                  "HDT {0}  •  Event hooks: {1}/{2}  •  Active plugins: {3} / {4}"),
                _hdtVersion,
                hooks.ActiveHooks,
                hooks.TotalHooks,
                activeCount,
                plugins.Count);

            _listPanel.Children.Clear();

            if (plugins.Count == 0)
            {
                _listPanel.Children.Add(new TextBlock
                {
                    Text = T(
                        "Плагины не найдены.\nПоложите .dll плагинов в папку Plugins (кнопка «Папка плагинов» ниже) и нажмите «Обновить список».",
                        "No plugins found.\nDrop plugin .dll files into the Plugins folder (click 'Plugins Folder' below) and click 'Rescan'."),
                    Foreground = new SolidColorBrush(Color.FromRgb(0x98, 0xA6, 0xBA)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(8, 14, 8, 14),
                    FontSize = 13
                });
                return;
            }

            foreach (var plugin in plugins.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                _listPanel.Children.Add(BuildPluginCard(plugin));
            }
        }

        private UIElement BuildPluginCard(PluginRecord plugin)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x23, 0x28, 0x34)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x34, 0x3C, 0x4D)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 8)
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var toggle = new CheckBox
            {
                IsChecked = plugin.IsEnabled,
                IsEnabled = plugin.Instance != null,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            toggle.Checked += (_, __) => _manager.SetEnabled(plugin, true);
            toggle.Unchecked += (_, __) => _manager.SetEnabled(plugin, false);
            Grid.SetColumn(toggle, 0);
            grid.Children.Add(toggle);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(new TextBlock
            {
                Text = plugin.Name,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = "  v" + plugin.DisplayVersion + (string.IsNullOrWhiteSpace(plugin.Author) ? "" : " • " + plugin.Author),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(0x98, 0xA6, 0xBA)),
                VerticalAlignment = VerticalAlignment.Bottom
            });
            info.Children.Add(titleRow);

            if (!string.IsNullOrWhiteSpace(plugin.Description))
            {
                info.Children.Add(new TextBlock
                {
                    Text = plugin.Description,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(0xC5, 0xCF, 0xDE)),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 3, 10, 0)
                });
            }

            var statusColor = !string.IsNullOrEmpty(plugin.LastError)
                ? Color.FromRgb(0xFF, 0x7A, 0x7A)
                : plugin.IsEnabled && plugin.IsLoaded
                    ? Color.FromRgb(0x5A, 0xE0, 0x93)
                    : Color.FromRgb(0x98, 0xA6, 0xBA);

            var statusLabel = !string.IsNullOrEmpty(plugin.LastError)
                ? T("Ошибка: ", "Error: ") + plugin.LastError
                : plugin.IsEnabled && plugin.IsLoaded
                    ? T("Активен", "Active") + " (" + plugin.FileName + ")"
                    : T("Выключен", "Disabled") + " (" + plugin.FileName + ")";

            info.Children.Add(new TextBlock
            {
                Text = statusLabel,
                FontSize = 11,
                Foreground = new SolidColorBrush(statusColor),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 10, 0)
            });

            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var settingsBtn = CreateButton(plugin.ButtonText, (_, __) => _manager.OpenPluginSettings(plugin));
            settingsBtn.IsEnabled = plugin.Instance != null && plugin.IsEnabled && plugin.IsLoaded;
            settingsBtn.Margin = new Thickness(8, 0, 0, 0);
            settingsBtn.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(settingsBtn, 2);
            grid.Children.Add(settingsBtn);

            card.Child = grid;
            return card;
        }

        private Button CreateButton(string text, RoutedEventHandler onClick, bool isAccent = false)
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

        private void OnRescanClick(object sender, RoutedEventArgs e)
        {
            _manager.DiscoverAndLoadAll();
            RebuildList();
        }

        private void OnOpenPluginsFolderClick(object sender, RoutedEventArgs e)
        {
            try
            {
                _manager.EnsurePrimaryPluginsDirectory();
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _manager.PrimaryPluginsDirectory + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to open plugins folder.", ex);
            }
        }

        private void OnOpenLogClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var logPath = HostLogger.LogFilePath;
                if (File.Exists(logPath))
                    Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true });
                else
                {
                    var dir = Path.GetDirectoryName(logPath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
                    }
                }
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to open host log.", ex);
            }
        }

        private void OnOpenLoaderSettingsClick(object sender, RoutedEventArgs e)
        {
            try
            {
                var exePath = Path.Combine(_manager.LoaderDirectory, "HDT-Plugin-Loader.exe");
                if (File.Exists(exePath))
                {
                    Process.Start(new ProcessStartInfo(exePath, "--settings") { UseShellExecute = true });
                }
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to launch loader settings.", ex);
            }
        }

        private static string T(string ru, string en) => IsRussian ? ru : en;
    }
}
