using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Hearthstone_Deck_Tracker.Plugins;
using Mono.Cecil;

namespace HdtPluginHost.Rewriting
{
    public sealed class AssemblyInspectionResult
    {
        public bool IsManagedAssembly { get; set; }
        public bool ContainsIPlugin { get; set; }
        public bool RequiresRewrite { get; set; }
        public List<string> RedirectedTypes { get; } = new List<string>();
        public List<string> PluginTypeNames { get; } = new List<string>();
        public string AssemblyName { get; set; } = string.Empty;
        public string Error { get; set; } = string.Empty;
    }

    public sealed class RewriteOutcome
    {
        public string SourcePath { get; set; } = string.Empty;
        public string LoadPath { get; set; } = string.Empty;
        public bool WasRewritten { get; set; }
        public bool FromCache { get; set; }
        public List<string> RedirectedTypes { get; } = new List<string>();
    }

    public sealed class PluginAssemblyRewriter
    {
        public const string RewriterVersion = "v1";
        private const string HdtAssemblyName = "HearthstoneDeckTracker";
        private const string IPluginFullName = "Hearthstone_Deck_Tracker.Plugins.IPlugin";

        public static readonly HashSet<string> RemovedApiTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "Hearthstone_Deck_Tracker.Plugins.IPlugin",
            "Hearthstone_Deck_Tracker.API.Core",
            "Hearthstone_Deck_Tracker.API.GameEvents",
            "Hearthstone_Deck_Tracker.API.PredamageInfo",
            "Hearthstone_Deck_Tracker.API.AttackInfo",
            "Hearthstone_Deck_Tracker.API.ActionList",
            "Hearthstone_Deck_Tracker.API.ActionList`1",
            "Hearthstone_Deck_Tracker.API.DeckManagerEvents",
            "Hearthstone_Deck_Tracker.API.LogEvents"
        };

        private readonly string _cacheRoot;
        private readonly string[] _searchDirectories;
        private readonly AssemblyName _shimAssemblyName;

        public PluginAssemblyRewriter(string cacheRoot = null, IEnumerable<string> searchDirectories = null, AssemblyName shimAssemblyName = null)
        {
            _cacheRoot = string.IsNullOrWhiteSpace(cacheRoot)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "HDT-Plugin-Loader",
                    "cache")
                : cacheRoot;

            _searchDirectories = (searchDirectories ?? Array.Empty<string>())
                .Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            _shimAssemblyName = shimAssemblyName ?? typeof(IPlugin).Assembly.GetName();
        }

        public AssemblyInspectionResult Inspect(string dllPath)
        {
            var result = new AssemblyInspectionResult();
            if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
            {
                result.Error = "File does not exist.";
                return result;
            }

            try
            {
                using (var resolver = CreateResolver(Path.GetDirectoryName(dllPath)))
                using (var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var readerParams = new ReaderParameters
                    {
                        AssemblyResolver = resolver,
                        ReadingMode = ReadingMode.Deferred
                    };

                    using (var asm = AssemblyDefinition.ReadAssembly(fs, readerParams))
                    {
                        result.IsManagedAssembly = true;
                        result.AssemblyName = asm.Name?.Name ?? Path.GetFileNameWithoutExtension(dllPath);

                        var redirected = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var module in asm.Modules)
                        {
                            foreach (var tr in module.GetTypeReferences())
                            {
                                if (ShouldRedirect(tr))
                                    redirected.Add(tr.FullName);
                            }

                            foreach (var td in module.Types)
                                CollectPluginTypes(td, result.PluginTypeNames);
                        }

                        result.RedirectedTypes.AddRange(redirected.OrderBy(x => x, StringComparer.Ordinal));
                        result.RequiresRewrite = redirected.Count > 0;
                        result.ContainsIPlugin = result.PluginTypeNames.Count > 0;
                    }
                }
            }
            catch (BadImageFormatException)
            {
                result.IsManagedAssembly = false;
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }

            return result;
        }

        public RewriteOutcome PrepareForLoad(string dllPath) => PrepareForLoad(dllPath, null);

        internal RewriteOutcome PrepareForLoad(string dllPath, AssemblyInspectionResult inspection)
        {
            if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
                throw new FileNotFoundException("Plugin assembly not found.", dllPath);

            var outcome = new RewriteOutcome
            {
                SourcePath = dllPath,
                LoadPath = dllPath
            };

            var sourceBytes = File.ReadAllBytes(dllPath);
            var hashKey = ComputeCacheKey(sourceBytes);
            var fileName = Path.GetFileName(dllPath);
            var targetDir = Path.Combine(_cacheRoot, RewriterVersion, hashKey);
            var targetPath = Path.Combine(targetDir, fileName);

            // Inspect already found the redirected types. A matching cache key covers
            // the entire DLL and shim version. Unmodified wrappers still need dependency checks.
            if (inspection?.RequiresRewrite == true && File.Exists(targetPath))
            {
                outcome.LoadPath = targetPath;
                outcome.FromCache = true;
                outcome.WasRewritten = true;
                outcome.RedirectedTypes.AddRange(inspection.RedirectedTypes);
                return outcome;
            }

            using (var resolver = CreateResolver(Path.GetDirectoryName(dllPath)))
            using (var ms = new MemoryStream(sourceBytes, writable: false))
            {
                var readerParams = new ReaderParameters
                {
                    AssemblyResolver = resolver,
                    ReadingMode = ReadingMode.Immediate
                };

                using (var asm = AssemblyDefinition.ReadAssembly(ms, readerParams))
                {
                    var redirected = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var module in asm.Modules)
                    {
                        var refsToUpdate = module.GetTypeReferences()
                            .Where(ShouldRedirect)
                            .ToList();

                        if (refsToUpdate.Count == 0)
                            continue;

                        var shimRef = GetOrAddShimReference(module);
                        foreach (var tr in refsToUpdate)
                        {
                            tr.Scope = shimRef;
                            redirected.Add(tr.FullName);
                        }
                    }

                    if (redirected.Count == 0)
                    {
                        // If a sibling/companion DLL in the same directory references removed HDT APIs,
                        // isolate this assembly in the cache so CLR invokes AssemblyResolve for the companion
                        // instead of probing the unrewritten companion directly from sourceDir.
                        if (!HasLocalDependencyRequiringRewrite(asm, Path.GetDirectoryName(dllPath), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(dllPath) }))
                            return outcome;

                        outcome.LoadPath = targetPath;
                        if (File.Exists(targetPath))
                        {
                            outcome.FromCache = true;
                            return outcome;
                        }

                        WriteBytesAtomically(targetDir, targetPath, sourceBytes, out var fromCache);
                        outcome.FromCache = fromCache;
                        return outcome;
                    }

                    outcome.WasRewritten = true;
                    outcome.RedirectedTypes.AddRange(redirected.OrderBy(x => x, StringComparer.Ordinal));
                    outcome.LoadPath = targetPath;

                    if (File.Exists(targetPath))
                    {
                        outcome.FromCache = true;
                        return outcome;
                    }

                    // If the original plugin was strong-named, clear strong-name flags so modified IL loads cleanly.
                    if (asm.Name.HasPublicKey)
                    {
                        asm.Name.HasPublicKey = false;
                        asm.Name.PublicKey = Array.Empty<byte>();
                        asm.Name.Attributes &= ~AssemblyAttributes.PublicKey;
                    }

                    foreach (var module in asm.Modules)
                    {
                        if ((module.Attributes & ModuleAttributes.StrongNameSigned) != 0)
                            module.Attributes &= ~ModuleAttributes.StrongNameSigned;
                    }

                    Directory.CreateDirectory(targetDir);
                    var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        asm.Write(tempPath);
                        if (!File.Exists(targetPath))
                        {
                            File.Move(tempPath, targetPath);
                        }
                        else
                        {
                            File.Delete(tempPath);
                            outcome.FromCache = true;
                        }
                    }
                    catch
                    {
                        TryDelete(tempPath);
                        if (File.Exists(targetPath))
                        {
                            outcome.FromCache = true;
                            return outcome;
                        }
                        throw;
                    }
                }
            }

            return outcome;
        }

        private AssemblyNameReference GetOrAddShimReference(ModuleDefinition module)
        {
            var existing = module.AssemblyReferences.FirstOrDefault(r =>
                string.Equals(r.Name, _shimAssemblyName.Name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                return existing;

            var shimRef = new AssemblyNameReference(
                _shimAssemblyName.Name,
                _shimAssemblyName.Version ?? new Version(1, 0, 0, 0))
            {
                Culture = _shimAssemblyName.CultureName ?? string.Empty
            };

            var token = _shimAssemblyName.GetPublicKeyToken();
            if (token != null && token.Length > 0)
                shimRef.PublicKeyToken = token;

            module.AssemblyReferences.Add(shimRef);
            return shimRef;
        }

        private static bool ShouldRedirect(TypeReference typeRef)
        {
            if (typeRef == null || string.IsNullOrEmpty(typeRef.FullName))
                return false;

            if (!RemovedApiTypes.Contains(typeRef.FullName))
                return false;

            if (typeRef.Scope is AssemblyNameReference anr)
                return string.Equals(anr.Name, HdtAssemblyName, StringComparison.OrdinalIgnoreCase);

            return false;
        }

        private static void CollectPluginTypes(TypeDefinition type, List<string> pluginTypes)
        {
            if (type == null)
                return;

            if (!type.IsInterface && !type.IsAbstract && IsAccessiblePublic(type) && ImplementsIPlugin(type))
                pluginTypes.Add(type.FullName.Replace('/', '+'));

            if (type.HasNestedTypes)
            {
                foreach (var nested in type.NestedTypes)
                    CollectPluginTypes(nested, pluginTypes);
            }
        }

        private static bool IsAccessiblePublic(TypeDefinition type)
        {
            if (type == null)
                return false;

            if (!type.IsNested)
                return type.IsPublic;

            return type.IsNestedPublic && IsAccessiblePublic(type.DeclaringType);
        }

        private bool HasLocalDependencyRequiringRewrite(AssemblyDefinition asm, string sourceDir, HashSet<string> visited)
        {
            if (asm == null || string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
                return false;

            foreach (var module in asm.Modules)
            {
                foreach (var asmRef in module.AssemblyReferences)
                {
                    var name = asmRef?.Name;
                    if (string.IsNullOrEmpty(name)
                        || string.Equals(name, HdtAssemblyName, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, _shimAssemblyName.Name, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var candidate = Path.Combine(sourceDir, name + ".dll");
                    if (!File.Exists(candidate))
                        continue;

                    var fullCandidate = Path.GetFullPath(candidate);
                    if (!visited.Add(fullCandidate))
                        continue;

                    try
                    {
                        using (var resolver = CreateResolver(sourceDir))
                        using (var fs = new FileStream(fullCandidate, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            var readerParams = new ReaderParameters
                            {
                                AssemblyResolver = resolver,
                                ReadingMode = ReadingMode.Deferred
                            };
                            using (var depAsm = AssemblyDefinition.ReadAssembly(fs, readerParams))
                            {
                                foreach (var depMod in depAsm.Modules)
                                {
                                    if (depMod.GetTypeReferences().Any(ShouldRedirect))
                                        return true;
                                }

                                if (HasLocalDependencyRequiringRewrite(depAsm, sourceDir, visited))
                                    return true;
                            }
                        }
                    }
                    catch
                    {
                        // Ignore native/unreadable local DLLs.
                    }
                }
            }

            return false;
        }

        private static void WriteBytesAtomically(string targetDir, string targetPath, byte[] bytes, out bool fromCache)
        {
            fromCache = false;
            Directory.CreateDirectory(targetDir);
            var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tempPath, bytes);
                if (!File.Exists(targetPath))
                {
                    File.Move(tempPath, targetPath);
                }
                else
                {
                    File.Delete(tempPath);
                    fromCache = true;
                }
            }
            catch
            {
                TryDelete(tempPath);
                if (File.Exists(targetPath))
                {
                    fromCache = true;
                    return;
                }
                throw;
            }
        }

        private static bool ImplementsIPlugin(TypeDefinition type, HashSet<string> visited = null)
        {
            if (type == null)
                return false;

            if (visited == null)
                visited = new HashSet<string>(StringComparer.Ordinal);

            if (!visited.Add(type.FullName))
                return false;

            if (type.HasInterfaces)
            {
                foreach (var iface in type.Interfaces)
                {
                    var ifaceType = iface.InterfaceType;
                    if (ifaceType == null)
                        continue;

                    if (string.Equals(ifaceType.FullName, IPluginFullName, StringComparison.Ordinal))
                        return true;

                    var resolvedIface = TryResolveTypeDefinition(ifaceType);
                    if (resolvedIface != null && ImplementsIPlugin(resolvedIface, visited))
                        return true;
                }
            }

            if (type.BaseType != null
                && !string.Equals(type.BaseType.FullName, "System.Object", StringComparison.Ordinal))
            {
                var resolvedBase = TryResolveTypeDefinition(type.BaseType);
                if (resolvedBase != null && ImplementsIPlugin(resolvedBase, visited))
                    return true;
            }

            return false;
        }

        private static TypeDefinition TryResolveTypeDefinition(TypeReference typeRef)
        {
            if (typeRef == null)
                return null;

            if (typeRef is TypeDefinition td)
                return td;

            try
            {
                return typeRef.Resolve();
            }
            catch
            {
                return null;
            }
        }

        private DefaultAssemblyResolver CreateResolver(string primaryDirectory)
        {
            var resolver = new DefaultAssemblyResolver();
            if (!string.IsNullOrWhiteSpace(primaryDirectory) && Directory.Exists(primaryDirectory))
                resolver.AddSearchDirectory(primaryDirectory);

            for (var i = 0; i < _searchDirectories.Length; i++)
                resolver.AddSearchDirectory(_searchDirectories[i]);

            return resolver;
        }

        private string ComputeCacheKey(byte[] sourceBytes)
        {
            using (var sha = SHA256.Create())
            {
                var header = Encoding.UTF8.GetBytes(
                    RewriterVersion + "|" +
                    _shimAssemblyName.Name + "|" +
                    (_shimAssemblyName.Version?.ToString() ?? "0.0.0.0") + "|");
                sha.TransformBlock(header, 0, header.Length, null, 0);
                sha.TransformFinalBlock(sourceBytes, 0, sourceBytes.Length);
                var hash = sha.Hash;
                var sb = new StringBuilder(16);
                for (var i = 0; i < 8; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Ignore temp cleanup failure.
            }
        }
    }
}
