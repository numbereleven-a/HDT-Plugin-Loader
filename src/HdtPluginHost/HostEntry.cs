using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using HarmonyLib;
using HdtPluginHost.Diagnostics;
using HdtPluginHost.Events;
using HdtPluginHost.Runtime;
using HdtPluginHost.UI;

namespace HdtPluginHost
{
    public static class HostEntry
    {
        private const string UpdateSuppressorHarmonyId = "HdtPluginLoader.UpdateSuppressor";
        private const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        private static int _started;
        private static int _updateHandoffTriggered;
        private static string _loaderDir;
        private static string _hdtExePath;
        private static Harmony _updateSuppressorHarmony;
        private static PluginHostManager _manager;
        private static HdtMenuInjector _menuInjector;

        public static void Start(string loaderDir)
        {
            Start(loaderDir, skipHdtUpdate: false);
        }

        public static void Start(string loaderDir, bool skipHdtUpdate)
        {
            if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
                return;

            _loaderDir = loaderDir;
            _hdtExePath = TryGetCurrentProcessExePath();
            AppDomain.CurrentDomain.ProcessExit += (_, __) => TryLaunchUpdateWatcherIfUpdating();

            try
            {
                HostLogger.Info(
                    "HdtPluginHost starting (pid=" + Process.GetCurrentProcess().Id +
                    ", loaderDir=" + loaderDir +
                    (skipHdtUpdate ? ", skipHdtUpdate=true" : string.Empty) + ").");

                if (skipHdtUpdate)
                    TryInstallUpdateSuppressorEarly();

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
                        var manager = new PluginHostManager(loaderDir, bridge);
                        _manager = manager;

                        // Only metadata and cache I/O run alongside the event hooks.
                        var preparation = Task.Run(manager.PreparePlugins);
                        bridge.Install(hdtAssembly);

                        app.Dispatcher.BeginInvoke((Action)(async () =>
                        {
                            try
                            {
                                app.Exit += (_, __) => ShutdownHost();
                                mainWindow.Closed += (_, __) => ShutdownHost();

                                var plugins = await preparation;
                                if (!await manager.LoadAtStartupAsync(plugins))
                                    return;

                                _menuInjector = new HdtMenuInjector(manager, mainWindow, hdtVersion);
                                _menuInjector.Attach();
                                manager.StartUpdateLoop(app.Dispatcher);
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
                _updateSuppressorHarmony?.UnpatchAll(UpdateSuppressorHarmonyId);
                _updateSuppressorHarmony = null;
            }
            catch (Exception ex)
            {
                HostLogger.Error("ShutdownHost failed.", ex);
            }

            TryLaunchUpdateWatcherIfUpdating();
        }

        private static void TryInstallUpdateSuppressorEarly()
        {
            try
            {
                Assembly hdtAssembly = null;
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (hdtAssembly == null && DateTime.UtcNow < deadline)
                {
                    hdtAssembly = FindHdtAssembly();
                    if (hdtAssembly == null)
                        Thread.Sleep(10);
                }

                if (hdtAssembly == null)
                {
                    HostLogger.Warn("Could not locate HearthstoneDeckTracker assembly to suppress updates.");
                    return;
                }

                var patched = InstallUpdateSuppressor(hdtAssembly, out var harmony);
                _updateSuppressorHarmony = harmony;
                HostLogger.Info("Suppressed HDT automatic updates for this session (" + patched + "/4 Updater hooks active).");
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to suppress HDT automatic updates for this session.", ex);
            }
        }

        internal static int InstallUpdateSuppressor(Assembly hdtAssembly, out Harmony harmony)
        {
            harmony = null;
            if (hdtAssembly == null)
                return 0;

            var updaterType = hdtAssembly.GetType("Hearthstone_Deck_Tracker.Utility.Updating.Updater", throwOnError: false);
            if (updaterType == null)
                return 0;

            harmony = new Harmony(UpdateSuppressorHarmonyId);
            var patched = 0;
            var voidPrefix = new HarmonyMethod(typeof(HostEntry).GetMethod(nameof(PrefixSkipVoid), BindingFlags.NonPublic | BindingFlags.Static));
            var taskPrefix = new HarmonyMethod(typeof(HostEntry).GetMethod(nameof(PrefixSkipTask), BindingFlags.NonPublic | BindingFlags.Static));

            patched += TryPatchUpdaterMethod(harmony, updaterType, "ApplyPendingUpdate", voidPrefix);
            patched += TryPatchUpdaterMethod(harmony, updaterType, "StartupUpdateCheck", taskPrefix);
            patched += TryPatchUpdaterMethod(harmony, updaterType, "CheckForUpdates", voidPrefix);
            patched += TryPatchUpdaterMethod(harmony, updaterType, "ApplyUpdateWhenIdle", voidPrefix);

            return patched;
        }

        private static int TryPatchUpdaterMethod(Harmony harmony, Type updaterType, string methodName, HarmonyMethod prefix)
        {
            try
            {
                MethodInfo target = null;
                foreach (var m in updaterType.GetMethods(AnyStatic | BindingFlags.DeclaredOnly))
                {
                    if (string.Equals(m.Name, methodName, StringComparison.Ordinal))
                    {
                        target = m;
                        break;
                    }
                }

                if (target == null)
                    return 0;

                harmony.Patch(target, prefix: prefix);
                return 1;
            }
            catch (Exception ex)
            {
                HostLogger.Warn("Could not suppress Updater." + methodName + ": " + ex.Message);
                return 0;
            }
        }

        private static bool PrefixSkipVoid() => false;

        private static bool PrefixSkipTask(ref Task __result)
        {
            __result = Task.CompletedTask;
            return false;
        }

        private static void TryLaunchUpdateWatcherIfUpdating()
        {
            if (Volatile.Read(ref _updateHandoffTriggered) != 0)
                return;

            if (string.IsNullOrWhiteSpace(_loaderDir) || string.IsNullOrWhiteSpace(_hdtExePath))
                return;

            try
            {
                if (!HostLocalization.AutoReattachAfterHdtUpdate)
                    return;

                if (!IsHdtUpdaterRunning(_hdtExePath))
                    return;

                if (Interlocked.CompareExchange(ref _updateHandoffTriggered, 1, 0) != 0)
                    return;

                var loaderExe = Path.Combine(_loaderDir, "HDT-Plugin-Loader.exe");
                if (!File.Exists(loaderExe))
                    return;

                var pid = Process.GetCurrentProcess().Id;
                var args = "--wait-update --old-pid " + pid + " --hdt-exe \"" + _hdtExePath + "\"";
                Process.Start(new ProcessStartInfo
                {
                    FileName = loaderExe,
                    Arguments = args,
                    WorkingDirectory = _loaderDir,
                    UseShellExecute = false
                });
                HostLogger.Info("Detected HDT Update.exe during exit; launched loader update watcher.");
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to launch post-update re-attach watcher.", ex);
            }
        }

        internal static bool IsHdtUpdaterRunning(string hdtExePath)
        {
            var expectedPaths = GetExpectedUpdaterPaths(hdtExePath);
            if (expectedPaths.Count == 0)
                return false;

            Process[] procs;
            try
            {
                procs = Process.GetProcessesByName("Update");
            }
            catch
            {
                return false;
            }

            try
            {
                for (var i = 0; i < procs.Length; i++)
                {
                    try
                    {
                        var procPath = procs[i].MainModule?.FileName;
                        if (string.IsNullOrEmpty(procPath))
                            continue;

                        var fullProcPath = Path.GetFullPath(procPath);
                        if (expectedPaths.Contains(fullProcPath))
                            return true;
                    }
                    catch
                    {
                        // Ignore inaccessible or already exited Update processes.
                    }
                }
            }
            finally
            {
                for (var i = 0; i < procs.Length; i++)
                    procs[i].Dispose();
            }

            return false;
        }

        internal static HashSet<string> GetExpectedUpdaterPaths(string hdtExePath)
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(hdtExePath))
                return result;

            try
            {
                var exeDir = Path.GetDirectoryName(Path.GetFullPath(hdtExePath));
                if (!string.IsNullOrEmpty(exeDir))
                {
                    result.Add(Path.Combine(exeDir, "Update.exe"));
                    var parentDir = Path.GetDirectoryName(exeDir);
                    if (!string.IsNullOrEmpty(parentDir))
                        result.Add(Path.Combine(parentDir, "Update.exe"));
                }
            }
            catch
            {
                // Ignore invalid path syntax.
            }

            return result;
        }

        private static string TryGetCurrentProcessExePath()
        {
            try
            {
                using (var proc = Process.GetCurrentProcess())
                    return proc.MainModule?.FileName ?? string.Empty;
            }
            catch
            {
                return string.Empty;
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
