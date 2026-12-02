using System;
using System.Reflection;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("HdtPluginHost")]
[assembly: InternalsVisibleTo("HdtPluginLoader.Tests")]

namespace Hearthstone_Deck_Tracker.API
{
    public static class ShimRuntime
    {
        public static Func<Assembly, bool> IsPluginAssemblyEnabled { get; set; }
        public static Action<string, Exception> ErrorLogger { get; set; }
        public static Action<string> WarnLogger { get; set; }
        public static int MaxPluginExecutionTimeMs { get; set; } = 100;

        internal static bool IsEnabled(Assembly ownerAssembly)
        {
            if (ownerAssembly == null)
                return true;

            var predicate = IsPluginAssemblyEnabled;
            if (predicate == null)
                return true;

            try
            {
                return predicate(ownerAssembly);
            }
            catch
            {
                return true;
            }
        }

        internal static void LogError(string message, Exception ex)
        {
            try
            {
                ErrorLogger?.Invoke(message, ex);
            }
            catch
            {
                // Logging must never throw back into HDT.
            }
        }

        internal static void LogWarn(string message)
        {
            try
            {
                WarnLogger?.Invoke(message);
            }
            catch
            {
                // Logging must never throw back into HDT.
            }
        }
    }
}
