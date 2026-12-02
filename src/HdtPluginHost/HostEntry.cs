using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows;
using HdtPluginHost.Diagnostics;
using HdtPluginHost.Events;
using HdtPluginHost.Runtime;
using HdtPluginHost.UI;

namespace HdtPluginHost
{
    public static class HostEntry
    {
        private const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        private static int _started;
        private static PluginHostManager _manager;
        private static HdtMenuInjector _menuInjector;

        public static void Start(string loaderDir)
        {
            if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
                return;

            try
            {
                HostLogger.Info("HdtPluginHost starting (pid=" + Process.GetCurrentProcess().Id + ", loaderDir=" + loaderDir + ").");
                WaitForHdtReadyAndInitialize(loaderDir);
            }
            catch (Exception ex)
            {
                HostLogger.Error("HdtPluginHost.Start failed.", ex);
            }
        }

        private static void WaitForHdtReadyAndInitialize(string loaderDir)
        {
            var deadline = DateTime.UtcNow.AddSeconds(120);
            Assembly hdtAssembly = null;
            Type coreType = null;

            while (DateTime.UtcNow < deadline)
            {
                if (hdtAssembly == null)
                {
                    hdtAssembly = FindHdtAssembly();
                    coreType = hdtAssembly?.GetType("Hearthstone_Deck_Tracker.Core", throwOnError: false);
                }

                if (coreType != null && IsHdtReady(coreType, out var mainWindow))
                {
                    var app = Application.Current;
                    if (app?.Dispatcher != null && mainWindow != null)
                    {
                        var hdtVersion = hdtAssembly.GetName().Version?.ToString() ?? "unknown";
                        HostLogger.Info("HDT Core initialized (v" + hdtVersion + "). Installing EventBridge and loading plugins.");

                        var bridge = new HdtEventBridge();
                        bridge.Install(hdtAssembly);

                        var manager = new PluginHostManager(loaderDir, bridge);
                        _manager = manager;

                        app.Dispatcher.BeginInvoke((Action)(() =>
                        {
                            try
                            {
                                manager.DiscoverAndLoadAll();
                                _menuInjector = new HdtMenuInjector(manager, mainWindow, hdtVersion);
                                _menuInjector.Attach();
                                manager.StartUpdateLoop(app.Dispatcher);

                                app.Exit += (_, __) => ShutdownHost();
                                mainWindow.Closed += (_, __) => ShutdownHost();
                            }
                            catch (Exception ex)
                            {
                                HostLogger.Error("UI-thread initialization of plugin host failed.", ex);
                            }
                        }));

                        return;
                    }
                }

                Thread.Sleep(150);
            }

            HostLogger.Warn("Timed out waiting for HDT Core.Initialized.");
        }

        private static void ShutdownHost()
        {
            try
            {
                _menuInjector?.Detach();
                _manager?.Shutdown();
            }
            catch (Exception ex)
            {
                HostLogger.Error("ShutdownHost failed.", ex);
            }
        }

        private static Assembly FindHdtAssembly()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (string.Equals(asm.GetName().Name, "HearthstoneDeckTracker", StringComparison.OrdinalIgnoreCase))
                        return asm;
                }
                catch
                {
                    // Ignore dynamic assemblies.
                }
            }

            return null;
        }

        private static bool IsHdtReady(Type coreType, out Window mainWindow)
        {
            mainWindow = null;
            try
            {
                // Read backing fields first so we never trigger lazy getters off the UI thread.
                var initField = coreType.GetField("<Initialized>k__BackingField", AnyStatic);
                bool initialized;
                if (initField != null)
                {
                    initialized = initField.GetValue(null) is bool b && b;
                }
                else
                {
                    var initProp = coreType.GetProperty("Initialized", AnyStatic);
                    initialized = initProp?.GetValue(null, null) is bool b2 && b2;
                }

                if (!initialized)
                    return false;

                var mwField = coreType.GetField("_mainWindow", AnyStatic)
                    ?? coreType.GetField("<MainWindow>k__BackingField", AnyStatic);
                if (mwField != null)
                    mainWindow = mwField.GetValue(null) as Window;
                else
                    mainWindow = coreType.GetProperty("MainWindow", AnyStatic)?.GetValue(null, null) as Window;

                var overlayField = coreType.GetField("_overlay", AnyStatic);
                var hasOverlay = overlayField != null
                    ? overlayField.GetValue(null) != null
                    : true;

                return mainWindow != null && hasOverlay;
            }
            catch
            {
                return false;
            }
        }
    }
}
