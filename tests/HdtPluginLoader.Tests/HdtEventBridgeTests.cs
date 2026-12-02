using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HdtPluginHost.Events;
using Hearthstone_Deck_Tracker.API;
using Hearthstone_Deck_Tracker.Enums;
using Hearthstone_Deck_Tracker.Enums.Hearthstone;
using Hearthstone_Deck_Tracker.Hearthstone.Entities;
using Xunit;

namespace HdtPluginLoader.Tests
{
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
        }

        [Fact]
        public void EventBridge_PatchesAndDispatchesCoreHdtEvents()
        {
            var fakeAsm = BuildFakeHdtAssembly(
                out var gehType,
                out var tcaType,
                out var gameV2Type);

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

            var gameStartCount = 0;
            var gameEndCount = 0;
            var inMenuCount = 0;
            var winCount = 0;
            var lossCount = 0;
            var tiedCount = 0;
            ActivePlayer? lastTurn = null;
            PredamageInfo lastPredamage = null;
            var modeChanges = new List<Mode>();

            GameEvents.OnGameStart.Add(() => gameStartCount++);
            GameEvents.OnGameEnd.Add(() => gameEndCount++);
            GameEvents.OnInMenu.Add(() => inMenuCount++);
            GameEvents.OnTurnStart.Add(p => lastTurn = p);
            GameEvents.OnGameWon.Add(() => winCount++);
            GameEvents.OnGameLost.Add(() => lossCount++);
            GameEvents.OnGameTied.Add(() => tiedCount++);
            GameEvents.OnEntityWillTakeDamage.Add(info => lastPredamage = info);
            GameEvents.OnModeChanged.Add(m => modeChanges.Add(m));

            var game = Activator.CreateInstance(gameV2Type);
            var geh = Activator.CreateInstance(gehType, game);
            var tca = Activator.CreateInstance(tcaType);

            var statsProp = gameV2Type.GetProperty("CurrentGameStats");
            var entitiesProp = gameV2Type.GetProperty("Entities");
            var modeProp = gameV2Type.GetProperty("CurrentMode");

            // HandleGameStart & HandleInMenu
            gehType.GetMethod("HandleGameStart").Invoke(geh, new object[] { DateTime.UtcNow });
            gehType.GetMethod("HandleInMenu").Invoke(geh, null);
            Assert.Equal(1, gameStartCount);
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
        }

        private static Assembly BuildFakeHdtAssembly(out Type gehType, out Type tcaType, out Type gameV2Type)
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

            // 2. Hearthstone_Deck_Tracker.GameEventHandler
            var geh = mod.DefineType("Hearthstone_Deck_Tracker.GameEventHandler", TypeAttributes.Public | TypeAttributes.Class);
            var gameField = geh.DefineField("_game", gameV2Type, FieldAttributes.Private);
            var gehCtor = geh.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, new[] { gameV2Type });
            var gehIl = gehCtor.GetILGenerator();
            gehIl.Emit(OpCodes.Ldarg_0);
            gehIl.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes));
            gehIl.Emit(OpCodes.Ldarg_0);
            gehIl.Emit(OpCodes.Ldarg_1);
            gehIl.Emit(OpCodes.Stfld, gameField);
            gehIl.Emit(OpCodes.Ret);

            DefineNoOpMethod(geh, "HandleGameStart", MethodAttributes.Public, new[] { typeof(DateTime) });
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
