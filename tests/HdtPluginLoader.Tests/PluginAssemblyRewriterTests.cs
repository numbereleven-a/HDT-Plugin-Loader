using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HdtPluginHost.Rewriting;
using Hearthstone_Deck_Tracker.Plugins;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Xunit;
using MethodAttributes = Mono.Cecil.MethodAttributes;
using TypeAttributes = Mono.Cecil.TypeAttributes;

namespace HdtPluginLoader.Tests
{
    public sealed class PluginAssemblyRewriterTests : IDisposable
    {
        private readonly string _tempRoot;

        public PluginAssemblyRewriterTests()
        {
            _tempRoot = Path.Combine(Path.GetTempPath(), "HdtPluginLoaderTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempRoot);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempRoot))
                    Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Ignore temp cleanup locks on loaded assemblies.
            }
        }

        [Fact]
        public void Rewriter_RedirectsRemovedApiTypesAndPreservesRealHdtTypes()
        {
            var pluginDll = Path.Combine(_tempRoot, "SyntheticPlugin.dll");
            var cacheDir = Path.Combine(_tempRoot, "cache");
            CreateSyntheticLegacyPlugin(pluginDll);

            var rewriter = new PluginAssemblyRewriter(cacheDir);
            var inspection = rewriter.Inspect(pluginDll);

            Assert.True(inspection.IsManagedAssembly);
            Assert.True(inspection.ContainsIPlugin);
            Assert.True(inspection.RequiresRewrite);
            Assert.Contains("Hearthstone_Deck_Tracker.Plugins.IPlugin", inspection.RedirectedTypes);
            Assert.Contains("Hearthstone_Deck_Tracker.API.Core", inspection.RedirectedTypes);
            Assert.Contains("Hearthstone_Deck_Tracker.API.GameEvents", inspection.RedirectedTypes);
            Assert.Contains("Hearthstone_Deck_Tracker.API.PredamageInfo", inspection.RedirectedTypes);

            var first = rewriter.PrepareForLoad(pluginDll);
            Assert.True(first.WasRewritten);
            Assert.False(first.FromCache);
            Assert.True(File.Exists(first.LoadPath));

            // Second call must hit cache.
            var second = rewriter.PrepareForLoad(pluginDll, inspection);
            Assert.Equal(inspection.RedirectedTypes, second.RedirectedTypes);
            Assert.True(second.WasRewritten);
            Assert.True(second.FromCache);
            Assert.Equal(first.LoadPath, second.LoadPath);

            // Verify rewritten metadata: removed API types point to HdtPluginApiShim, GameV2 stays on HearthstoneDeckTracker.
            using (var rewrittenAsm = AssemblyDefinition.ReadAssembly(first.LoadPath))
            {
                var typeRefs = rewrittenAsm.MainModule.GetTypeReferences().ToList();
                var ipluginRef = typeRefs.Single(r => r.FullName == "Hearthstone_Deck_Tracker.Plugins.IPlugin");
                var apiCoreRef = typeRefs.Single(r => r.FullName == "Hearthstone_Deck_Tracker.API.Core");
                var gameEventsRef = typeRefs.Single(r => r.FullName == "Hearthstone_Deck_Tracker.API.GameEvents");
                var gameV2Ref = typeRefs.Single(r => r.FullName == "Hearthstone_Deck_Tracker.Hearthstone.GameV2");

                Assert.Equal("HdtPluginApiShim", ((AssemblyNameReference)ipluginRef.Scope).Name);
                Assert.Equal("HdtPluginApiShim", ((AssemblyNameReference)apiCoreRef.Scope).Name);
                Assert.Equal("HdtPluginApiShim", ((AssemblyNameReference)gameEventsRef.Scope).Name);
                Assert.Equal("HearthstoneDeckTracker", ((AssemblyNameReference)gameV2Ref.Scope).Name);
            }

            // Rewritten assembly must load into CLR, satisfy shim IPlugin, and be instantiable.
            var loaded = Assembly.Load(File.ReadAllBytes(first.LoadPath));
            var pluginType = loaded.GetType("Synthetic.LegacyTestPlugin", throwOnError: true);
            Assert.True(typeof(IPlugin).IsAssignableFrom(pluginType));
            var instance = (IPlugin)Activator.CreateInstance(pluginType);
            Assert.Equal("Synthetic", instance.Name);
            instance.OnLoad();
            instance.OnUpdate();
            instance.OnUnload();
        }

        [Fact]
        public void Rewriter_IsolatesUnrewrittenAssemblyWhenLocalCompanionRequiresRewrite()
        {
            var pluginDir = Path.Combine(_tempRoot, "companion-case");
            var cacheDir = Path.Combine(_tempRoot, "cache-companion");
            Directory.CreateDirectory(pluginDir);

            var companionDll = Path.Combine(pluginDir, "CompanionBase.dll");
            CreateSyntheticLegacyPlugin(companionDll);

            var wrapperDll = Path.Combine(pluginDir, "WrapperPlugin.dll");
            var wrapperName = new AssemblyNameDefinition("WrapperPlugin", new Version(1, 0, 0, 0));
            using (var asm = AssemblyDefinition.CreateAssembly(wrapperName, "WrapperPlugin.dll", ModuleKind.Dll))
            {
                var mod = asm.MainModule;
                var compRef = new AssemblyNameReference("CompanionBase", new Version(1, 0, 0, 0));
                mod.AssemblyReferences.Add(compRef);
                var baseRef = new TypeReference("Synthetic", "LegacyTestPlugin", mod, compRef);
                var derived = new TypeDefinition("Wrapper", "Derived", TypeAttributes.Public | TypeAttributes.Class, baseRef);
                mod.Types.Add(derived);
                asm.Write(wrapperDll);
            }

            var rewriter = new PluginAssemblyRewriter(cacheDir);
            var outcome = rewriter.PrepareForLoad(wrapperDll);

            Assert.False(outcome.WasRewritten);
            Assert.NotEqual(wrapperDll, outcome.LoadPath);
            Assert.StartsWith(cacheDir, outcome.LoadPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(outcome.LoadPath));
        }

        [Fact]
        public void Rewriter_HandlesNonManagedDllGracefully()
        {
            var fakeNative = Path.Combine(_tempRoot, "native.dll");
            File.WriteAllBytes(fakeNative, new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x01, 0x02, 0x03 });

            var rewriter = new PluginAssemblyRewriter(Path.Combine(_tempRoot, "cache"));
            var inspection = rewriter.Inspect(fakeNative);

            Assert.False(inspection.IsManagedAssembly);
            Assert.False(inspection.ContainsIPlugin);
        }

        [Fact]
        public void Rewriter_RewritesOptionalRealPluginDirectoryWhenEnvVarIsSet()
        {
            var dir = Environment.GetEnvironmentVariable("HDT_TEST_PLUGINS_DIR");
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                return;

            var dlls = Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories);
            Assert.NotEmpty(dlls);

            var cacheDir = Path.Combine(_tempRoot, "real-cache");
            var rewriter = new PluginAssemblyRewriter(cacheDir);
            var rewrittenCount = 0;

            foreach (var dll in dlls)
            {
                var inspection = rewriter.Inspect(dll);
                if (!inspection.ContainsIPlugin)
                    continue;

                var outcome = rewriter.PrepareForLoad(dll);
                Assert.True(outcome.WasRewritten, "Expected plugin to require API rewrite: " + Path.GetFileName(dll));
                Assert.True(File.Exists(outcome.LoadPath));

                using (var rewrittenAsm = AssemblyDefinition.ReadAssembly(outcome.LoadPath))
                {
                    var remainingBrokenRefs = rewrittenAsm.MainModule.GetTypeReferences()
                        .Where(tr => tr.Scope is AssemblyNameReference anr
                            && anr.Name.Equals("HearthstoneDeckTracker", StringComparison.OrdinalIgnoreCase)
                            && PluginAssemblyRewriter.RemovedApiTypes.Contains(tr.FullName))
                        .Select(tr => tr.FullName)
                        .ToList();

                    Assert.Empty(remainingBrokenRefs);
                }

                rewrittenCount++;
            }

            Assert.True(rewrittenCount > 0, "Expected at least one IPlugin assembly in HDT_TEST_PLUGINS_DIR.");
        }

        private static void CreateSyntheticLegacyPlugin(string outputPath)
        {
            var asmName = new AssemblyNameDefinition("SyntheticPlugin", new Version(1, 0, 0, 0));
            using (var asm = AssemblyDefinition.CreateAssembly(asmName, "SyntheticPlugin.dll", ModuleKind.Dll))
            {
                var mod = asm.MainModule;
                var hdtRef = new AssemblyNameReference("HearthstoneDeckTracker", new Version(1, 50, 0, 0));
                mod.AssemblyReferences.Add(hdtRef);

                var ipluginRef = new TypeReference("Hearthstone_Deck_Tracker.Plugins", "IPlugin", mod, hdtRef);
                var apiCoreRef = new TypeReference("Hearthstone_Deck_Tracker.API", "Core", mod, hdtRef);
                var gameEventsRef = new TypeReference("Hearthstone_Deck_Tracker.API", "GameEvents", mod, hdtRef);
                var predamageRef = new TypeReference("Hearthstone_Deck_Tracker.API", "PredamageInfo", mod, hdtRef);
                var gameV2Ref = new TypeReference("Hearthstone_Deck_Tracker.Hearthstone", "GameV2", mod, hdtRef);

                var pluginType = new TypeDefinition(
                    "Synthetic",
                    "LegacyTestPlugin",
                    TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.Sealed,
                    mod.TypeSystem.Object);
                pluginType.Interfaces.Add(new InterfaceImplementation(ipluginRef));

                // Reference additional types via fields so metadata TypeRef table contains them all.
                pluginType.Fields.Add(new FieldDefinition("_apiCore", Mono.Cecil.FieldAttributes.Private, apiCoreRef));
                pluginType.Fields.Add(new FieldDefinition("_events", Mono.Cecil.FieldAttributes.Private, gameEventsRef));
                pluginType.Fields.Add(new FieldDefinition("_predamage", Mono.Cecil.FieldAttributes.Private, predamageRef));
                pluginType.Fields.Add(new FieldDefinition("_game", Mono.Cecil.FieldAttributes.Private, gameV2Ref));

                var ctor = new MethodDefinition(
                    ".ctor",
                    MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
                    mod.TypeSystem.Void);
                var objCtor = mod.ImportReference(typeof(object).GetConstructor(Type.EmptyTypes));
                var il = ctor.Body.GetILProcessor();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Call, objCtor);
                il.Emit(OpCodes.Ret);
                pluginType.Methods.Add(ctor);

                // Emit IPlugin implementation members so CLR loads and instantiates the rewritten type cleanly.
                var implAttrs = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot;
                AddStringGetter(pluginType, mod, "get_Name", "Synthetic", implAttrs);
                AddStringGetter(pluginType, mod, "get_Description", "Synthetic test plugin", implAttrs);
                AddStringGetter(pluginType, mod, "get_ButtonText", "Settings", implAttrs);
                AddStringGetter(pluginType, mod, "get_Author", "Test", implAttrs);
                AddNullGetter(pluginType, mod, "get_Version", mod.ImportReference(typeof(Version)), implAttrs);
                AddNullGetter(pluginType, mod, "get_MenuItem", mod.ImportReference(typeof(System.Windows.Controls.MenuItem)), implAttrs);
                AddVoidMethod(pluginType, mod, "OnLoad", implAttrs);
                AddVoidMethod(pluginType, mod, "OnUnload", implAttrs);
                AddVoidMethod(pluginType, mod, "OnButtonPress", implAttrs);
                AddVoidMethod(pluginType, mod, "OnUpdate", implAttrs);

                mod.Types.Add(pluginType);
                asm.Write(outputPath);
            }
        }

        private static void AddStringGetter(TypeDefinition owner, ModuleDefinition mod, string name, string value, MethodAttributes attrs)
        {
            var m = new MethodDefinition(name, attrs | MethodAttributes.SpecialName, mod.TypeSystem.String);
            var il = m.Body.GetILProcessor();
            il.Emit(OpCodes.Ldstr, value);
            il.Emit(OpCodes.Ret);
            owner.Methods.Add(m);
        }

        private static void AddNullGetter(TypeDefinition owner, ModuleDefinition mod, string name, TypeReference returnType, MethodAttributes attrs)
        {
            var m = new MethodDefinition(name, attrs | MethodAttributes.SpecialName, returnType);
            var il = m.Body.GetILProcessor();
            il.Emit(OpCodes.Ldnull);
            il.Emit(OpCodes.Ret);
            owner.Methods.Add(m);
        }

        private static void AddVoidMethod(TypeDefinition owner, ModuleDefinition mod, string name, MethodAttributes attrs)
        {
            var m = new MethodDefinition(name, attrs, mod.TypeSystem.Void);
            m.Body.GetILProcessor().Emit(OpCodes.Ret);
            owner.Methods.Add(m);
        }
    }
}
