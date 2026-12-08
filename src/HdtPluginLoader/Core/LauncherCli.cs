using System;
using System.Globalization;

namespace HdtPluginLoader.Core
{
    public enum LauncherAction
    {
        QuickLaunch,
        ShowSettings,
        RestartWithPlugins,
        ManagePlugins,
        Uninstall,
        WaitForHdtUpdate
    }

    public sealed class LauncherCliOptions
    {
        public LauncherAction Action { get; set; } = LauncherAction.QuickLaunch;
        public int? OldPid { get; set; }
        public string HdtExePath { get; set; } = string.Empty;
    }

    public static class LauncherCli
    {
        public static LauncherAction Parse(string[] args)
        {
            return ParseOptions(args).Action;
        }

        public static LauncherCliOptions ParseOptions(string[] args)
        {
            var options = new LauncherCliOptions();
            if (args == null || args.Length == 0)
                return options;

            var actionSet = false;
            for (var i = 0; i < args.Length; i++)
            {
                var raw = (args[i] ?? string.Empty).Trim();
                var arg = raw.ToLowerInvariant();
                switch (arg)
                {
                    case "--settings":
                    case "-settings":
                    case "/settings":
                    case "--ui":
                    case "-ui":
                    case "/ui":
                        if (!actionSet)
                        {
                            options.Action = LauncherAction.ShowSettings;
                            actionSet = true;
                        }
                        break;

                    case "--restart":
                    case "-restart":
                    case "/restart":
                        if (!actionSet)
                        {
                            options.Action = LauncherAction.RestartWithPlugins;
                            actionSet = true;
                        }
                        break;

                    case "--manage":
                    case "-manage":
                    case "/manage":
                        if (!actionSet)
                        {
                            options.Action = LauncherAction.ManagePlugins;
                            actionSet = true;
                        }
                        break;

                    case "--uninstall":
                    case "-uninstall":
                    case "/uninstall":
                    case "--cleanup":
                        if (!actionSet)
                        {
                            options.Action = LauncherAction.Uninstall;
                            actionSet = true;
                        }
                        break;

                    case "--wait-update":
                    case "-wait-update":
                    case "/wait-update":
                        if (!actionSet)
                        {
                            options.Action = LauncherAction.WaitForHdtUpdate;
                            actionSet = true;
                        }
                        break;

                    case "--old-pid":
                    case "-old-pid":
                    case "/old-pid":
                        if (i + 1 < args.Length
                            && int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)
                            && pid > 0)
                        {
                            options.OldPid = pid;
                            i++;
                        }
                        break;

                    case "--hdt-exe":
                    case "-hdt-exe":
                    case "/hdt-exe":
                        if (i + 1 < args.Length && !string.IsNullOrWhiteSpace(args[i + 1]))
                        {
                            options.HdtExePath = args[i + 1].Trim().Trim('"');
                            i++;
                        }
                        break;
                }
            }

            return options;
        }
    }
}
