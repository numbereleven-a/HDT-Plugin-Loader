using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using HdtPluginHost.Config;
using HdtPluginHost.Diagnostics;
using HdtPluginHost.Events;
using HdtPluginHost.Rewriting;
using Hearthstone_Deck_Tracker.API;
using Hearthstone_Deck_Tracker.Plugins;

namespace HdtPluginHost.Runtime
{
    public sealed class PluginHostManager
    {
        private const int UpdateIntervalMs = 100;
        private readonly object _sync = new object();
        private readonly List<PluginRecord> _plugins = new List<PluginRecord>();
        private readonly HashSet<string> _loadedPluginIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<Assembly, bool> _enabledAssemblies = new ConcurrentDictionary<Assembly, bool>();
        private readonly ConcurrentDictionary<Assembly, string> _assemblySourceDirs = new ConcurrentDictionary<Assembly, string>();
        private readonly HashSet<string> _companionSearchDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly string _loaderDir;
        private readonly string _primaryPluginsDir;
        private readonly string _portablePluginsDir;
        private readonly PluginConfigStore _configStore;
        private readonly PluginAssemblyRewriter _rewriter;
        private readonly HdtEventBridge _eventBridge;

        [ThreadStatic]
        private static HashSet<string> _resolvingCompanions;

        private DispatcherTimer _updateTimer;
        private bool _shuttingDown;

        public event Action PluginsChanged;

        public PluginHostManager(
            string loaderDir,
            HdtEventBridge eventBridge,
            string primaryPluginsDir = null,
            string portablePluginsDir = null,
            PluginConfigStore configStore = null,
            PluginAssemblyRewriter rewriter = null)
        {
            _loaderDir = loaderDir ?? AppDomain.CurrentDomain.BaseDirectory;
            _eventBridge = eventBridge ?? new HdtEventBridge();

            _primaryPluginsDir = string.IsNullOrWhiteSpace(primaryPluginsDir)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "HearthstoneDeckTracker",
                    "Plugins")
                : primaryPluginsDir;

            _portablePluginsDir = string.IsNullOrWhiteSpace(portablePluginsDir)
                ? Path.Combine(_loaderDir, "Plugins")
                : portablePluginsDir;

            _configStore = configStore ?? new PluginConfigStore();

            var searchDirs = new List<string> { _loaderDir, AppDomain.CurrentDomain.BaseDirectory };
            _rewriter = rewriter ?? new PluginAssemblyRewriter(searchDirectories: searchDirs);

            ShimRuntime.IsPluginAssemblyEnabled = IsAssemblyEnabled;
            ShimRuntime.IsSubscriberEnabled = IsSubscriberEnabled;
            ShimRuntime.ErrorLogger = (msg, ex) => HostLogger.Error(msg, ex);
            ShimRuntime.WarnLogger = msg => HostLogger.Warn(msg);

            AppDomain.CurrentDomain.AssemblyResolve += ResolvePluginCompanionAssembly;
        }

        public string LoaderDirectory => _loaderDir;
        public string PrimaryPluginsDirectory => _primaryPluginsDir;
        public string PortablePluginsDirectory => _portablePluginsDir;
        public EventBridgeStatus EventBridgeStatus => _eventBridge.Status;

        public IReadOnlyList<PluginRecord> GetPluginsSnapshot()
        {
            lock (_sync)
                return _plugins.ToList();
        }

        public void EnsurePrimaryPluginsDirectory()
        {
            try
            {
                Directory.CreateDirectory(_primaryPluginsDir);
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to create primary plugins directory: " + _primaryPluginsDir, ex);
            }
        }

        internal sealed class PreparedPlugin
        {
            public string Path;
            public List<string> TypeNames;
            public RewriteOutcome Rewrite;
            public string Error;
        }

        internal List<PreparedPlugin> PreparePlugins()
        {
            EnsurePrimaryPluginsDirectory();
            var prepared = new List<PreparedPlugin>();
            foreach (var path in CollectCandidateDlls())
            {
                var plugin = PreparePlugin(path);
                if (plugin != null)
                    prepared.Add(plugin);
            }
            return prepared;
        }

        public int DiscoverAndLoadAll()
        {
            var added = PreparePlugins().Sum(LoadPluginDll);
            ReportLoaded(added);
            return added;
        }

        // Called on the HDT dispatcher. Let input and rendering run between DLLs.
        internal async Task<bool> LoadAtStartupAsync(List<PreparedPlugin> plugins)
        {
            var added = 0;
            foreach (var plugin in plugins)
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                if (_shuttingDown)
                    return false;
                added += LoadPluginDll(plugin);
            }
            if (_shuttingDown)
                return false;
            ReportLoaded(added);
            return true;
        }

        private void ReportLoaded(int newlyAdded)
        {
            if (newlyAdded > 0)
            {
                HostLogger.Info("Loaded " + newlyAdded + " plugin(s).");
                RaisePluginsChanged();
            }
        }

        public void StartUpdateLoop(Dispatcher dispatcher)
        {
            if (dispatcher == null)
                return;

            dispatcher.Invoke(() =>
            {
                if (_updateTimer != null)
                    return;

                _updateTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(UpdateIntervalMs)
                };
                _updateTimer.Tick += OnUpdateTick;
                _updateTimer.Start();
                HostLogger.Info("Plugin OnUpdate loop started (" + UpdateIntervalMs + " ms).");
            });
        }

        public void SetEnabled(PluginRecord record, bool enabled)
        {
            if (record == null)
                return;

            record.IsEnabled = enabled;
            _configStore.SetEnabledState(record.PluginId, record.FileName, enabled, record.Name);

            if (record.Instance == null)
            {
                RaisePluginsChanged();
                return;
            }

            if (enabled)
            {
                LoadInstance(record);
            }
            else
            {
                UnloadInstance(record);
            }

            RaisePluginsChanged();
        }

        public void OpenPluginSettings(PluginRecord record)
        {
            if (record?.Instance == null)
                return;

            try
            {
                if (!record.IsLoaded && record.IsEnabled)
                    LoadInstance(record);

                if (!record.IsLoaded)
                    return;

                using (ShimRuntime.PushPluginScope(record.Instance.GetType(), record.Instance))
                {
                    record.Instance.OnButtonPress();
                }
            }
            catch (Exception ex)
            {
                record.LastError = "Settings error: " + ex.Message;
                HostLogger.Error("Plugin OnButtonPress failed for " + record.Name, ex);
                RaisePluginsChanged();
            }
        }

        public void Shutdown()
        {
            if (_shuttingDown)
                return;
            _shuttingDown = true;

            try
            {
                if (_updateTimer != null)
                {
                    _updateTimer.Stop();
                    _updateTimer.Tick -= OnUpdateTick;
                    _updateTimer = null;
                }
            }
            catch
            {
                // Ignore timer teardown errors.
            }

            foreach (var record in GetPluginsSnapshot())
            {
                if (record.IsLoaded)
                    UnloadInstance(record);
            }

            _eventBridge.Uninstall();
            AppDomain.CurrentDomain.AssemblyResolve -= ResolvePluginCompanionAssembly;
            HostLogger.Info("Plugin host shut down cleanly.");
        }

        private List<string> CollectCandidateDlls()
        {
            var results = new List<string>();
            var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var root in new[] { _primaryPluginsDir, _portablePluginsDir })
            {
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                    continue;

                var fullRoot = Path.GetFullPath(root);
                if (!seenDirs.Add(fullRoot))
                    continue;

                try
                {
                    var dlls = Directory.GetFiles(fullRoot, "*.dll", SearchOption.AllDirectories);
                    Array.Sort(dlls, StringComparer.OrdinalIgnoreCase);
                    results.AddRange(dlls);
                }
                catch (Exception ex)
                {
                    HostLogger.Error("Failed to scan plugin directory: " + fullRoot, ex);
                }
            }

            return results;
        }

        private PreparedPlugin PreparePlugin(string dllPath)
        {
            var inspection = _rewriter.Inspect(dllPath);
            if (!inspection.IsManagedAssembly || !inspection.ContainsIPlugin)
                return null;

            var fileName = Path.GetFileName(dllPath);
            lock (_sync)
            {
                if (inspection.PluginTypeNames.All(t => _loadedPluginIds.Contains(BuildPluginId(fileName, t))))
                    return null;
            }

            var plugin = new PreparedPlugin { Path = dllPath, TypeNames = inspection.PluginTypeNames };
            try
            {
                plugin.Rewrite = _rewriter.PrepareForLoad(dllPath, inspection);
                if (plugin.Rewrite.WasRewritten)
                {
                    HostLogger.Info(string.Format(
                        "Prepared plugin '{0}' (rewritten=True, cache={1}, redirected={2}).",
                        fileName, plugin.Rewrite.FromCache, string.Join(", ", plugin.Rewrite.RedirectedTypes)));
                }
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to rewrite plugin assembly: " + dllPath, ex);
                plugin.Error = "Rewrite failed: " + ex.Message;
            }
            return plugin;
        }

        private int LoadPluginDll(PreparedPlugin plugin)
        {
            var dllPath = plugin.Path;
            var fileName = Path.GetFileName(dllPath);
            // Separate plugin directories can contain copies of the same DLL.
            lock (_sync)
            {
                if (plugin.TypeNames.All(t => _loadedPluginIds.Contains(BuildPluginId(fileName, t))))
                    return 0;
            }

            if (plugin.Error != null)
            {
                RegisterFailedPlugin(dllPath, plugin.TypeNames[0], plugin.Error);
                return 1;
            }

            var sourceDir = Path.GetDirectoryName(dllPath);
            if (!string.IsNullOrEmpty(sourceDir))
            {
                lock (_companionSearchDirs)
                    _companionSearchDirs.Add(sourceDir);
            }

            var rewrite = plugin.Rewrite;
            Assembly loadedAssembly;
            try
            {
                loadedAssembly = Assembly.LoadFrom(rewrite.LoadPath);
                if (!string.IsNullOrEmpty(sourceDir))
                    _assemblySourceDirs[loadedAssembly] = sourceDir;
                // Keep newly loaded assembly gated until enabled plugins inside it finish loading.
                _enabledAssemblies.TryAdd(loadedAssembly, false);
            }
            catch (Exception ex)
            {
                HostLogger.Error("Failed to load plugin assembly: " + rewrite.LoadPath, ex);
                RegisterFailedPlugin(dllPath, plugin.TypeNames[0], "Load failed: " + ex.Message);
                return 1;
            }

            var added = 0;
            foreach (var typeName in plugin.TypeNames)
            {
                var pluginId = BuildPluginId(fileName, typeName);
                lock (_sync)
                {
                    if (_loadedPluginIds.Contains(pluginId))
                        continue;
                }

                var record = new PluginRecord
                {
                    PluginId = pluginId,
                    SourcePath = dllPath,
                    LoadedPath = rewrite.LoadPath,
                    PluginTypeName = typeName,
                    Assembly = loadedAssembly,
                    WasRewritten = rewrite.WasRewritten,
                    Name = Path.GetFileNameWithoutExtension(dllPath)
                };

                try
                {
                    var type = loadedAssembly.GetType(typeName, throwOnError: true);
                    if (!typeof(IPlugin).IsAssignableFrom(type))
                    {
                        record.LastError = "Type does not implement compatible IPlugin.";
                        HostLogger.Warn("Plugin type '" + typeName + "' in " + fileName + " does not implement IPlugin.");
                    }
                    else
                    {
                        using (ShimRuntime.PushPluginScope(type, null))
                        {
                            var instance = Activator.CreateInstance(type) as IPlugin;
                            record.Instance = instance;
                            record.RefreshMetadataFromInstance();
                        }
                    }
                }
                catch (Exception ex)
                {
                    var unwrapped = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                    record.LastError = "Init failed: " + unwrapped.Message;
                    HostLogger.Error("Failed to instantiate plugin '" + typeName + "' from " + fileName, unwrapped);
                }

                record.IsEnabled = _configStore.ResolveEnabledState(pluginId, fileName, record.Name);

                lock (_sync)
                {
                    _loadedPluginIds.Add(pluginId);
                    _plugins.Add(record);
                }

                if (record.IsEnabled && record.Instance != null)
                {
                    LoadInstance(record);
                }
                else
                {
                    UpdateAssemblyEnabledFlag(record.Assembly);
                }

                added++;
            }

            return added;
        }

        private void RegisterFailedPlugin(string dllPath, string typeName, string error)
        {
            var fileName = Path.GetFileName(dllPath);
            var pluginId = BuildPluginId(fileName, typeName);

            lock (_sync)
            {
                if (_loadedPluginIds.Contains(pluginId))
                    return;

                _loadedPluginIds.Add(pluginId);
                _plugins.Add(new PluginRecord
                {
                    PluginId = pluginId,
                    SourcePath = dllPath,
                    PluginTypeName = typeName,
                    Name = Path.GetFileNameWithoutExtension(dllPath),
                    IsEnabled = false,
                    IsLoaded = false,
                    LastError = error
                });
            }
        }

        private void LoadInstance(PluginRecord record)
        {
            if (record?.Instance == null || record.IsLoaded)
                return;

            try
            {
                record.LastError = string.Empty;
                record.LoadGeneration++;
                record.IsLoaded = true;
                UpdateAssemblyEnabledFlag(record.Assembly, forceEnabled: true);
                using (ShimRuntime.PushPluginScope(record.Instance.GetType(), record.Instance, record.LoadGeneration))
                {
                    record.Instance.OnLoad();
                }
                record.RefreshMetadataFromInstance();
                record.SafeGetMenuItem();
                HostLogger.Info(string.Format("Plugin loaded: {0} v{1} ({2})", record.Name, record.DisplayVersion, record.FileName));
            }
            catch (Exception ex)
            {
                record.IsLoaded = false;
                record.LastError = "OnLoad failed: " + ex.Message;
                UpdateAssemblyEnabledFlag(record.Assembly);
                HostLogger.Error("Plugin OnLoad failed for " + record.Name, ex);
            }
        }

        private void UnloadInstance(PluginRecord record)
        {
            if (record?.Instance == null || !record.IsLoaded)
            {
                UpdateAssemblyEnabledFlag(record?.Assembly);
                return;
            }

            try
            {
                record.Instance.OnUnload();
                HostLogger.Info("Plugin unloaded: " + record.Name);
            }
            catch (Exception ex)
            {
                record.LastError = "OnUnload failed: " + ex.Message;
                HostLogger.Error("Plugin OnUnload failed for " + record.Name, ex);
            }
            finally
            {
                record.IsLoaded = false;
                UpdateAssemblyEnabledFlag(record.Assembly);
            }
        }

        private void OnUpdateTick(object sender, EventArgs e)
        {
            if (_shuttingDown)
                return;

            var snapshot = GetPluginsSnapshot();
            for (var i = 0; i < snapshot.Count; i++)
            {
                var record = snapshot[i];
                if (!record.IsEnabled || !record.IsLoaded || record.Instance == null)
                    continue;

                try
                {
                    using (ShimRuntime.PushPluginScope(record.Instance.GetType(), record.Instance))
                    {
                        record.Instance.OnUpdate();
                    }
                }
                catch (Exception ex)
                {
                    record.LastError = "OnUpdate: " + ex.Message;
                    HostLogger.ErrorThrottled("update_" + record.PluginId, "Plugin OnUpdate failed for " + record.Name, ex, 30);
                }
            }
        }

        private bool IsSubscriberEnabled(PluginSubscriberOwner owner)
        {
            if (owner == null)
                return true;

            lock (_sync)
            {
                // 1. Exact plugin instance match (distinguishes multiple plugins inside the same DLL)
                if (owner.PluginInstance != null)
                {
                    for (var i = 0; i < _plugins.Count; i++)
                    {
                        var p = _plugins[i];
                        if (ReferenceEquals(p.Instance, owner.PluginInstance))
                            return p.IsEnabled && p.IsLoaded;
                    }
                }

                // 2. Concrete plugin type match (handles static methods/bridges declared on a plugin type)
                if (owner.OwnerType != null)
                {
                    var matchedAnyType = false;
                    for (var i = 0; i < _plugins.Count; i++)
                    {
                        var p = _plugins[i];
                        var instType = p.Instance?.GetType();
                        if (instType != null && (instType == owner.OwnerType || string.Equals(p.PluginTypeName, owner.OwnerType.FullName, StringComparison.Ordinal)))
                        {
                            matchedAnyType = true;
                            if (p.IsEnabled && p.IsLoaded)
                                return true;
                        }
                    }

                    if (matchedAnyType)
                        return false;
                }
            }

            // 3. Fallback to assembly-level enabled state for shared helpers outside plugin scope
            return IsAssemblyEnabled(owner.Assembly);
        }

        private bool IsAssemblyEnabled(Assembly assembly)
        {
            if (assembly == null)
                return true;

            if (_enabledAssemblies.TryGetValue(assembly, out var enabled))
                return enabled;

            return true;
        }

        private void UpdateAssemblyEnabledFlag(Assembly assembly, bool? forceEnabled = null)
        {
            if (assembly == null)
                return;

            if (forceEnabled.HasValue)
            {
                _enabledAssemblies[assembly] = forceEnabled.Value;
                return;
            }

            lock (_sync)
            {
                var anyActive = _plugins.Any(p => ReferenceEquals(p.Assembly, assembly) && p.IsEnabled && p.IsLoaded);
                _enabledAssemblies[assembly] = anyActive;
            }
        }

        private Assembly ResolvePluginCompanionAssembly(object sender, ResolveEventArgs args)
        {
            string simpleName = null;
            HashSet<string> inProgress = null;
            var added = false;

            try
            {
                simpleName = new AssemblyName(args.Name).Name;
                if (string.IsNullOrEmpty(simpleName))
                    return null;

                if (string.Equals(simpleName, "HearthstoneDeckTracker", StringComparison.OrdinalIgnoreCase))
                    return null;

                if (string.Equals(simpleName, typeof(IPlugin).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase))
                    return typeof(IPlugin).Assembly;

                inProgress = _resolvingCompanions;
                if (inProgress == null)
                    _resolvingCompanions = inProgress = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                added = inProgress.Add(simpleName);
                if (!added)
                    return null;

                var dirs = BuildOrderedCompanionSearchDirs(args.RequestingAssembly);
                for (var i = 0; i < dirs.Count; i++)
                {
                    var candidate = Path.Combine(dirs[i], simpleName + ".dll");
                    if (!File.Exists(candidate))
                        continue;

                    try
                    {
                        var outcome = _rewriter.PrepareForLoad(candidate);
                        var resolved = Assembly.LoadFrom(outcome.LoadPath);
                        _assemblySourceDirs[resolved] = dirs[i];
                        return resolved;
                    }
                    catch (BadImageFormatException)
                    {
                        // Skip non-managed/incompatible DLLs and keep probing remaining directories.
                    }
                }
            }
            catch (Exception ex)
            {
                HostLogger.ErrorThrottled("resolve_" + args.Name, "Companion assembly resolve failed for " + args.Name, ex, 30);
            }
            finally
            {
                if (added && inProgress != null && simpleName != null)
                    inProgress.Remove(simpleName);
            }

            return null;
        }

        private List<string> BuildOrderedCompanionSearchDirs(Assembly requestingAssembly)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (requestingAssembly != null
                && _assemblySourceDirs.TryGetValue(requestingAssembly, out var preferredDir)
                && !string.IsNullOrEmpty(preferredDir)
                && seen.Add(preferredDir))
            {
                result.Add(preferredDir);
            }

            lock (_companionSearchDirs)
            {
                foreach (var dir in _companionSearchDirs)
                {
                    if (seen.Add(dir))
                        result.Add(dir);
                }
            }

            return result;
        }

        private void RaisePluginsChanged()
        {
            try
            {
                PluginsChanged?.Invoke();
            }
            catch (Exception ex)
            {
                HostLogger.Error("PluginsChanged subscriber failed.", ex);
            }
        }

        public static string BuildPluginId(string fileName, string typeName)
        {
            return (fileName ?? string.Empty).Trim() + "|" + (typeName ?? string.Empty).Trim();
        }
    }
}
