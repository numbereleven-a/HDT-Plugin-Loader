using System;
using System.IO;
using System.Xml.Linq;
using Microsoft.Win32;

namespace HdtPluginLoader.Core
{
    public static class SystemIntegration
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string LoaderRunValueName = "HDTPluginLoader";

        public static bool IsLoaderAutostartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false))
                {
                    var val = key?.GetValue(LoaderRunValueName) as string;
                    return !string.IsNullOrWhiteSpace(val);
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetLoaderAutostart(bool enabled, string loaderExePath)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKeyPath))
            {
                if (key == null)
                    throw new InvalidOperationException("Unable to open Windows Run registry key.");

                if (enabled)
                    key.SetValue(LoaderRunValueName, "\"" + Path.GetFullPath(loaderExePath) + "\"");
                else if (key.GetValue(LoaderRunValueName) != null)
                    key.DeleteValue(LoaderRunValueName, throwOnMissingValue: false);
            }
        }

        public static bool IsHdtNativeAutostartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false))
                {
                    if (key != null)
                    {
                        foreach (var name in key.GetValueNames())
                        {
                            if (name.IndexOf("Hearthstone", StringComparison.OrdinalIgnoreCase) >= 0
                                && name.IndexOf("PluginLoader", StringComparison.OrdinalIgnoreCase) < 0)
                            {
                                var val = key.GetValue(name) as string;
                                if (!string.IsNullOrWhiteSpace(val)
                                    && val.IndexOf("HearthstoneDeckTracker", StringComparison.OrdinalIgnoreCase) >= 0)
                                    return true;
                            }
                        }
                    }
                }

                var configPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "HearthstoneDeckTracker",
                    "config.xml");
                if (File.Exists(configPath))
                {
                    var doc = XDocument.Load(configPath);
                    var el = doc.Root?.Element("StartWithWindows");
                    if (el != null && string.Equals(el.Value?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch
            {
                // Best-effort detection only.
            }

            return false;
        }

        public static string CreateDesktopShortcut(string loaderExePath, string hdtExePath = null, string shortcutName = "HDT + Plugins.lnk")
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var shortcutPath = Path.Combine(desktop, shortcutName);

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null)
                throw new InvalidOperationException("WScript.Shell COM component is unavailable.");

            dynamic shell = Activator.CreateInstance(shellType);
            dynamic shortcut = shell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = Path.GetFullPath(loaderExePath);
            shortcut.WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(loaderExePath)) ?? string.Empty;
            shortcut.Description = "Launch Hearthstone Deck Tracker with plugins";
            shortcut.IconLocation = Path.GetFullPath(loaderExePath) + ",0";
            shortcut.Save();

            return shortcutPath;
        }
    }
}
