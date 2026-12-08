using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HdtPluginHost.Diagnostics;
using HdtPluginHost.Runtime;

namespace HdtPluginHost.UI
{
    internal sealed class HdtMenuInjector
    {
        private const string ShowManagerEventPrefix = "Local\\HDT-Plugin-Loader-ShowManager-";
        private const int MaxLayoutRetries = 20;

        private readonly PluginHostManager _manager;
        private readonly Window _mainWindow;
        private readonly string _hdtVersion;

        private Menu _hostMenu;
        private MenuItem _pluginsRootMenu;
        private PluginManagerWindow _managerWindow;
        private EventWaitHandle _showManagerSignal;
        private volatile bool _stopped;
        private bool _menuDirty = true;
        private bool _subscribedPluginsChanged;
        private bool _retrySubscribed;
        private int _layoutRetryCount;
        private DateTime _lastLayoutRetryUtc = DateTime.MinValue;

        public HdtMenuInjector(PluginHostManager manager, Window mainWindow, string hdtVersion)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _mainWindow = mainWindow;
            _hdtVersion = hdtVersion ?? string.Empty;
        }

        public bool Attach()
        {
            if (_mainWindow == null || _stopped)
                return false;

            try
            {
                // Always start the external ShowManager listener even if the menu visual tree
                // is not ready yet (e.g., when HDT starts minimized to tray).
                StartExternalSignalListener();

                _hostMenu = FindMainWindowMenu(_mainWindow);
                if (_hostMenu == null)
                {
                    if (!_retrySubscribed)
                    {
                        _retrySubscribed = true;
                        HostLogger.Warn("Could not locate MainWindow Menu control; retrying when MainWindow layout/visibility updates.");
                        if (!_mainWindow.IsLoaded)
                            _mainWindow.Loaded += OnMainWindowLoadedRetry;
                        _mainWindow.IsVisibleChanged += OnMainWindowVisibleRetry;
                        _mainWindow.LayoutUpdated += OnMainWindowLayoutRetry;
                    }
                    return false;
                }

                UnsubscribeAttachRetries();
                InstallPluginsMenuItem();
                if (!_subscribedPluginsChanged)
                {
                    _manager.PluginsChanged += OnPluginsChanged;
                    _subscribedPluginsChanged = true;
                }
                return true;
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to attach Plugins menu to HDT MainWindow.", ex);
                return false;
            }
        }

        public void ShowManagerWindow()
        {
            if (_mainWindow == null)
                return;

            _mainWindow.Dispatcher.BeginInvoke((Action)(() =>
            {
                try
                {
                    if (_managerWindow != null && _managerWindow.IsLoaded)
                    {
                        if (_managerWindow.WindowState == WindowState.Minimized)
                            _managerWindow.WindowState = WindowState.Normal;
                        _managerWindow.Activate();
                        return;
                    }

                    _managerWindow = new PluginManagerWindow(_manager, _hdtVersion);
                    if (_mainWindow.IsVisible)
                        _managerWindow.Owner = _mainWindow;
                    else
                        _managerWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;

                    _managerWindow.Closed += (_, __) => _managerWindow = null;
                    _managerWindow.Show();
                    _managerWindow.Activate();
                }
                catch (Exception ex)
                {
                    HostLogger.Error("Failed to open Plugin Manager window.", ex);
                }
            }));
        }

        public void Detach()
        {
            _stopped = true;
            if (_subscribedPluginsChanged)
            {
                _manager.PluginsChanged -= OnPluginsChanged;
                _subscribedPluginsChanged = false;
            }

            try
            {
                if (_mainWindow != null)
                {
                    Action uiCleanup = () =>
                    {
                        UnsubscribeAttachRetries();
                        if (_managerWindow != null)
                        {
                            try { _managerWindow.Close(); } catch { }
                            _managerWindow = null;
                        }
                        if (_hostMenu != null && _pluginsRootMenu != null)
                        {
                            _pluginsRootMenu.SubmenuOpened -= OnRootSubmenuOpened;
                            _hostMenu.Items.Remove(_pluginsRootMenu);
                        }
                    };

                    if (_mainWindow.Dispatcher.CheckAccess())
                        uiCleanup();
                    else
                        _mainWindow.Dispatcher.BeginInvoke(uiCleanup);
                }
            }
            catch
            {
                // Ignore UI cleanup errors during teardown.
            }

            try
            {
                var signal = Interlocked.Exchange(ref _showManagerSignal, null);
                if (signal != null)
                {
                    try { signal.Set(); } catch { }
                    signal.Dispose();
                }
            }
            catch
            {
                // Ignore signal cleanup errors.
            }
        }

        private void OnMainWindowLoadedRetry(object sender, RoutedEventArgs e)
        {
            TryRetryAttach();
        }

        private void OnMainWindowVisibleRetry(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_mainWindow != null && _mainWindow.IsVisible)
                TryRetryAttach();
        }

        private void OnMainWindowLayoutRetry(object sender, EventArgs e)
        {
            var now = DateTime.UtcNow;
            if ((now - _lastLayoutRetryUtc).TotalMilliseconds < 500)
                return;

            _lastLayoutRetryUtc = now;
            _layoutRetryCount++;
            if (TryRetryAttach() || _layoutRetryCount >= MaxLayoutRetries)
                _mainWindow.LayoutUpdated -= OnMainWindowLayoutRetry;
        }

        private bool TryRetryAttach()
        {
            if (_stopped || _pluginsRootMenu != null)
            {
                UnsubscribeAttachRetries();
                return true;
            }

            return Attach();
        }

        private void UnsubscribeAttachRetries()
        {
            if (!_retrySubscribed || _mainWindow == null)
                return;

            _retrySubscribed = false;
            _mainWindow.Loaded -= OnMainWindowLoadedRetry;
            _mainWindow.IsVisibleChanged -= OnMainWindowVisibleRetry;
            _mainWindow.LayoutUpdated -= OnMainWindowLayoutRetry;
        }

        private void InstallPluginsMenuItem()
        {
            if (_pluginsRootMenu != null && _hostMenu.Items.Contains(_pluginsRootMenu))
            {
                RebuildMenuItems();
                return;
            }

            _pluginsRootMenu = new MenuItem
            {
                Header = "PLUGINS",
                Icon = CreatePuzzleIcon()
            };
            _pluginsRootMenu.SubmenuOpened += OnRootSubmenuOpened;

            _hostMenu.Items.Add(_pluginsRootMenu);
            RebuildMenuItems();
            HostLogger.Info("Injected PLUGINS menu into HDT MainWindow.");
        }

        private void OnRootSubmenuOpened(object sender, RoutedEventArgs e)
        {
            // SubmenuOpened is a bubbling routed event: ignore openings from child plugin submenus
            // so hovering over plugins with nested menus never clears and collapses the dropdown.
            if (ShouldRebuildOnSubmenuOpened(_pluginsRootMenu, e?.OriginalSource, _menuDirty))
                RebuildMenuItems();
        }

        internal static bool ShouldRebuildOnSubmenuOpened(object rootMenu, object originalSource, bool menuDirty)
        {
            return menuDirty && rootMenu != null && ReferenceEquals(rootMenu, originalSource);
        }

        private void OnPluginsChanged()
        {
            if (_mainWindow == null || _stopped)
                return;

            _mainWindow.Dispatcher.BeginInvoke((Action)(() =>
            {
                _menuDirty = true;
                if (_pluginsRootMenu != null && !_pluginsRootMenu.IsSubmenuOpen)
                    RebuildMenuItems();
            }));
        }

        private void RebuildMenuItems()
        {
            if (_pluginsRootMenu == null)
                return;

            _menuDirty = false;

            try
            {
                // Detach previous plugin MenuItems cleanly before clearing so plugins retain ownership of their items.
                _pluginsRootMenu.Items.Clear();

                var activePlugins = _manager.GetPluginsSnapshot()
                    .Where(p => p.IsEnabled && p.IsLoaded && p.Instance != null)
                    .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (activePlugins.Count == 0)
                {
                    _pluginsRootMenu.Items.Add(new MenuItem
                    {
                        Header = T("(Нет активных плагинов)", "(No active plugins)"),
                        IsEnabled = false
                    });
                }
                else
                {
                    foreach (var plugin in activePlugins)
                    {
                        var item = plugin.SafeGetMenuItem();
                        if (item != null)
                        {
                            DetachFromParent(item);
                            _pluginsRootMenu.Items.Add(item);
                        }
                        else
                        {
                            var fallbackItem = new MenuItem { Header = plugin.Name };
                            var captured = plugin;
                            fallbackItem.Click += (_, __) => _manager.OpenPluginSettings(captured);
                            _pluginsRootMenu.Items.Add(fallbackItem);
                        }
                    }
                }

                _pluginsRootMenu.Items.Add(new Separator());

                var manageItem = new MenuItem { Header = T("Управление плагинами...", "Manage Plugins...") };
                manageItem.Click += (_, __) => ShowManagerWindow();
                _pluginsRootMenu.Items.Add(manageItem);

                var openFolderItem = new MenuItem { Header = T("Открыть папку Plugins", "Open Plugins Folder") };
                openFolderItem.Click += (_, __) =>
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
                        HostLogger.Error("Failed to open Plugins folder.", ex);
                    }
                };
                _pluginsRootMenu.Items.Add(openFolderItem);

                var loaderSettingsItem = new MenuItem { Header = T("Настройки лаунчера...", "Loader Settings...") };
                loaderSettingsItem.Click += (_, __) =>
                {
                    try
                    {
                        var exePath = Path.Combine(_manager.LoaderDirectory, "HDT-Plugin-Loader.exe");
                        if (File.Exists(exePath))
                            Process.Start(new ProcessStartInfo(exePath, "--settings") { UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        HostLogger.Error("Failed to launch loader settings.", ex);
                    }
                };
                _pluginsRootMenu.Items.Add(loaderSettingsItem);
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to rebuild PLUGINS menu items.", ex);
            }
        }

        private void StartExternalSignalListener()
        {
            if (_showManagerSignal != null || _stopped)
                return;

            try
            {
                var name = ShowManagerEventPrefix + Process.GetCurrentProcess().Id;
                var signal = new EventWaitHandle(false, EventResetMode.AutoReset, name);
                _showManagerSignal = signal;
                var listener = new Thread(() =>
                {
                    while (!_stopped)
                    {
                        try
                        {
                            if (!signal.WaitOne())
                                break;
                            if (_stopped)
                                break;
                            ShowManagerWindow();
                        }
                        catch
                        {
                            break;
                        }
                    }
                })
                {
                    IsBackground = true,
                    Name = "HdtPluginManagerSignal"
                };
                listener.Start();
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to start external manager signal listener.", ex);
            }
        }

        private static void DetachFromParent(MenuItem item)
        {
            if (item?.Parent is ItemsControl parent)
                parent.Items.Remove(item);
        }

        private static Menu FindMainWindowMenu(Window mainWindow)
        {
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var menuViewField = mainWindow.GetType().GetField("MainWindowMenu", flags);
            var menuView = menuViewField?.GetValue(mainWindow) as DependencyObject;
            if (menuView != null)
            {
                var menu = FindVisualChild<Menu>(menuView) ?? FindLogicalChild<Menu>(menuView);
                if (menu != null)
                    return menu;
            }

            return FindVisualChild<Menu>(mainWindow) ?? FindLogicalChild<Menu>(mainWindow);
        }

        private static T FindVisualChild<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null)
                return null;

            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match)
                    return match;

                var nested = FindVisualChild<T>(child);
                if (nested != null)
                    return nested;
            }

            return null;
        }

        private static T FindLogicalChild<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null)
                return null;

            foreach (var childObj in LogicalTreeHelper.GetChildren(root))
            {
                if (childObj is T match)
                    return match;

                if (childObj is DependencyObject childDep)
                {
                    var nested = FindLogicalChild<T>(childDep);
                    if (nested != null)
                        return nested;
                }
            }

            return null;
        }

        private static UIElement CreatePuzzleIcon()
        {
            var path = new System.Windows.Shapes.Path
            {
                Width = 15,
                Height = 15,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, -4, 0),
                Data = Geometry.Parse("M20.5,11H19V7A2,2 0 0,0 17,5H13V3.5A2.5,2.5 0 0,0 10.5,1A2.5,2.5 0 0,0 8,3.5V5H4A2,2 0 0,0 2,7V10.8H3.5C5,10.8 6.2,12 6.2,13.5C6.2,15 5,16.2 3.5,16.2H2V20A2,2 0 0,0 4,22H7.8V20.5C7.8,19 9,17.8 10.5,17.8C12,17.8 13.2,19 13.2,20.5V22H17A2,2 0 0,0 19,20V16H20.5A2.5,2.5 0 0,0 23,13.5A2.5,2.5 0 0,0 20.5,11Z")
            };
            path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextBrush");
            return path;
        }

        private static string T(string ru, string en) => HostLocalization.T(ru, en);
    }
}
