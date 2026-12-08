using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

namespace HdtPluginBootstrap
{
    public sealed class PluginAppDomainManager : AppDomainManager
    {
        public const string EnvLoaderDir = "HDT_PLUGIN_LOADER_DIR";
        public const string EnvSkipHdtUpdate = "HDT_PLUGIN_LOADER_SKIP_HDT_UPDATE";
        public const string EnvAppDomainAsm = "APPDOMAIN_MANAGER_ASM";
        public const string EnvAppDomainType = "APPDOMAIN_MANAGER_TYPE";
        public const string BootstrapAssemblyName = "HdtPluginBootstrap";
        public const string BootstrapTypeName = "HdtPluginBootstrap.PluginAppDomainManager";
        public const string PidMutexPrefix = "Local\\HDT-Plugin-Loader-PID-";
        public const string ShowManagerEventPrefix = "Local\\HDT-Plugin-Loader-ShowManager-";

        private static int _started;
        private static string _loaderDir;
        private static Mutex _pidMutex;

        [ThreadStatic]
        private static HashSet<string> _resolvingAssemblies;

        public override void InitializeNewDomain(AppDomainSetup appDomainInfo)
        {
            base.InitializeNewDomain(appDomainInfo);

            // Clear AppDomainManager variables immediately so child processes
            // (including Velopack Update.exe and post-update HDT restarts) never inherit them.
            var loaderDir = ReadAndClearStartupEnvironment(out var skipHdtUpdate);

            if (string.IsNullOrWhiteSpace(loaderDir) || !Directory.Exists(loaderDir))
                return;

            if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
                return;

            _loaderDir = loaderDir;
            TryAcquirePidMarker();

            AppDomain.CurrentDomain.AssemblyResolve += ResolveLoaderAssembly;

            var thread = new Thread(() => StartHostSafe(loaderDir, skipHdtUpdate))
            {
                IsBackground = true,
                Name = "HdtPluginBootstrapInit"
            };
            thread.Start();
        }

        public static string ReadAndClearStartupEnvironment()
        {
            return ReadAndClearStartupEnvironment(out _);
        }

        public static string ReadAndClearStartupEnvironment(out bool skipHdtUpdate)
        {
            var loaderDir = Environment.GetEnvironmentVariable(EnvLoaderDir);
            var skipRaw = Environment.GetEnvironmentVariable(EnvSkipHdtUpdate);
            skipHdtUpdate = string.Equals(skipRaw, "1", StringComparison.Ordinal)
                || string.Equals(skipRaw, "true", StringComparison.OrdinalIgnoreCase);

            ClearEnvVarSafe(EnvAppDomainAsm);
            ClearEnvVarSafe(EnvAppDomainType);
            ClearEnvVarSafe(EnvLoaderDir);
            ClearEnvVarSafe(EnvSkipHdtUpdate);
            return loaderDir;
        }

        private static void ClearEnvVarSafe(string name)
        {
            try
            {
                Environment.SetEnvironmentVariable(name, null);
            }
            catch
            {
                // Ignore environment cleanup failure.
            }
        }

        private static void TryAcquirePidMarker()
        {
            try
            {
                var pid = Process.GetCurrentProcess().Id;
                _pidMutex = new Mutex(initiallyOwned: true, name: PidMutexPrefix + pid, createdNew: out _);
            }
            catch
            {
                // Marker creation is best-effort.
            }
        }

        private static Assembly ResolveLoaderAssembly(object sender, ResolveEventArgs args)
        {
            if (string.IsNullOrEmpty(_loaderDir))
                return null;

            string simpleName = null;
            HashSet<string> inProgress = null;
            var added = false;
            try
            {
                simpleName = new AssemblyName(args.Name).Name;
                if (string.IsNullOrEmpty(simpleName))
                    return null;

                // Never resolve a stub HearthstoneDeckTracker from loaderDir.
                if (string.Equals(simpleName, "HearthstoneDeckTracker", StringComparison.OrdinalIgnoreCase))
                    return null;

                inProgress = _resolvingAssemblies;
                if (inProgress == null)
                    _resolvingAssemblies = inProgress = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                added = inProgress.Add(simpleName);
                if (!added)
                    return null;

                var candidate = Path.Combine(_loaderDir, simpleName + ".dll");
                if (File.Exists(candidate))
                    return Assembly.LoadFrom(candidate);
            }
            catch
            {
                // Ignore resolution errors and let CLR continue probing.
            }
            finally
            {
                if (added && inProgress != null && simpleName != null)
                    inProgress.Remove(simpleName);
            }

            return null;
        }

        private static void StartHostSafe(string loaderDir, bool skipHdtUpdate)
        {
            try
            {
                var hostDll = Path.Combine(loaderDir, "HdtPluginHost.dll");
                if (!File.Exists(hostDll))
                {
                    LogFallback("HdtPluginHost.dll not found in " + loaderDir);
                    return;
                }

                var hostAssembly = Assembly.LoadFrom(hostDll);
                var entryType = hostAssembly.GetType("HdtPluginHost.HostEntry", throwOnError: false);
                var startWithFlags = entryType?.GetMethod("Start", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), typeof(bool) }, null);
                if (startWithFlags != null)
                {
                    startWithFlags.Invoke(null, new object[] { loaderDir, skipHdtUpdate });
                    return;
                }

                var startMethod = entryType?.GetMethod("Start", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
                if (startMethod == null)
                {
                    LogFallback("HdtPluginHost.HostEntry.Start not found.");
                    return;
                }

                startMethod.Invoke(null, new object[] { loaderDir });
            }
            catch (Exception ex)
            {
                LogFallback("Failed to initialize plugin host: " + ex);
            }
        }

        private static void LogFallback(string message)
        {
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "HDT-Plugin-Loader",
                    "logs");
                Directory.CreateDirectory(dir);
                var line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] [Bootstrap] " + message + Environment.NewLine;
                File.AppendAllText(Path.Combine(dir, "bootstrap.log"), line);
            }
            catch
            {
                // Logging must never crash HDT.
            }
        }
    }
}
