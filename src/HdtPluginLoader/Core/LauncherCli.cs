using System;

namespace HdtPluginLoader.Core
{
    public enum LauncherAction
    {
        QuickLaunch,
        ShowSettings,
        RestartWithPlugins,
        ManagePlugins,
        Uninstall
    }

    public static class LauncherCli
    {
        public static LauncherAction Parse(string[] args)
        {
            if (args == null || args.Length == 0)
                return LauncherAction.QuickLaunch;

            for (var i = 0; i < args.Length; i++)
            {
                var arg = (args[i] ?? string.Empty).Trim().ToLowerInvariant();
                switch (arg)
                {
                    case "--settings":
                    case "-settings":
                    case "/settings":
                    case "--ui":
                    case "-ui":
                    case "/ui":
                        return LauncherAction.ShowSettings;

                    case "--restart":
                    case "-restart":
                    case "/restart":
                        return LauncherAction.RestartWithPlugins;

                    case "--manage":
                    case "-manage":
                    case "/manage":
                        return LauncherAction.ManagePlugins;

                    case "--uninstall":
                    case "-uninstall":
                    case "/uninstall":
                    case "--cleanup":
                        return LauncherAction.Uninstall;
                }
            }

            return LauncherAction.QuickLaunch;
        }
    }
}
