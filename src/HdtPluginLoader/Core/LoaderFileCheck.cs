using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static HdtPluginLoader.Core.AppLocalization;

namespace HdtPluginLoader.Core
{
    internal static class LoaderFileCheck
    {
        private const string ZoneStream = ":Zone.Identifier";
        private const int InternetZone = 3;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetPrivateProfileInt(string section, string key, int fallback, string file);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool DeleteFile(string path);

        private static bool IsBlocked(string path) =>
            GetPrivateProfileInt("ZoneTransfer", "ZoneId", 0, path + ZoneStream) == InternetZone;

        internal static bool Prepare(string directory, Func<IReadOnlyList<string>, bool> confirm)
        {
            var blocked = BootstrapStager.RequiredFiles
                .Where(name => IsBlocked(Path.Combine(directory, name))).ToArray();
            if (blocked.Length == 0)
                return true;

            var hashes = typeof(LoaderFileCheck).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .ToDictionary(a => a.Key, a => a.Value);
            // Keep the verified binaries open for reading until the user decides.
            var files = new List<FileStream>();
            try
            {
                using (var sha = SHA256.Create())
                {
                    foreach (var name in BootstrapStager.RequiredFiles)
                    {
                        var path = Path.Combine(directory, name);
                        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                            throw InvalidFile(name);

                        var file = File.OpenRead(path);
                        files.Add(file);
                        var hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
                        if (!hashes.TryGetValue(name, out var expected) || hash != expected)
                            throw InvalidFile(name);
                    }
                }

                if (!confirm(Array.AsReadOnly(blocked)))
                    return false;

                foreach (var name in blocked)
                {
                    var path = Path.Combine(directory, name);
                    if (IsBlocked(path) && !DeleteFile(path + ZoneStream))
                        throw new IOException(string.Format(T(
                            "Не удалось разблокировать {0}. Распакуйте лаунчер в папку с правом записи.",
                            "Could not unblock {0}. Extract the loader to a writable folder."), name));
                }
                return true;
            }
            finally
            {
                foreach (var file in files)
                    file.Dispose();
            }
        }

        private static InvalidDataException InvalidFile(string name) =>
            new InvalidDataException(string.Format(T(
                "Файл {0} отсутствует или не соответствует этой сборке. Распакуйте все файлы из одного архива релиза.",
                "{0} is missing or does not match this build. Extract all files from the same release ZIP."), name));
    }
}
