using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;

namespace HdtPluginHost.Diagnostics
{
    public static class HostLogger
    {
        private const long MaxLogBytes = 1024 * 1024;
        private static readonly object FileLock = new object();
        private static readonly ConcurrentDictionary<string, DateTime> ThrottleMap = new ConcurrentDictionary<string, DateTime>(StringComparer.Ordinal);
        private static string _logPath;

        public static string LogFilePath
        {
            get
            {
                if (!string.IsNullOrEmpty(_logPath))
                    return _logPath;

                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "HDT-Plugin-Loader",
                    "logs");
                _logPath = Path.Combine(dir, "host.log");
                return _logPath;
            }
            set => _logPath = value;
        }

        public static void Info(string message) => Write("INFO", message, null);
        public static void Warn(string message) => Write("WARN", message, null);
        public static void Error(string message, Exception ex = null) => Write("ERROR", message, ex);

        public static void ErrorThrottled(string key, string message, Exception ex, int intervalSeconds = 15)
        {
            var now = DateTime.UtcNow;
            if (ThrottleMap.TryGetValue(key, out var nextAllowed) && now < nextAllowed)
                return;

            ThrottleMap[key] = now.AddSeconds(intervalSeconds);
            Write("ERROR", message, ex);
        }

        private static void Write(string level, string message, Exception ex)
        {
            try
            {
                var path = LogFilePath;
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var sb = new StringBuilder();
                sb.Append('[').Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("] ");
                sb.Append('[').Append(level).Append("] ");
                sb.Append(message ?? string.Empty);
                if (ex != null)
                    sb.AppendLine().Append(ex);
                sb.AppendLine();

                lock (FileLock)
                {
                    RotateIfNeededLocked(path);
                    File.AppendAllText(path, sb.ToString(), Encoding.UTF8);
                }
            }
            catch
            {
                // Never throw out of logger.
            }
        }

        private static void RotateIfNeededLocked(string path)
        {
            if (!File.Exists(path))
                return;

            var info = new FileInfo(path);
            if (info.Length < MaxLogBytes)
                return;

            var backup = path + ".old";
            if (File.Exists(backup))
                File.Delete(backup);
            File.Move(path, backup);
        }
    }
}
