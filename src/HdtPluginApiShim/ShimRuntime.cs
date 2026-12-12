using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using Hearthstone_Deck_Tracker.Plugins;

[assembly: InternalsVisibleTo("HdtPluginHost")]
[assembly: InternalsVisibleTo("HdtPluginLoader.Tests")]

namespace Hearthstone_Deck_Tracker.API
{
    public sealed class PluginSubscriberOwner
    {
        public Assembly Assembly { get; }
        public Type OwnerType { get; }
        public IPlugin PluginInstance { get; }
        public int LoadGeneration { get; }
        internal System.Diagnostics.StackFrame SubscriptionSite { get; set; }

        public PluginSubscriberOwner(Assembly assembly, Type ownerType, IPlugin pluginInstance, int loadGeneration = 0)
        {
            Assembly = assembly;
            OwnerType = ownerType;
            PluginInstance = pluginInstance;
            LoadGeneration = loadGeneration;
        }
    }

    public static class ShimRuntime
    {
        [ThreadStatic]
        private static IPlugin _currentPluginInstance;

        [ThreadStatic]
        private static Type _currentPluginType;

        [ThreadStatic]
        private static int _currentLoadGeneration;

        public static Func<Assembly, bool> IsPluginAssemblyEnabled { get; set; }
        public static Func<PluginSubscriberOwner, bool> IsSubscriberEnabled { get; set; }
        public static Action<string, Exception> ErrorLogger { get; set; }
        public static Action<string> WarnLogger { get; set; }
        public static int MaxPluginExecutionTimeMs { get; set; } = 100;

        internal static IPlugin CurrentPluginInstance => _currentPluginInstance;
        internal static Type CurrentPluginType => _currentPluginType;
        internal static int CurrentLoadGeneration => _currentLoadGeneration;

        internal static IDisposable PushPluginScope(Type pluginType, IPlugin pluginInstance, int loadGeneration = 0)
        {
            var prevType = _currentPluginType;
            var prevInstance = _currentPluginInstance;
            var prevGen = _currentLoadGeneration;
            _currentPluginType = pluginType ?? pluginInstance?.GetType();
            _currentPluginInstance = pluginInstance;
            _currentLoadGeneration = loadGeneration;
            return new ScopePopper(prevType, prevInstance, prevGen);
        }

        internal static bool IsEnabled(PluginSubscriberOwner owner)
        {
            if (owner == null)
                return true;

            var subscriberPredicate = IsSubscriberEnabled;
            if (subscriberPredicate != null)
            {
                try
                {
                    return subscriberPredicate(owner);
                }
                catch
                {
                    return true;
                }
            }

            if (owner.Assembly == null)
                return true;

            var assemblyPredicate = IsPluginAssemblyEnabled;
            if (assemblyPredicate == null)
                return true;

            try
            {
                return assemblyPredicate(owner.Assembly);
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

        private sealed class ScopePopper : IDisposable
        {
            private readonly Type _prevType;
            private readonly IPlugin _prevInstance;
            private readonly int _prevGen;
            private bool _disposed;

            public ScopePopper(Type prevType, IPlugin prevInstance, int prevGen)
            {
                _prevType = prevType;
                _prevInstance = prevInstance;
                _prevGen = prevGen;
            }

            public void Dispose()
            {
                if (_disposed)
                    return;
                _disposed = true;
                _currentPluginType = _prevType;
                _currentPluginInstance = _prevInstance;
                _currentLoadGeneration = _prevGen;
            }
        }
    }
}
