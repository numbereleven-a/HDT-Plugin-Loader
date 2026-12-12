using System;
using System.CodeDom.Compiler;
using System.IO;
using System.Linq;
using HdtPluginHost.Config;
using HdtPluginHost.Events;
using HdtPluginHost.Rewriting;
using HdtPluginHost.Runtime;
using Hearthstone_Deck_Tracker.API;
using Hearthstone_Deck_Tracker.Plugins;
using Microsoft.CSharp;
using Xunit;

namespace HdtPluginLoader.Tests
{
    [Collection(SharedRuntimeStateCollection.Name)]
    public sealed class MultiPluginAndInheritanceTests : IDisposable
    {
        private readonly string _tempRoot;
        private readonly string _prevLogPath;

        public MultiPluginAndInheritanceTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "HdtMultiPluginTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
            _prevLogPath = HdtPluginHost.Diagnostics.HostLogger.LogFilePath;
            HdtPluginHost.Diagnostics.HostLogger.LogFilePath = Path.Combine(_tempRoot, "test-host.log");
            GameEvents.OnGameStart.Clear();
        }

        public void Dispose()
        {
            GameEvents.OnGameStart.Clear();
            ShimRuntime.IsSubscriberEnabled = null;
            ShimRuntime.IsPluginAssemblyEnabled = null;
            HdtPluginHost.Diagnostics.HostLogger.LogFilePath = _prevLogPath;
            try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, recursive: true); } catch { }
        }

        [Fact]
        public void HostManager_GatesEventsPerPluginInstanceWithinSameAssembly()
        {
            var pluginsDir = Path.Combine(_tempRoot, "plugins");
            var cacheDir = Path.Combine(_tempRoot, "cache");
            Directory.CreateDirectory(pluginsDir);

            var multiDll = Path.Combine(pluginsDir, "TwoPluginsInOne.dll");
            CompilePluginSource(multiDll, @"
using System;
using System.Windows.Controls;
using Hearthstone_Deck_Tracker.API;
using Hearthstone_Deck_Tracker.Plugins;

namespace MultiTest
{
    public sealed class PluginAlpha : IPlugin
    {
        public static int Calls;
        public string Name { get { return ""PluginAlpha""; } }
        public string Description { get { return """"; } }
        public string ButtonText { get { return ""Settings""; } }
        public string Author { get { return ""Test""; } }
        public Version Version { get { return new Version(1, 0); } }
        public MenuItem MenuItem { get { return null; } }
        public void OnLoad() { GameEvents.OnGameStart.Add(() => Calls++); }
        public void OnUnload() { }
        public void OnButtonPress() { }
        public void OnUpdate() { }
    }

    public sealed class PluginBeta : IPlugin
    {
        public static int Calls;
        public string Name { get { return ""PluginBeta""; } }
        public string Description { get { return """"; } }
        public string ButtonText { get { return ""Settings""; } }
        public string Author { get { return ""Test""; } }
        public Version Version { get { return new Version(1, 0); } }
        public MenuItem MenuItem { get { return null; } }
        public void OnLoad() { GameEvents.OnGameStart.Add(() => Calls++); }
        public void OnUnload() { }
        public void OnButtonPress() { }
        public void OnUpdate() { }
    }
}");

            var config = new PluginConfigStore(Path.Combine(_tempRoot, "cfg.json"), Path.Combine(_tempRoot, "none.xml"));
            var rewriter = new PluginAssemblyRewriter(cacheDir);
            var manager = new PluginHostManager(_tempRoot, new HdtEventBridge(), pluginsDir, Path.Combine(_tempRoot, "portable"), config, rewriter);
            try
            {
                Assert.Equal(2, manager.DiscoverAndLoadAll());
                var snapshot = manager.GetPluginsSnapshot();
                var alpha = snapshot.Single(p => p.Name == "PluginAlpha");
                var beta = snapshot.Single(p => p.Name == "PluginBeta");

                var alphaType = alpha.Instance.GetType();
                var betaType = beta.Instance.GetType();
                int GetCalls(Type t) => (int)t.GetField("Calls").GetValue(null);

                // Both enabled -> both receive OnGameStart
                ShimEventDispatcher.RaiseGameStart();
                Assert.Equal(1, GetCalls(alphaType));
                Assert.Equal(1, GetCalls(betaType));

                // Disable only PluginAlpha -> PluginAlpha must NOT receive event, PluginBeta MUST still receive it
                manager.SetEnabled(alpha, false);
                ShimEventDispatcher.RaiseGameStart();
                Assert.Equal(1, GetCalls(alphaType));
                Assert.Equal(2, GetCalls(betaType));

                // Re-enable PluginAlpha -> both receive event again (and without double-firing)
                manager.SetEnabled(alpha, true);
                ShimEventDispatcher.RaiseGameStart();
                Assert.Equal(2, GetCalls(alphaType));
                Assert.Equal(3, GetCalls(betaType));
            }
            finally
            {
                manager.Shutdown();
            }
        }

        [Fact]
        public void HostManager_ReEnablingPluginWithFreshOnLoadHelperDoesNotDoubleFireAndPreservesGuardedPlugins()
        {
            var pluginsDir = Path.Combine(_tempRoot, "plugins-toggle");
            var cacheDir = Path.Combine(_tempRoot, "cache-toggle");
            Directory.CreateDirectory(pluginsDir);

            var toggleDll = Path.Combine(pluginsDir, "ToggleLifecycle.dll");
            CompilePluginSource(toggleDll, @"
using System;
using System.Windows.Controls;
using Hearthstone_Deck_Tracker.API;
using Hearthstone_Deck_Tracker.Plugins;

namespace ToggleTest
{
    public sealed class FreshHelperPlugin : IPlugin
    {
        public static int HelperCalls;
        public static int PermanentCalls;
        private Helper _permanent;
        private sealed class Helper
        {
            public bool Permanent;
            public void HandleStart()
            {
                if (Permanent) PermanentCalls++;
                else HelperCalls++;
            }
        }
        public string Name { get { return ""FreshHelper""; } }
        public string Description { get { return """"; } }
        public string ButtonText { get { return ""Settings""; } }
        public string Author { get { return ""Test""; } }
        public Version Version { get { return new Version(1, 0); } }
        public MenuItem MenuItem { get { return null; } }
        public void OnLoad()
        {
            if (_permanent == null)
            {
                _permanent = new Helper { Permanent = true };
                GameEvents.OnGameStart.Add(_permanent.HandleStart);
            }
            var h = new Helper();
            GameEvents.OnGameStart.Add(h.HandleStart);
        }
        public void OnUnload() { }
        public void OnButtonPress() { }
        public void OnUpdate() { }
    }

    public sealed class SubscribeOncePlugin : IPlugin
    {
        public static int GuardedCalls;
        private bool _subscribed;
        public string Name { get { return ""SubscribeOnce""; } }
        public string Description { get { return """"; } }
        public string ButtonText { get { return ""Settings""; } }
        public string Author { get { return ""Test""; } }
        public Version Version { get { return new Version(1, 0); } }
        public MenuItem MenuItem { get { return null; } }
        public void OnLoad()
        {
            if (!_subscribed)
            {
                _subscribed = true;
                GameEvents.OnGameStart.Add(() => GuardedCalls++);
            }
        }
        public void OnUnload() { }
        public void OnButtonPress() { }
        public void OnUpdate() { }
    }
}");

            var config = new PluginConfigStore(Path.Combine(_tempRoot, "cfg-toggle.json"), Path.Combine(_tempRoot, "none.xml"));
            var rewriter = new PluginAssemblyRewriter(cacheDir);
            var manager = new PluginHostManager(_tempRoot, new HdtEventBridge(), pluginsDir, Path.Combine(_tempRoot, "portable-toggle"), config, rewriter);
            try
            {
                Assert.Equal(2, manager.DiscoverAndLoadAll());
                var snapshot = manager.GetPluginsSnapshot();
                var fresh = snapshot.Single(p => p.Name == "FreshHelper");
                var guarded = snapshot.Single(p => p.Name == "SubscribeOnce");

                int GetFreshCalls() => (int)fresh.Instance.GetType().GetField("HelperCalls").GetValue(null);
                int GetGuardedCalls() => (int)guarded.Instance.GetType().GetField("GuardedCalls").GetValue(null);

                ShimEventDispatcher.RaiseGameStart();
                Assert.Equal(1, GetFreshCalls());
                Assert.Equal(1, GetGuardedCalls());

                // Toggle both Off -> On twice
                for (var cycle = 0; cycle < 2; cycle++)
                {
                    manager.SetEnabled(fresh, false);
                    manager.SetEnabled(guarded, false);
                    ShimEventDispatcher.RaiseGameStart();

                    manager.SetEnabled(fresh, true);
                    manager.SetEnabled(guarded, true);
                }

                // After re-enabling, each must fire exactly ONCE per event (no duplicate zombie handlers).
                ShimEventDispatcher.RaiseGameStart();
                Assert.Equal(2, GetFreshCalls());
                Assert.Equal(2, (int)fresh.Instance.GetType().GetField("PermanentCalls").GetValue(null));
                Assert.Equal(2, GetGuardedCalls());
            }
            finally
            {
                manager.Shutdown();
            }
        }

        [Fact]
        public void HostManager_DiscoversNestedPublicPlugin()
        {
            var pluginsDir = Path.Combine(_tempRoot, "plugins-nested");
            var cacheDir = Path.Combine(_tempRoot, "cache-nested");
            Directory.CreateDirectory(pluginsDir);

            // Nested public IPlugin
            var nestedDll = Path.Combine(pluginsDir, "NestedPlugin.dll");
            CompilePluginSource(nestedDll, @"
using System;
using System.Windows.Controls;
using Hearthstone_Deck_Tracker.Plugins;

namespace NestedNs
{
    public static class OuterHost
    {
        public sealed class InnerPlugin : IPlugin
        {
            public string Name { get { return ""NestedInner""; } }
            public string Description { get { return """"; } }
            public string ButtonText { get { return ""Settings""; } }
            public string Author { get { return ""Test""; } }
            public Version Version { get { return new Version(1, 0); } }
            public MenuItem MenuItem { get { return null; } }
            public void OnLoad() { }
            public void OnUnload() { }
            public void OnButtonPress() { }
            public void OnUpdate() { }
        }
    }
}");

            var config = new PluginConfigStore(Path.Combine(_tempRoot, "cfg-nested.json"), Path.Combine(_tempRoot, "none.xml"));
            var rewriter = new PluginAssemblyRewriter(cacheDir);
            var manager = new PluginHostManager(_tempRoot, new HdtEventBridge(), pluginsDir, Path.Combine(_tempRoot, "portable-nested"), config, rewriter);
            try
            {
                Assert.Equal(1, manager.DiscoverAndLoadAll());
                var plugin = Assert.Single(manager.GetPluginsSnapshot());
                Assert.Equal("NestedNs.OuterHost+InnerPlugin", plugin.PluginTypeName);
                Assert.Equal("NestedInner", plugin.Name);
                Assert.True(plugin.IsLoaded);
            }
            finally
            {
                manager.Shutdown();
            }
        }

        [Fact]
        public void HostManager_DiscoversPluginsInheritingIPluginFromBaseClass()
        {
            var pluginsDir = Path.Combine(_tempRoot, "plugins-inherited");
            var cacheDir = Path.Combine(_tempRoot, "cache-inherited");
            Directory.CreateDirectory(pluginsDir);

            var inheritedDll = Path.Combine(pluginsDir, "InheritedPlugin.dll");
            CompilePluginSource(inheritedDll, @"
using System;
using System.Windows.Controls;
using Hearthstone_Deck_Tracker.Plugins;

namespace InheritTest
{
    public abstract class BasePlugin : IPlugin
    {
        public abstract string Name { get; }
        public string Description { get { return ""Base""; } }
        public string ButtonText { get { return ""Settings""; } }
        public string Author { get { return ""Test""; } }
        public Version Version { get { return new Version(1, 0); } }
        public MenuItem MenuItem { get { return null; } }
        public virtual void OnLoad() { }
        public virtual void OnUnload() { }
        public virtual void OnButtonPress() { }
        public virtual void OnUpdate() { }
    }

    public sealed class ConcreteDerivedPlugin : BasePlugin
    {
        public override string Name { get { return ""ConcreteDerived""; } }
    }
}");

            var rewriter = new PluginAssemblyRewriter(cacheDir);
            var inspection = rewriter.Inspect(inheritedDll);
            Assert.True(inspection.ContainsIPlugin);
            Assert.Equal(new[] { "InheritTest.ConcreteDerivedPlugin" }, inspection.PluginTypeNames);

            var config = new PluginConfigStore(Path.Combine(_tempRoot, "cfg2.json"), Path.Combine(_tempRoot, "none2.xml"));
            var manager = new PluginHostManager(_tempRoot, new HdtEventBridge(), pluginsDir, Path.Combine(_tempRoot, "portable2"), config, rewriter);
            try
            {
                Assert.Equal(1, manager.DiscoverAndLoadAll());
                var plugin = Assert.Single(manager.GetPluginsSnapshot());
                Assert.Equal("ConcreteDerived", plugin.Name);
                Assert.True(plugin.IsLoaded);
            }
            finally
            {
                manager.Shutdown();
            }
        }

        private static void CompilePluginSource(string outputDll, string csharpSource)
        {
            using (var provider = new CSharpCodeProvider())
            {
                var parameters = new CompilerParameters
                {
                    GenerateExecutable = false,
                    OutputAssembly = outputDll
                };
                parameters.ReferencedAssemblies.Add("System.dll");
                parameters.ReferencedAssemblies.Add("System.Core.dll");
                parameters.ReferencedAssemblies.Add("System.Xaml.dll");
                parameters.ReferencedAssemblies.Add(typeof(System.Windows.DependencyObject).Assembly.Location);
                parameters.ReferencedAssemblies.Add(typeof(System.Windows.UIElement).Assembly.Location);
                parameters.ReferencedAssemblies.Add(typeof(System.Windows.Controls.MenuItem).Assembly.Location);
                parameters.ReferencedAssemblies.Add(typeof(IPlugin).Assembly.Location);

                var results = provider.CompileAssemblyFromSource(parameters, csharpSource);
                if (results.Errors.HasErrors)
                {
                    var errors = string.Join(Environment.NewLine, results.Errors.Cast<CompilerError>().Select(e => e.ToString()));
                    throw new InvalidOperationException("Failed to compile synthetic plugin:" + Environment.NewLine + errors);
                }
            }
        }
    }
}
