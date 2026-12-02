using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using HdtPluginBootstrap;

namespace HdtPluginLoader.Core
{
    public sealed class HdtInstallationInfo
    {
        public string ExePath { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public bool IsRunning { get; set; }
        public int ProcessId { get; set; }
        public bool IsLoaderAttached { get; set; }
        public bool Found => !string.IsNullOrEmpty(ExePath) && File.Exists(ExePath);
    }

    public static class HdtLocator
    {
        private const int SwRestore = 9;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        public static HdtInstallationInfo Inspect(string customExePath = null)
        {
            var info = new HdtInstallationInfo();

            var processName = GetTargetProcessName(customExePath);
            var running = FindRunningHdtProcess(processName);
            if (running != null)
            {
                try
                {
                    info.IsRunning = true;
                    info.ProcessId = running.Id;
                    info.IsLoaderAttached = IsLoaderAttached(running.Id);

                    var runningPath = TryGetProcessPath(running);
                    if (!string.IsNullOrEmpty(runningPath) && File.Exists(runningPath))
                        info.ExePath = runningPath;
                }
                finally
                {
                    running.Dispose();
                }
            }

            if (string.IsNullOrEmpty(info.ExePath))
                info.ExePath = FindInstalledExePath(customExePath);

            if (!string.IsNullOrEmpty(info.ExePath) && File.Exists(info.ExePath))
                info.Version = ReadFileVersion(info.ExePath);

            return info;
        }

        internal static string GetTargetProcessName(string exePath)
        {
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                try
                {
                    var name = Path.GetFileNameWithoutExtension(exePath.Trim());
                    if (!string.IsNullOrWhiteSpace(name))
                        return name;
                }
                catch
                {
                    // Fall back to default HDT process name on invalid path syntax.
                }
            }

            return "HearthstoneDeckTracker";
        }

        public static string FindInstalledExePath(string customExePath = null, string localAppDataOverride = null)
        {
            if (!string.IsNullOrWhiteSpace(customExePath) && File.Exists(customExePath))
                return Path.GetFullPath(customExePath);

            var localAppData = string.IsNullOrWhiteSpace(localAppDataOverride)
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : localAppDataOverride;

            if (string.IsNullOrWhiteSpace(localAppData))
                return string.Empty;

            var hdtRoot = Path.Combine(localAppData, "HearthstoneDeckTracker");

            // 1. Standard Velopack location: %LOCALAPPDATA%\HearthstoneDeckTracker\current\HearthstoneDeckTracker.exe
            var currentExe = Path.Combine(hdtRoot, "current", "HearthstoneDeckTracker.exe");
            if (File.Exists(currentExe))
                return currentExe;

            // 2. Legacy Squirrel fallback: newest app-* subfolder
            if (Directory.Exists(hdtRoot))
            {
                try
                {
                    var appDirs = Directory.GetDirectories(hdtRoot, "app-*")
                        .OrderByDescending(d => Directory.GetLastWriteTimeUtc(d))
                        .ToList();
                    foreach (var dir in appDirs)
                    {
                        var candidate = Path.Combine(dir, "HearthstoneDeckTracker.exe");
                        if (File.Exists(candidate))
                            return candidate;
                    }
                }
                catch
                {
                    // Ignore directory enumeration failure.
                }
            }

            return string.Empty;
        }

        public static bool IsLoaderAttached(int pid)
        {
            if (pid <= 0)
                return false;

            try
            {
                if (Mutex.TryOpenExisting(PluginAppDomainManager.PidMutexPrefix + pid, out var mutex))
                {
                    mutex.Dispose();
                    return true;
                }
            }
            catch
            {
                // Ignore mutex probe failures.
            }

            return false;
        }

        public static bool SignalShowPluginManager(int pid)
        {
            if (pid <= 0)
                return false;

            try
            {
                if (EventWaitHandle.TryOpenExisting(PluginAppDomainManager.ShowManagerEventPrefix + pid, out var evt))
                {
                    using (evt)
                    {
                        evt.Set();
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore IPC signal errors.
            }

            return false;
        }

        public static bool FocusProcessWindow(int pid)
        {
            if (pid <= 0)
                return false;

            try
            {
                using (var proc = Process.GetProcessById(pid))
                {
                    var handle = proc.MainWindowHandle;
                    if (handle == IntPtr.Zero)
                        return false;

                    if (IsIconic(handle))
                        ShowWindow(handle, SwRestore);
                    return SetForegroundWindow(handle);
                }
            }
            catch
            {
                return false;
            }
        }

        public static Process FindRunningHdtProcess(string processName = "HearthstoneDeckTracker")
        {
            var name = string.IsNullOrWhiteSpace(processName) ? "HearthstoneDeckTracker" : processName;
            var procs = Process.GetProcessesByName(name);
            Process selected = null;
            for (var i = 0; i < procs.Length; i++)
            {
                var p = procs[i];
                if (selected == null)
                {
                    selected = p;
                }
                else
                {
                    p.Dispose();
                }
            }
            return selected;
        }

        public static string GetDefaultPluginsDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "HearthstoneDeckTracker",
                "Plugins");
        }

        public static int CountPluginDlls(string primaryPluginsDir, string portablePluginsDir = null)
        {
            var count = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var dir in new[] { primaryPluginsDir, portablePluginsDir })
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    continue;

                var full = Path.GetFullPath(dir);
                if (!seen.Add(full))
                    continue;

                try
                {
                    count += Directory.GetFiles(full, "*.dll", SearchOption.AllDirectories).Length;
                }
                catch
                {
                    // Ignore inaccessible subdirectories.
                }
            }

            return count;
        }

        private static string TryGetProcessPath(Process proc)
        {
            try
            {
                return proc.MainModule?.FileName ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ReadFileVersion(string exePath)
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(vi.ProductVersion))
                    return vi.ProductVersion.Trim();
                if (!string.IsNullOrWhiteSpace(vi.FileVersion))
                    return vi.FileVersion.Trim();
            }
            catch
            {
                // Ignore version probe failures.
            }
            return string.Empty;
        }
    }
}
