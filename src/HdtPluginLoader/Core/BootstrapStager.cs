using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using HdtPluginBootstrap;

namespace HdtPluginLoader.Core
{
    public sealed class StageResult
    {
        public bool Success { get; set; }
        public bool CopiedNewFile { get; set; }
        public string StagedPath { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
    }

    public sealed class LaunchedProcess : IDisposable
    {
        private const uint WaitObject0 = 0x00000000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        private IntPtr _processHandle;
        private Process _managedProcess;

        internal LaunchedProcess(int pid, IntPtr processHandle)
        {
            Id = pid;
            _processHandle = processHandle;
        }

        internal LaunchedProcess(Process managedProcess)
        {
            _managedProcess = managedProcess ?? throw new ArgumentNullException(nameof(managedProcess));
            Id = managedProcess.Id;
        }

        public int Id { get; }

        public bool TryGetExitCode(out int? exitCode)
        {
            exitCode = null;
            if (_processHandle != IntPtr.Zero)
            {
                if (WaitForSingleObject(_processHandle, 0) != WaitObject0)
                    return false;

                if (GetExitCodeProcess(_processHandle, out var rawCode))
                    exitCode = unchecked((int)rawCode);

                return true;
            }

            if (_managedProcess != null)
            {
                try
                {
                    if (!_managedProcess.HasExited)
                        return false;
                    exitCode = _managedProcess.ExitCode;
                    return true;
                }
                catch
                {
                    return true;
                }
            }

            return true;
        }

        ~LaunchedProcess()
        {
            Dispose(disposing: false);
        }

        public void Dispose()
        {
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        private void Dispose(bool disposing)
        {
            if (_processHandle != IntPtr.Zero)
            {
                CloseHandle(_processHandle);
                _processHandle = IntPtr.Zero;
            }

            if (disposing && _managedProcess != null)
            {
                _managedProcess.Dispose();
                _managedProcess = null;
            }
        }
    }

    public static class BootstrapStager
    {
        public const string BootstrapFileName = "HdtPluginBootstrap.dll";
        public const string HostFileName = "HdtPluginHost.dll";
        public const string ShimFileName = "HdtPluginApiShim.dll";
        public const string HarmonyFileName = "0Harmony.dll";
        public const string CecilFileName = "Mono.Cecil.dll";

        internal static readonly string[] RequiredFiles =
            { BootstrapFileName, HostFileName, ShimFileName, HarmonyFileName, CecilFileName };

        public static string[] CheckRequiredLoaderFiles(string loaderDir)
        {
            return RequiredFiles
                .Where(f => !File.Exists(Path.Combine(loaderDir, f)))
                .ToArray();
        }

        public static StageResult EnsureStaged(string loaderDir, string hdtExePath)
        {
            var result = new StageResult();
            if (string.IsNullOrWhiteSpace(loaderDir) || string.IsNullOrWhiteSpace(hdtExePath))
            {
                result.Error = "Invalid loader or HDT path.";
                return result;
            }

            var sourcePath = Path.Combine(loaderDir, BootstrapFileName);
            if (!File.Exists(sourcePath))
            {
                result.Error = "Missing " + BootstrapFileName + " in " + loaderDir;
                return result;
            }

            var hdtDir = Path.GetDirectoryName(hdtExePath);
            if (string.IsNullOrWhiteSpace(hdtDir) || !Directory.Exists(hdtDir))
            {
                result.Error = "HDT directory not found: " + hdtDir;
                return result;
            }

            var targetPath = Path.Combine(hdtDir, BootstrapFileName);
            result.StagedPath = targetPath;

            try
            {
                if (File.Exists(targetPath) && FilesHaveSameHash(sourcePath, targetPath))
                {
                    result.Success = true;
                    result.CopiedNewFile = false;
                    return result;
                }

                var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.Copy(sourcePath, tempPath, overwrite: true);
                try
                {
                    if (File.Exists(targetPath))
                        File.Replace(tempPath, targetPath, null);
                    else
                        File.Move(tempPath, targetPath);
                }
                catch
                {
                    try { File.Delete(tempPath); } catch { }
                    File.Copy(sourcePath, targetPath, overwrite: true);
                }

                result.Success = true;
                result.CopiedNewFile = true;
                return result;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
                return result;
            }
        }

        public static bool RemoveStaged(string hdtExePath, out string error)
        {
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(hdtExePath))
                return true;

            var hdtDir = Path.GetDirectoryName(hdtExePath);
            if (string.IsNullOrWhiteSpace(hdtDir))
                return true;

            var staged = Path.Combine(hdtDir, BootstrapFileName);
            if (!File.Exists(staged))
                return true;

            try
            {
                File.Delete(staged);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public static ProcessStartInfo BuildHdtStartInfo(string hdtExePath, string loaderDir, string arguments = null, bool skipHdtUpdate = false)
        {
            var hdtDir = Path.GetDirectoryName(hdtExePath) ?? string.Empty;
            var psi = new ProcessStartInfo
            {
                FileName = hdtExePath,
                WorkingDirectory = hdtDir,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = false
            };

            psi.EnvironmentVariables[PluginAppDomainManager.EnvAppDomainAsm] = PluginAppDomainManager.BootstrapAssemblyName;
            psi.EnvironmentVariables[PluginAppDomainManager.EnvAppDomainType] = PluginAppDomainManager.BootstrapTypeName;
            psi.EnvironmentVariables[PluginAppDomainManager.EnvLoaderDir] = Path.GetFullPath(loaderDir);
            if (skipHdtUpdate)
                psi.EnvironmentVariables[PluginAppDomainManager.EnvSkipHdtUpdate] = "1";

            return psi;
        }

        private const uint CreateUnicodeEnvironment = 0x00000400;
        private const uint CreateNewProcessGroup = 0x00000200;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateProcessW(
            string lpApplicationName,
            StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            [MarshalAs(UnmanagedType.Bool)] bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFO lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        public static LaunchedProcess StartDetachedProcess(ProcessStartInfo psi)
        {
            if (psi == null)
                throw new ArgumentNullException(nameof(psi));

            var envBlock = BuildUnicodeEnvironmentBlock(psi.EnvironmentVariables);
            var envHandle = GCHandle.Alloc(envBlock, GCHandleType.Pinned);
            try
            {
                var si = new STARTUPINFO { cb = Marshal.SizeOf(typeof(STARTUPINFO)) };
                var cmdText = "\"" + psi.FileName + "\"" + (string.IsNullOrWhiteSpace(psi.Arguments) ? string.Empty : " " + psi.Arguments);
                var cmdLine = new StringBuilder(cmdText);

                if (CreateProcessW(
                    psi.FileName,
                    cmdLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    bInheritHandles: false,
                    dwCreationFlags: CreateUnicodeEnvironment | CreateNewProcessGroup,
                    lpEnvironment: envHandle.AddrOfPinnedObject(),
                    lpCurrentDirectory: string.IsNullOrWhiteSpace(psi.WorkingDirectory) ? null : psi.WorkingDirectory,
                    lpStartupInfo: ref si,
                    lpProcessInformation: out var pi))
                {
                    var pid = pi.dwProcessId;
                    if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                    return new LaunchedProcess(pid, pi.hProcess);
                }
            }
            catch
            {
                // Fall back to standard Process.Start below only when CreateProcessW did not launch the process.
            }
            finally
            {
                if (envHandle.IsAllocated)
                    envHandle.Free();
            }

            var fallback = Process.Start(psi);
            return fallback == null ? null : new LaunchedProcess(fallback);
        }

        public static byte[] BuildUnicodeEnvironmentBlock(System.Collections.Specialized.StringDictionary env)
        {
            var entries = new List<KeyValuePair<string, string>>();
            foreach (DictionaryEntry de in env)
            {
                var k = de.Key as string;
                var v = de.Value as string;
                if (!string.IsNullOrEmpty(k) && v != null)
                    entries.Add(new KeyValuePair<string, string>(k, v));
            }

            if (entries.Count == 0)
                return Encoding.Unicode.GetBytes("\0\0");

            entries.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));

            var sb = new StringBuilder();
            for (var i = 0; i < entries.Count; i++)
            {
                sb.Append(entries[i].Key).Append('=').Append(entries[i].Value).Append('\0');
            }
            sb.Append('\0');
            return Encoding.Unicode.GetBytes(sb.ToString());
        }

        private static bool FilesHaveSameHash(string pathA, string pathB)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hashA;
                byte[] hashB;
                using (var fsA = File.OpenRead(pathA))
                    hashA = sha.ComputeHash(fsA);
                using (var fsB = File.OpenRead(pathB))
                    hashB = sha.ComputeHash(fsB);

                if (hashA.Length != hashB.Length)
                    return false;

                for (var i = 0; i < hashA.Length; i++)
                {
                    if (hashA[i] != hashB[i])
                        return false;
                }
                return true;
            }
        }
    }
}
