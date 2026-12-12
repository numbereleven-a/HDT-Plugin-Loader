using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Hearthstone_Deck_Tracker.Plugins;

namespace Hearthstone_Deck_Tracker.API
{
    public class ActionList<T>
    {
        private readonly object _sync = new object();
        private readonly List<Entry> _entries = new List<Entry>();

        private sealed class Entry
        {
            public readonly PluginSubscriberOwner Owner;
            public readonly Action<T> Action;

            public Entry(PluginSubscriberOwner owner, Action<T> action)
            {
                Owner = owner;
                Action = action;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Add(Action<T> action)
        {
            if (action == null)
                return;

            var owner = ActionListOwnerResolver.Resolve(action);
            lock (_sync)
            {
                var replaceIndex = -1;
                for (var i = 0; i < _entries.Count; i++)
                {
                    var existingEntry = _entries[i];
                    var existing = existingEntry.Action;
                    if (ReferenceEquals(existing.Target, action.Target) && Equals(existing.Method, action.Method))
                    {
                        if (owner != null && existingEntry.Owner != null
                            && ReferenceEquals(existingEntry.Owner.PluginInstance, owner.PluginInstance)
                            && owner.LoadGeneration > existingEntry.Owner.LoadGeneration)
                        {
                            _entries[i] = new Entry(owner, action);
                        }
                        return;
                    }

                    if (replaceIndex < 0
                        && ActionListOwnerResolver.IsStaleOnLoadReplacement(existingEntry.Owner, existing.Method, owner, action.Method))
                    {
                        replaceIndex = i;
                    }
                }

                if (replaceIndex >= 0)
                    _entries[replaceIndex] = new Entry(owner, action);
                else
                    _entries.Add(new Entry(owner, action));
            }
        }

        internal void Execute(T arg)
        {
            Entry[] snapshot;
            lock (_sync)
            {
                if (_entries.Count == 0)
                    return;
                snapshot = _entries.ToArray();
            }

            for (var i = 0; i < snapshot.Length; i++)
            {
                var entry = snapshot[i];
                if (!ShimRuntime.IsEnabled(entry.Owner))
                    continue;

                var sw = Stopwatch.StartNew();
                try
                {
                    entry.Action.Invoke(arg);
                }
                catch (Exception ex)
                {
                    ShimRuntime.LogError(
                        "Error invoking plugin event handler (" + DescribeOwner(entry.Owner) + ")",
                        ex);
                }
                finally
                {
                    sw.Stop();
                    var maxMs = ShimRuntime.MaxPluginExecutionTimeMs;
                    if (maxMs > 0 && sw.ElapsedMilliseconds > maxMs)
                    {
                        ShimRuntime.LogWarn(
                            "Plugin event handler (" + DescribeOwner(entry.Owner) +
                            ") took " + sw.ElapsedMilliseconds + " ms.");
                    }
                }
            }
        }

        internal int Count
        {
            get
            {
                lock (_sync)
                    return _entries.Count;
            }
        }

        internal void Clear()
        {
            lock (_sync)
                _entries.Clear();
        }

        private static string DescribeOwner(PluginSubscriberOwner owner)
        {
            return owner?.OwnerType?.Name ?? owner?.Assembly?.GetName().Name ?? "unknown";
        }
    }

    public class ActionList
    {
        private readonly object _sync = new object();
        private readonly List<Entry> _entries = new List<Entry>();

        private sealed class Entry
        {
            public readonly PluginSubscriberOwner Owner;
            public readonly Action Action;

            public Entry(PluginSubscriberOwner owner, Action action)
            {
                Owner = owner;
                Action = action;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Add(Action action)
        {
            if (action == null)
                return;

            var owner = ActionListOwnerResolver.Resolve(action);
            lock (_sync)
            {
                var replaceIndex = -1;
                for (var i = 0; i < _entries.Count; i++)
                {
                    var existingEntry = _entries[i];
                    var existing = existingEntry.Action;
                    if (ReferenceEquals(existing.Target, action.Target) && Equals(existing.Method, action.Method))
                    {
                        if (owner != null && existingEntry.Owner != null
                            && ReferenceEquals(existingEntry.Owner.PluginInstance, owner.PluginInstance)
                            && owner.LoadGeneration > existingEntry.Owner.LoadGeneration)
                        {
                            _entries[i] = new Entry(owner, action);
                        }
                        return;
                    }

                    if (replaceIndex < 0
                        && ActionListOwnerResolver.IsStaleOnLoadReplacement(existingEntry.Owner, existing.Method, owner, action.Method))
                    {
                        replaceIndex = i;
                    }
                }

                if (replaceIndex >= 0)
                    _entries[replaceIndex] = new Entry(owner, action);
                else
                    _entries.Add(new Entry(owner, action));
            }
        }

        internal void Execute()
        {
            Entry[] snapshot;
            lock (_sync)
            {
                if (_entries.Count == 0)
                    return;
                snapshot = _entries.ToArray();
            }

            for (var i = 0; i < snapshot.Length; i++)
            {
                var entry = snapshot[i];
                if (!ShimRuntime.IsEnabled(entry.Owner))
                    continue;

                var sw = Stopwatch.StartNew();
                try
                {
                    entry.Action.Invoke();
                }
                catch (Exception ex)
                {
                    ShimRuntime.LogError(
                        "Error invoking plugin event handler (" + DescribeOwner(entry.Owner) + ")",
                        ex);
                }
                finally
                {
                    sw.Stop();
                    var maxMs = ShimRuntime.MaxPluginExecutionTimeMs;
                    if (maxMs > 0 && sw.ElapsedMilliseconds > maxMs)
                    {
                        ShimRuntime.LogWarn(
                            "Plugin event handler (" + DescribeOwner(entry.Owner) +
                            ") took " + sw.ElapsedMilliseconds + " ms.");
                    }
                }
            }
        }

        internal int Count
        {
            get
            {
                lock (_sync)
                    return _entries.Count;
            }
        }

        internal void Clear()
        {
            lock (_sync)
                _entries.Clear();
        }

        private static string DescribeOwner(PluginSubscriberOwner owner)
        {
            return owner?.OwnerType?.Name ?? owner?.Assembly?.GetName().Name ?? "unknown";
        }
    }

    internal static class ActionListOwnerResolver
    {
        private static readonly Assembly ShimAssembly = typeof(ActionList).Assembly;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static PluginSubscriberOwner Resolve(Delegate del)
        {
            if (del == null)
                return null;

            IPlugin pluginInstance = del.Target as IPlugin;
            Type ownerType = pluginInstance?.GetType();
            Assembly ownerAssembly = ownerType?.Assembly;

            // If a plugin is currently inside construction or OnLoad(), bind subscriptions
            // (including lambdas, closures, and helper objects) to that exact plugin instance.
            if (pluginInstance == null && ShimRuntime.CurrentPluginInstance != null)
            {
                pluginInstance = ShimRuntime.CurrentPluginInstance;
                ownerType = ShimRuntime.CurrentPluginType ?? pluginInstance.GetType();
                ownerAssembly = ownerType.Assembly;
            }
            else if (ownerType == null && ShimRuntime.CurrentPluginType != null)
            {
                ownerType = ShimRuntime.CurrentPluginType;
                ownerAssembly = ownerType.Assembly;
            }

            if (ownerType == null)
            {
                var targetType = FindPluginTypeInHierarchy(del.Target?.GetType());
                if (targetType != null)
                {
                    ownerType = targetType;
                    ownerAssembly = targetType.Assembly;
                }
            }

            if (ownerType == null)
            {
                var declaringType = FindPluginTypeInHierarchy(del.Method?.DeclaringType);
                if (declaringType != null)
                {
                    ownerType = declaringType;
                    ownerAssembly = declaringType.Assembly;
                }
            }

            if (ownerType == null)
            {
                var targetDecl = del.Method?.DeclaringType;
                if (targetDecl != null && IsPluginCandidate(targetDecl.Assembly))
                {
                    ownerType = UnwrapClosureDeclaringType(targetDecl);
                    ownerAssembly = ownerType.Assembly;
                }
            }

            if (ownerAssembly == null)
            {
                try
                {
                    var trace = new StackTrace(skipFrames: 2, fNeedFileInfo: false);
                    var frames = trace.GetFrames();
                    if (frames != null)
                    {
                        for (var i = 0; i < frames.Length; i++)
                        {
                            var decl = frames[i]?.GetMethod()?.DeclaringType;
                            if (decl == null || !IsPluginCandidate(decl.Assembly))
                                continue;

                            var pluginType = FindPluginTypeInHierarchy(decl);
                            ownerType = pluginType ?? UnwrapClosureDeclaringType(decl);
                            ownerAssembly = ownerType.Assembly;
                            break;
                        }
                    }
                }
                catch
                {
                    // Fall back to null owner (always enabled).
                }
            }

            if (ownerAssembly == null && ownerType == null && pluginInstance == null)
                return null;

            var loadGeneration = pluginInstance != null
                && ReferenceEquals(pluginInstance, ShimRuntime.CurrentPluginInstance)
                ? ShimRuntime.CurrentLoadGeneration
                : 0;

            var owner = new PluginSubscriberOwner(ownerAssembly, ownerType, pluginInstance, loadGeneration);
            if (loadGeneration > 0)
            {
                // Resolve -> Add -> plugin. Two helpers can share a handler method but
                // subscribe at different sites, one just once and one on every load.
                owner.SubscriptionSite = new StackFrame(2, false);
            }
            return owner;
        }

        public static bool IsStaleOnLoadReplacement(
            PluginSubscriberOwner existingOwner,
            MethodInfo existingMethod,
            PluginSubscriberOwner newOwner,
            MethodInfo newMethod)
        {
            if (existingOwner == null || newOwner == null)
                return false;
            if (existingOwner.PluginInstance == null || newOwner.PluginInstance == null)
                return false;
            if (!ReferenceEquals(existingOwner.PluginInstance, newOwner.PluginInstance))
                return false;
            if (existingOwner.LoadGeneration <= 0 || newOwner.LoadGeneration <= existingOwner.LoadGeneration)
                return false;

            var previous = existingOwner.SubscriptionSite;
            var current = newOwner.SubscriptionSite;
            return Equals(existingMethod, newMethod)
                && previous != null && current != null
                && previous.GetNativeOffset() != StackFrame.OFFSET_UNKNOWN
                && previous.GetNativeOffset() == current.GetNativeOffset()
                && Equals(previous.GetMethod(), current.GetMethod());
        }

        private static Type FindPluginTypeInHierarchy(Type candidate)
        {
            for (var current = candidate; current != null; current = current.DeclaringType)
            {
                if (typeof(IPlugin).IsAssignableFrom(current) && !current.IsInterface)
                    return current;
            }

            return null;
        }

        private static Type UnwrapClosureDeclaringType(Type type)
        {
            var current = type;
            while (current?.DeclaringType != null && current.Name.StartsWith("<", StringComparison.Ordinal))
                current = current.DeclaringType;
            return current;
        }

        private static bool IsPluginCandidate(Assembly asm)
        {
            if (asm == null || ReferenceEquals(asm, ShimAssembly))
                return false;

            var name = asm.GetName().Name;
            if (string.IsNullOrEmpty(name))
                return false;

            return !name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("System", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("System.Core", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("HdtPluginHost", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("HearthstoneDeckTracker", StringComparison.OrdinalIgnoreCase);
        }
    }
}
