using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HdtPluginHost.Events;
using Hearthstone_Deck_Tracker.API;
using Hearthstone_Deck_Tracker.Enums;
using Hearthstone_Deck_Tracker.Enums.Hearthstone;
using Hearthstone_Deck_Tracker.Hearthstone;
using Hearthstone_Deck_Tracker.Hearthstone.Entities;
using Xunit;

namespace HdtPluginLoader.Tests
{
    [Collection(SharedRuntimeStateCollection.Name)]
    public sealed class HdtEventBridgeTests : IDisposable
    {
        private readonly HdtEventBridge _bridge = new HdtEventBridge();
        private readonly string _prevLogPath;
        private readonly string _tempLogPath;

        public HdtEventBridgeTests()
        {
            _prevLogPath = HdtPluginHost.Diagnostics.HostLogger.LogFilePath;
            _tempLogPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "HdtBridgeTest_" + Guid.NewGuid().ToString("N") + ".log");
            HdtPluginHost.Diagnostics.HostLogger.LogFilePath = _tempLogPath;
            ClearEvents();
        }

        public void Dispose()
        {
            _bridge.Uninstall();
            ClearEvents();
            HdtPluginHost.Diagnostics.HostLogger.LogFilePath = _prevLogPath;
            try { if (System.IO.File.Exists(_tempLogPath)) System.IO.File.Delete(_tempLogPath); } catch { }
        }

        private static void ClearEvents()
        {
            GameEvents.OnGameStart.Clear();
            GameEvents.OnGameEnd.Clear();
            GameEvents.OnInMenu.Clear();
            GameEvents.OnTurnStart.Clear();
            GameEvents.OnGameWon.Clear();
            GameEvents.OnGameLost.Clear();
            GameEvents.OnGameTied.Clear();
            GameEvents.OnEntityWillTakeDamage.Clear();
            GameEvents.OnModeChanged.Clear();
            DeckManagerEvents.OnDeckSelected.Clear();
            DeckManagerEvents.OnDeckCreated.Clear();
            DeckManagerEvents.OnDeckUpdated.Clear();
            DeckManagerEvents.OnDeckDeleted.Clear();
        }

        [Fact]
        public void EventBridge_PatchesAndDispatchesCoreAndDeckEventsWithGameStartDedup()
        {
            var fakeAsm = BuildFakeHdtAssembly(
                out var gehType,
                out var tcaType,
                out var gameV2Type,
                out var deckListType,
                out var deckManagerType,
                out var mainWindowType);

            var status = _bridge.Install(fakeAsm);
            Assert.Contains("OnGameStart", status.ActiveHookNames);
            Assert.Contains("OnGameEnd", status.ActiveHookNames);
            Assert.Contains("OnInMenu", status.ActiveHookNames);
            Assert.Contains("OnTurnStart", status.ActiveHookNames);
            Assert.Contains("OnGameWon", status.ActiveHookNames);
            Assert.Contains("OnGameLost", status.ActiveHookNames);
            Assert.Contains("OnGameTied", status.ActiveHookNames);
            Assert.Contains("OnEntityWillTakeDamage", status.ActiveHookNames);
            Assert.Contains("OnModeChanged", status.ActiveHookNames);
            Assert.Contains("OnDeckSelected", status.ActiveHookNames);
            Assert.Contains("OnDeckCreated", status.ActiveHookNames);
            Assert.Contains("OnDeckUpdated", status.ActiveHookNames);
            Assert.Contains("OnDeckDeleted", status.ActiveHookNames);

            var gameStartCount = 0;
            var gameEndCount = 0;
            var inMenuCount = 0;
            var winCount = 0;
            var lossCount = 0;
            var tiedCount = 0;
            ActivePlayer? lastTurn = null;
            PredamageInfo lastPredamage = null;
            var modeChanges = new List<Mode>();
            var selectedDecks = new List<Deck>();
            var createdDecks = new List<Deck>();
            var updatedDecks = new List<Deck>();
            var deletedDecks = new List<Deck>();

            GameEvents.OnGameStart.Add(() => gameStartCount++);
            GameEvents.OnGameEnd.Add(() => gameEndCount++);
            GameEvents.OnInMenu.Add(() => inMenuCount++);
            GameEvents.OnTurnStart.Add(p => lastTurn = p);
            GameEvents.OnGameWon.Add(() => winCount++);
            GameEvents.OnGameLost.Add(() => lossCount++);
            GameEvents.OnGameTied.Add(() => tiedCount++);
            GameEvents.OnEntityWillTakeDamage.Add(info => lastPredamage = info);
            GameEvents.OnModeChanged.Add(m => modeChanges.Add(m));
            DeckManagerEvents.OnDeckSelected.Add(d => selectedDecks.Add(d));
            DeckManagerEvents.OnDeckCreated.Add(d => createdDecks.Add(d));
            DeckManagerEvents.OnDeckUpdated.Add(d => updatedDecks.Add(d));
            DeckManagerEvents.OnDeckDeleted.Add(list => deletedDecks.AddRange(list));

            var game = Activator.CreateInstance(gameV2Type);
            var geh = Activator.CreateInstance(gehType, game);
            var tca = Activator.CreateInstance(tcaType);

            var statsProp = gameV2Type.GetProperty("CurrentGameStats");
            var entitiesProp = gameV2Type.GetProperty("Entities");
            var modeProp = gameV2Type.GetProperty("CurrentMode");

            // HandleGameStart dedup within 5 seconds: second immediate call must NOT emit a duplicate OnGameStart.
            var handleGameStart = gehType.GetMethod("HandleGameStart");
            handleGameStart.Invoke(geh, new object[] { DateTime.UtcNow });
            handleGameStart.Invoke(geh, new object[] { DateTime.UtcNow });
            Assert.Equal(1, gameStartCount);

            // Once >5s elapsed (simulated via _lastGameStart), a new accepted start emits OnGameStart again.
            gehType.GetField("_lastGameStart", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(geh, DateTime.Now.AddSeconds(-10));
            handleGameStart.Invoke(geh, new object[] { DateTime.UtcNow });
            Assert.Equal(2, gameStartCount);

            gehType.GetMethod("HandleInMenu").Invoke(geh, null);
            Assert.Equal(1, inMenuCount);

            // HandleWin/Loss/Tied/GameEnd should skip when CurrentGameStats == null
            gehType.GetMethod("HandleWin").Invoke(geh, null);
            gehType.GetMethod("HandleGameEnd").Invoke(geh, new object[] { true });
            Assert.Equal(0, winCount);
            Assert.Equal(0, gameEndCount);

            // With CurrentGameStats present, they fire cleanly
            statsProp.SetValue(game, new object());
            gehType.GetMethod("HandleWin").Invoke(geh, null);
            gehType.GetMethod("HandleLoss").Invoke(geh, null);
            gehType.GetMethod("HandleTied").Invoke(geh, null);
            gehType.GetMethod("HandleGameEnd").Invoke(geh, new object[] { true });
            Assert.Equal(1, winCount);
            Assert.Equal(1, lossCount);
            Assert.Equal(1, tiedCount);
            Assert.Equal(1, gameEndCount);

            // HandleTurnStart
            gehType.GetMethod("HandleTurnStart", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(geh, new object[] { Tuple.Create(ActivePlayer.Player, 4) });
            Assert.Equal(ActivePlayer.Player, lastTurn);

            // TagChangeActions.FindAction -> PREDAMAGE (tag 318)
            var entity = new Entity();
            var entities = (Dictionary<int, Entity>)entitiesProp.GetValue(game);
            entities[42] = entity;

            var findAction = tcaType.GetMethod("FindAction");
            var nonPredamageAction = (Action)findAction.Invoke(tca, new object[] { 99, game, null, 42, 10, 0 });
            Assert.Null(nonPredamageAction);

            var predamageAction = (Action)findAction.Invoke(tca, new object[] { 318, game, null, 42, 15, 0 });
            Assert.NotNull(predamageAction);
            predamageAction();
            Assert.NotNull(lastPredamage);
            Assert.Same(entity, lastPredamage.Entity);
            Assert.Equal(15, lastPredamage.Value);

            // ModeChanged only fires when mode actually changes
            modeProp.SetValue(game, Mode.BACON);
            modeProp.SetValue(game, Mode.BACON);
            modeProp.SetValue(game, Mode.HUB);
            Assert.Equal(new[] { Mode.BACON, Mode.HUB }, modeChanges);

            // DeckManagerEvents: ActiveDeckChanged (including null deselect), SaveDeck create/update, DeleteDeck
            var deck1 = new Deck();
            var deck2 = new Deck();
            var deckListInst = deckListType.GetProperty("Instance").GetValue(null, null);
            var raiseActiveDeck = deckListType.GetMethod("RaiseActiveDeckChanged");
            raiseActiveDeck.Invoke(deckListInst, new object[] { deck1 });
            raiseActiveDeck.Invoke(deckListInst, new object[] { null });
            Assert.Equal(2, selectedDecks.Count);
            Assert.Same(deck1, selectedDecks[0]);
            Assert.Null(selectedDecks[1]);

            var saveCreate = deckManagerType.GetMethod("SaveDeck", new[] { typeof(Deck) });
            var saveUpdate = deckManagerType.GetMethod("SaveDeck", new[] { typeof(Deck), typeof(Deck), typeof(bool) });
            saveCreate.Invoke(null, new object[] { deck1 });
            saveUpdate.Invoke(null, new object[] { deck1, deck2, false });
            Assert.Single(createdDecks);
            Assert.Same(deck1, createdDecks[0]);
            Assert.Single(updatedDecks);
            Assert.Same(deck2, updatedDecks[0]);

            var mainWindow = Activator.CreateInstance(mainWindowType);
            mainWindowType.GetMethod("DeleteDeck").Invoke(mainWindow, new object[] { deck2, true });
            Assert.Single(deletedDecks);
            Assert.Same(deck2, deletedDecks[0]);

            // Uninstalling must unsubscribe ActiveDeckChanged cleanly.
            _bridge.Uninstall();
            raiseActiveDeck.Invoke(deckListInst, new object[] { deck2 });
            Assert.Equal(2, selectedDecks.Count);
        }

        [Fact]
        public async System.Threading.Tasks.Task HostEntry_InstallUpdateSuppressorSkipsAllUpdaterMethodsForSession()
        {
            var asmBuilder = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName("FakeHdtUpdater_" + Guid.NewGuid().ToString("N")),
                AssemblyBuilderAccess.Run);
            var mod = asmBuilder.DefineDynamicModule("Main");
            var updater = mod.DefineType("Hearthstone_Deck_Tracker.Utility.Updating.Updater", TypeAttributes.Public | TypeAttributes.Class);
            var callsField = updater.DefineField("Calls", typeof(int), FieldAttributes.Public | FieldAttributes.Static);

            void EmitIncVoid(string name, Type[] args)
            {
                var m = updater.DefineMethod(name, MethodAttributes.Public | MethodAttributes.Static, typeof(void), args);
                var il = m.GetILGenerator();
                il.Emit(OpCodes.Ldsfld, callsField);
                il.Emit(OpCodes.Ldc_I4_1);
                il.Emit(OpCodes.Add);
                il.Emit(OpCodes.Stsfld, callsField);
                il.Emit(OpCodes.Ret);
            }

            EmitIncVoid("ApplyPendingUpdate", Type.EmptyTypes);
            EmitIncVoid("CheckForUpdates", new[] { typeof(bool) });
            EmitIncVoid("ApplyUpdateWhenIdle", Type.EmptyTypes);

            var suc = updater.DefineMethod("StartupUpdateCheck", MethodAttributes.Public | MethodAttributes.Static, typeof(System.Threading.Tasks.Task), Type.EmptyTypes);
            var sucIl = suc.GetILGenerator();
            sucIl.Emit(OpCodes.Ldsfld, callsField);
            sucIl.Emit(OpCodes.Ldc_I4_1);
            sucIl.Emit(OpCodes.Add);
            sucIl.Emit(OpCodes.Stsfld, callsField);
            sucIl.Emit(OpCodes.Call, typeof(System.Threading.Tasks.Task).GetProperty("CompletedTask").GetGetMethod());
            sucIl.Emit(OpCodes.Ret);

            var updaterType = updater.CreateType();

            var patched = HdtPluginHost.HostEntry.InstallUpdateSuppressor(asmBuilder, out var harmony);
            try
            {
                Assert.Equal(4, patched);
                Assert.NotNull(harmony);

                updaterType.GetMethod("ApplyPendingUpdate").Invoke(null, null);
                updaterType.GetMethod("CheckForUpdates").Invoke(null, new object[] { true });
                updaterType.GetMethod("ApplyUpdateWhenIdle").Invoke(null, null);
                var task = (System.Threading.Tasks.Task)updaterType.GetMethod("StartupUpdateCheck").Invoke(null, null);
                Assert.NotNull(task);
                await task;

                Assert.Equal(0, (int)updaterType.GetField("Calls").GetValue(null));
            }
            finally
            {
                harmony?.UnpatchAll("HdtPluginLoader.UpdateSuppressor");
            }
        }

        private static Assembly BuildFakeHdtAssembly(
            out Type gehType,
            out Type tcaType,
            out Type gameV2Type,
            out Type deckListType,
            out Type deckManagerType,
            out Type mainWindowType)
        {
            var asmBuilder = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName("FakeHdtForEventBridge_" + Guid.NewGuid().ToString("N")),
                AssemblyBuilderAccess.Run);
            var mod = asmBuilder.DefineDynamicModule("Main");

            // 1. Hearthstone_Deck_Tracker.Hearthstone.GameV2
            var gv2 = mod.DefineType("Hearthstone_Deck_Tracker.Hearthstone.GameV2", TypeAttributes.Public | TypeAttributes.Class);
            var statsField = gv2.DefineField("_stats", typeof(object), FieldAttributes.Private);
            var entitiesField = gv2.DefineField("_entities", typeof(Dictionary<int, Entity>), FieldAttributes.Private);
            var modeField = gv2.DefineField("_mode", typeof(Mode), FieldAttributes.Private);

            var gv2Ctor = gv2.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes);
            var gv2Il = gv2Ctor.GetILGenerator();
            gv2Il.Emit(OpCodes.Ldarg_0);
            gv2Il.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes));
            gv2Il.Emit(OpCodes.Ldarg_0);
            gv2Il.Emit(OpCodes.Newobj, typeof(Dictionary<int, Entity>).GetConstructor(Type.EmptyTypes));
            gv2Il.Emit(OpCodes.Stfld, entitiesField);
            gv2Il.Emit(OpCodes.Ret);

            DefineAutoProperty(gv2, "CurrentGameStats", typeof(object), statsField);
            DefineAutoProperty(gv2, "Entities", typeof(Dictionary<int, Entity>), entitiesField);
            DefineAutoProperty(gv2, "CurrentMode", typeof(Mode), modeField);
            gameV2Type = gv2.CreateType();

            // 2. Hearthstone_Deck_Tracker.GameEventHandler (including real 5-second _lastGameStart dedup guard!)
            var geh = mod.DefineType("Hearthstone_Deck_Tracker.GameEventHandler", TypeAttributes.Public | TypeAttributes.Class);
            var gameField = geh.DefineField("_game", gameV2Type, FieldAttributes.Private);
            var lastGameStartField = geh.DefineField("_lastGameStart", typeof(DateTime), FieldAttributes.Private);

            var gehCtor = geh.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, new[] { gameV2Type });
            var gehIl = gehCtor.GetILGenerator();
            gehIl.Emit(OpCodes.Ldarg_0);
            gehIl.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes));
            gehIl.Emit(OpCodes.Ldarg_0);
            gehIl.Emit(OpCodes.Ldarg_1);
            gehIl.Emit(OpCodes.Stfld, gameField);
            gehIl.Emit(OpCodes.Ret);

            // HandleGameStart(DateTime): if (DateTime.Now - _lastGameStart < TimeSpan.FromSeconds(5)) return; _lastGameStart = DateTime.Now;
            var hgs = geh.DefineMethod("HandleGameStart", MethodAttributes.Public | MethodAttributes.HideBySig, typeof(void), new[] { typeof(DateTime) });
            var hgsIl = hgs.GetILGenerator();
            var nowLocal = hgsIl.DeclareLocal(typeof(DateTime));
            var diffLocal = hgsIl.DeclareLocal(typeof(TimeSpan));
            var fiveSecLocal = hgsIl.DeclareLocal(typeof(TimeSpan));
            var acceptLabel = hgsIl.DefineLabel();

            hgsIl.Emit(OpCodes.Call, typeof(DateTime).GetProperty("Now").GetGetMethod());
            hgsIl.Emit(OpCodes.Stloc, nowLocal);
            hgsIl.Emit(OpCodes.Ldloc, nowLocal);
            hgsIl.Emit(OpCodes.Ldarg_0);
            hgsIl.Emit(OpCodes.Ldfld, lastGameStartField);
            hgsIl.Emit(OpCodes.Call, typeof(DateTime).GetMethod("op_Subtraction", new[] { typeof(DateTime), typeof(DateTime) }));
            hgsIl.Emit(OpCodes.Stloc, diffLocal);
            hgsIl.Emit(OpCodes.Ldc_R8, 5.0);
            hgsIl.Emit(OpCodes.Call, typeof(TimeSpan).GetMethod("FromSeconds"));
            hgsIl.Emit(OpCodes.Stloc, fiveSecLocal);
            hgsIl.Emit(OpCodes.Ldloc, diffLocal);
            hgsIl.Emit(OpCodes.Ldloc, fiveSecLocal);
            hgsIl.Emit(OpCodes.Call, typeof(TimeSpan).GetMethod("op_LessThan"));
            hgsIl.Emit(OpCodes.Brfalse_S, acceptLabel);
            hgsIl.Emit(OpCodes.Ret);
            hgsIl.MarkLabel(acceptLabel);
            hgsIl.Emit(OpCodes.Ldarg_0);
            hgsIl.Emit(OpCodes.Ldloc, nowLocal);
            hgsIl.Emit(OpCodes.Stfld, lastGameStartField);
            hgsIl.Emit(OpCodes.Ret);

            DefineNoOpMethod(geh, "HandleGameEnd", MethodAttributes.Public, new[] { typeof(bool) });
            DefineNoOpMethod(geh, "HandleInMenu", MethodAttributes.Public, Type.EmptyTypes);
            DefineNoOpMethod(geh, "HandleTurnStart", MethodAttributes.Private, new[] { typeof(Tuple<ActivePlayer, int>) });
            DefineNoOpMethod(geh, "HandleWin", MethodAttributes.Public, Type.EmptyTypes);
            DefineNoOpMethod(geh, "HandleLoss", MethodAttributes.Public, Type.EmptyTypes);
            DefineNoOpMethod(geh, "HandleTied", MethodAttributes.Public, Type.EmptyTypes);
            gehType = geh.CreateType();

            // 3. Hearthstone_Deck_Tracker.LogReader.Handlers.TagChangeActions
            var tca = mod.DefineType("Hearthstone_Deck_Tracker.LogReader.Handlers.TagChangeActions", TypeAttributes.Public | TypeAttributes.Class);
            var findAction = tca.DefineMethod(
                "FindAction",
                MethodAttributes.Public,
                typeof(Action),
                new[] { typeof(int), typeof(object), typeof(object), typeof(int), typeof(int), typeof(int) });
            var faIl = findAction.GetILGenerator();
            faIl.Emit(OpCodes.Ldnull);
            faIl.Emit(OpCodes.Ret);
            tcaType = tca.CreateType();

            // 4. Hearthstone_Deck_Tracker.DeckList with Instance + ActiveDeckChanged
            var dl = mod.DefineType("Hearthstone_Deck_Tracker.DeckList", TypeAttributes.Public | TypeAttributes.Class);
            var dlInstField = dl.DefineField("_instance", dl, FieldAttributes.Private | FieldAttributes.Static);
            var evField = dl.DefineField("ActiveDeckChanged", typeof(Action<Deck>), FieldAttributes.Private);

            var dlCtor = dl.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes);
            var dlCtorIl = dlCtor.GetILGenerator();
            dlCtorIl.Emit(OpCodes.Ldarg_0);
            dlCtorIl.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes));
            dlCtorIl.Emit(OpCodes.Ret);

            var dlCCtor = dl.DefineTypeInitializer();
            var dlCCtorIl = dlCCtor.GetILGenerator();
            dlCCtorIl.Emit(OpCodes.Newobj, dlCtor);
            dlCCtorIl.Emit(OpCodes.Stsfld, dlInstField);
            dlCCtorIl.Emit(OpCodes.Ret);

            var instProp = dl.DefineProperty("Instance", PropertyAttributes.None, dl, null);
            var instGetter = dl.DefineMethod("get_Instance", MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName, dl, Type.EmptyTypes);
            instGetter.GetILGenerator().Emit(OpCodes.Ldsfld, dlInstField);
            instGetter.GetILGenerator().Emit(OpCodes.Ret);
            instProp.SetGetMethod(instGetter);

            var evBuilder = dl.DefineEvent("ActiveDeckChanged", EventAttributes.None, typeof(Action<Deck>));
            var addMethod = dl.DefineMethod("add_ActiveDeckChanged", MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig, typeof(void), new[] { typeof(Action<Deck>) });
            var addIl = addMethod.GetILGenerator();
            addIl.Emit(OpCodes.Ldarg_0);
            addIl.Emit(OpCodes.Ldarg_0);
            addIl.Emit(OpCodes.Ldfld, evField);
            addIl.Emit(OpCodes.Ldarg_1);
            addIl.Emit(OpCodes.Call, typeof(Delegate).GetMethod("Combine", new[] { typeof(Delegate), typeof(Delegate) }));
            addIl.Emit(OpCodes.Castclass, typeof(Action<Deck>));
            addIl.Emit(OpCodes.Stfld, evField);
            addIl.Emit(OpCodes.Ret);

            var removeMethod = dl.DefineMethod("remove_ActiveDeckChanged", MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig, typeof(void), new[] { typeof(Action<Deck>) });
            var remIl = removeMethod.GetILGenerator();
            remIl.Emit(OpCodes.Ldarg_0);
            remIl.Emit(OpCodes.Ldarg_0);
            remIl.Emit(OpCodes.Ldfld, evField);
            remIl.Emit(OpCodes.Ldarg_1);
            remIl.Emit(OpCodes.Call, typeof(Delegate).GetMethod("Remove", new[] { typeof(Delegate), typeof(Delegate) }));
            remIl.Emit(OpCodes.Castclass, typeof(Action<Deck>));
            remIl.Emit(OpCodes.Stfld, evField);
            remIl.Emit(OpCodes.Ret);

            evBuilder.SetAddOnMethod(addMethod);
            evBuilder.SetRemoveOnMethod(removeMethod);

            var raiseMethod = dl.DefineMethod("RaiseActiveDeckChanged", MethodAttributes.Public, typeof(void), new[] { typeof(Deck) });
            var rIl = raiseMethod.GetILGenerator();
            var skipLabel = rIl.DefineLabel();
            rIl.Emit(OpCodes.Ldarg_0);
            rIl.Emit(OpCodes.Ldfld, evField);
            rIl.Emit(OpCodes.Brfalse_S, skipLabel);
            rIl.Emit(OpCodes.Ldarg_0);
            rIl.Emit(OpCodes.Ldfld, evField);
            rIl.Emit(OpCodes.Ldarg_1);
            rIl.Emit(OpCodes.Callvirt, typeof(Action<Deck>).GetMethod("Invoke"));
            rIl.MarkLabel(skipLabel);
            rIl.Emit(OpCodes.Ret);
            deckListType = dl.CreateType();

            // 5. Hearthstone_Deck_Tracker.DeckManager with SaveDeck(Deck) & SaveDeck(Deck, Deck, bool)
            var dm = mod.DefineType("Hearthstone_Deck_Tracker.DeckManager", TypeAttributes.Public | TypeAttributes.Class);
            var save1 = dm.DefineMethod("SaveDeck", MethodAttributes.Public | MethodAttributes.Static, typeof(void), new[] { typeof(Deck) });
            save1.GetILGenerator().Emit(OpCodes.Nop);
            save1.GetILGenerator().Emit(OpCodes.Ret);

            var save3 = dm.DefineMethod("SaveDeck", MethodAttributes.Public | MethodAttributes.Static, typeof(void), new[] { typeof(Deck), typeof(Deck), typeof(bool) });
            var s3Il = save3.GetILGenerator();
            s3Il.Emit(OpCodes.Ldarg_1);
            s3Il.Emit(OpCodes.Call, save1);
            s3Il.Emit(OpCodes.Ret);
            deckManagerType = dm.CreateType();

            // 6. Hearthstone_Deck_Tracker.Windows.MainWindow with DeleteDeck(Deck, bool)
            var mw = mod.DefineType("Hearthstone_Deck_Tracker.Windows.MainWindow", TypeAttributes.Public | TypeAttributes.Class);
            DefineNoOpMethod(mw, "DeleteDeck", MethodAttributes.Public, new[] { typeof(Deck), typeof(bool) });
            mainWindowType = mw.CreateType();

            return asmBuilder;
        }

        private static void DefineAutoProperty(TypeBuilder tb, string name, Type propType, FieldBuilder backingField)
        {
            var prop = tb.DefineProperty(name, PropertyAttributes.HasDefault, propType, null);
            var getter = tb.DefineMethod("get_" + name, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig, propType, Type.EmptyTypes);
            var gIl = getter.GetILGenerator();
            gIl.Emit(OpCodes.Ldarg_0);
            gIl.Emit(OpCodes.Ldfld, backingField);
            gIl.Emit(OpCodes.Ret);

            var setter = tb.DefineMethod("set_" + name, MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig, typeof(void), new[] { propType });
            var sIl = setter.GetILGenerator();
            sIl.Emit(OpCodes.Ldarg_0);
            sIl.Emit(OpCodes.Ldarg_1);
            sIl.Emit(OpCodes.Stfld, backingField);
            sIl.Emit(OpCodes.Ret);

            prop.SetGetMethod(getter);
            prop.SetSetMethod(setter);
        }

        private static void DefineNoOpMethod(TypeBuilder tb, string name, MethodAttributes attrs, Type[] paramTypes)
        {
            var m = tb.DefineMethod(name, attrs | MethodAttributes.HideBySig, typeof(void), paramTypes);
            var il = m.GetILGenerator();
            il.Emit(OpCodes.Nop);
            il.Emit(OpCodes.Ret);
        }
    }
}
