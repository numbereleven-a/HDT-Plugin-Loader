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

            var installed = FindInstalledExePath(customExePath);
            // A saved Squirrel path may no longer exist after migration to Velopack.
            var target = string.IsNullOrEmpty(installed) ? customExePath : installed;
            var running = FindRunningHdtProcess(GetTargetProcessName(target), target);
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
                info.ExePath = installed;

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
            if (!string.IsNullOrWhiteSpace(customExePath))
            {
                var resolved = ResolveHdtExecutable(customExePath);
                if (File.Exists(resolved))
                    return resolved;
            }

            var localAppData = string.IsNullOrWhiteSpace(localAppDataOverride)
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : localAppDataOverride;

            if (string.IsNullOrWhiteSpace(localAppData))
                return string.Empty;

            return FindInRoot(Path.Combine(localAppData, "HearthstoneDeckTracker"));
        }

        // The root executables start a separate process. Stage and inspect the actual HDT binary.
        internal static string ResolveHdtExecutable(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return path;

            var fullPath = TryGetFullPath(path);
            try
            {
                var name = Path.GetFileName(fullPath);
                if (!string.Equals(name, "HearthstoneDeckTracker.exe", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(name, "Hearthstone Deck Tracker.exe", StringComparison.OrdinalIgnoreCase))
                    return fullPath;

                var dir = Path.GetDirectoryName(fullPath);
                if (string.IsNullOrEmpty(dir))
                    return fullPath;

                var folder = Path.GetFileName(dir);
                var legacy = folder.StartsWith("app-", StringComparison.OrdinalIgnoreCase);
                var root = legacy ? Path.GetDirectoryName(dir) : dir;
                if (string.IsNullOrEmpty(root) || !File.Exists(Path.Combine(root, "Update.exe")))
                    return fullPath;

                var actual = FindInRoot(root);
                return string.IsNullOrEmpty(actual) ? fullPath : actual;
            }
            catch (ArgumentException)
            {
                return fullPath;
            }
        }

        private static string FindInRoot(string hdtRoot)
        {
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
                        .OrderByDescending(d => Version.TryParse(Path.GetFileName(d).Substring(4), out var v) ? v : null)
                        .ThenByDescending(d => Directory.GetLastWriteTimeUtc(d))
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

        public static Process FindRunningHdtProcess(string processName = "HearthstoneDeckTracker", string preferredExePath = null, int? excludePid = null)
        {
            var name = string.IsNullOrWhiteSpace(processName) ? "HearthstoneDeckTracker" : processName;
            var normalizedPreferred = string.IsNullOrWhiteSpace(preferredExePath)
                ? null
                : TryGetFullPath(preferredExePath);

            var procs = Process.GetProcessesByName(name);
            Process selected = null;
            var selectedScore = -1;

            for (var i = 0; i < procs.Length; i++)
            {
                var p = procs[i];
                if (excludePid.HasValue && p.Id == excludePid.Value)
                {
                    p.Dispose();
                    continue;
                }

                var score = ScoreRunningProcess(p, normalizedPreferred);
                if (score < 0)
                {
                    p.Dispose();
                    continue;
                }

                if (selected == null || score > selectedScore)
                {
                    selected?.Dispose();
                    selected = p;
                    selectedScore = score;
                }
                else
                {
                    p.Dispose();
                }
            }

            return selected;
        }

        public static string[] GetExpectedUpdaterPaths(string hdtExePath)
        {
            var results = new List<string>(2);
            if (string.IsNullOrWhiteSpace(hdtExePath))
                return Array.Empty<string>();

            try
            {
                var exeDir = Path.GetDirectoryName(Path.GetFullPath(hdtExePath.Trim()));
                if (!string.IsNullOrEmpty(exeDir))
                {
                    results.Add(Path.Combine(exeDir, "Update.exe"));
                    var parentDir = Path.GetDirectoryName(exeDir);
                    if (!string.IsNullOrEmpty(parentDir))
                        results.Add(Path.Combine(parentDir, "Update.exe"));
                }
            }
            catch
            {
                // Ignore invalid path syntax.
            }

            return results.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static bool IsHdtUpdaterRunning(string hdtExePath)
        {
            var expected = GetExpectedUpdaterPaths(hdtExePath);
            if (expected.Length == 0)
                return false;

            var expectedSet = new HashSet<string>(expected, StringComparer.OrdinalIgnoreCase);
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
                    var p = procs[i];
                    try
                    {
                        if (p.HasExited)
                            continue;
                    }
                    catch
                    {
                        // Continue probing path.
                    }

                    var procPath = TryGetProcessPath(p);
                    if (!string.IsNullOrEmpty(procPath) && expectedSet.Contains(TryGetFullPath(procPath)))
                        return true;
                }
            }
            finally
            {
                for (var i = 0; i < procs.Length; i++)
                    procs[i].Dispose();
            }

            return false;
        }

        private static int ScoreRunningProcess(Process proc, string normalizedPreferredExePath)
        {
            try
            {
                if (proc.HasExited)
                    return -1;
            }
            catch
            {
                // Access denied on HasExited (e.g. elevated process) still means the process is running.
            }

            if (!string.IsNullOrEmpty(normalizedPreferredExePath) && !MatchesPath(proc, normalizedPreferredExePath))
                return -1;

            return IsLoaderAttached(proc.Id) ? 1 : 0;
        }

        internal static bool MatchesPath(Process process, string exePath)
        {
            var runningPath = TryGetProcessPath(process);
            return !string.IsNullOrEmpty(runningPath)
                && string.Equals(TryGetFullPath(runningPath), exePath, StringComparison.OrdinalIgnoreCase);
        }

        private static string TryGetFullPath(string path)
        {
            try
            {
                return Path.GetFullPath(path.Trim());
            }
            catch
            {
                return path;
            }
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
