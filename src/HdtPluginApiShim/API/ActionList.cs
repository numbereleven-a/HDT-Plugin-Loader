using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;

namespace Hearthstone_Deck_Tracker.API
{
    public class ActionList<T>
    {
        private readonly object _sync = new object();
        private readonly List<Entry> _entries = new List<Entry>();

        private sealed class Entry
        {
            public readonly Assembly OwnerAssembly;
            public readonly Action<T> Action;

            public Entry(Assembly ownerAssembly, Action<T> action)
            {
                OwnerAssembly = ownerAssembly;
                Action = action;
            }
        }

        public void Add(Action<T> action)
        {
            if (action == null)
                return;

            var owner = ActionListOwnerResolver.Resolve(action);
            lock (_sync)
            {
                for (var i = 0; i < _entries.Count; i++)
                {
                    var existing = _entries[i].Action;
                    if (ReferenceEquals(existing.Target, action.Target) && Equals(existing.Method, action.Method))
                        return;
                }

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
                if (!ShimRuntime.IsEnabled(entry.OwnerAssembly))
                    continue;

                var sw = Stopwatch.StartNew();
                try
                {
                    entry.Action.Invoke(arg);
                }
                catch (Exception ex)
                {
                    ShimRuntime.LogError(
                        "Error invoking plugin event handler (" + (entry.OwnerAssembly?.GetName().Name ?? "unknown") + ")",
                        ex);
                }
                finally
                {
                    sw.Stop();
                    var maxMs = ShimRuntime.MaxPluginExecutionTimeMs;
                    if (maxMs > 0 && sw.ElapsedMilliseconds > maxMs)
                    {
                        ShimRuntime.LogWarn(
                            "Plugin event handler (" + (entry.OwnerAssembly?.GetName().Name ?? "unknown") +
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
    }

    public class ActionList
    {
        private readonly object _sync = new object();
        private readonly List<Entry> _entries = new List<Entry>();

        private sealed class Entry
        {
            public readonly Assembly OwnerAssembly;
            public readonly Action Action;

            public Entry(Assembly ownerAssembly, Action action)
            {
                OwnerAssembly = ownerAssembly;
                Action = action;
            }
        }

        public void Add(Action action)
        {
            if (action == null)
                return;

            var owner = ActionListOwnerResolver.Resolve(action);
            lock (_sync)
            {
                for (var i = 0; i < _entries.Count; i++)
                {
                    var existing = _entries[i].Action;
                    if (ReferenceEquals(existing.Target, action.Target) && Equals(existing.Method, action.Method))
                        return;
                }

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
                if (!ShimRuntime.IsEnabled(entry.OwnerAssembly))
                    continue;

                var sw = Stopwatch.StartNew();
                try
                {
                    entry.Action.Invoke();
                }
                catch (Exception ex)
                {
                    ShimRuntime.LogError(
                        "Error invoking plugin event handler (" + (entry.OwnerAssembly?.GetName().Name ?? "unknown") + ")",
                        ex);
                }
                finally
                {
                    sw.Stop();
                    var maxMs = ShimRuntime.MaxPluginExecutionTimeMs;
                    if (maxMs > 0 && sw.ElapsedMilliseconds > maxMs)
                    {
                        ShimRuntime.LogWarn(
                            "Plugin event handler (" + (entry.OwnerAssembly?.GetName().Name ?? "unknown") +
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
    }

    internal static class ActionListOwnerResolver
    {
        private static readonly Assembly ShimAssembly = typeof(ActionList).Assembly;

        public static Assembly Resolve(Delegate del)
        {
            if (del == null)
                return null;

            var declaringAsm = del.Method?.DeclaringType?.Assembly;
            if (IsPluginCandidate(declaringAsm))
                return declaringAsm;

            var targetAsm = del.Target?.GetType().Assembly;
            if (IsPluginCandidate(targetAsm))
                return targetAsm;

            try
            {
                var trace = new StackTrace(skipFrames: 2, fNeedFileInfo: false);
                var frames = trace.GetFrames();
                if (frames != null)
                {
                    for (var i = 0; i < frames.Length; i++)
                    {
                        var asm = frames[i]?.GetMethod()?.DeclaringType?.Assembly;
                        if (IsPluginCandidate(asm))
                            return asm;
                    }
                }
            }
            catch
            {
                // Fall back to null owner (always enabled).
            }

            return null;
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
