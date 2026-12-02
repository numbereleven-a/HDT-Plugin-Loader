using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using HdtPluginHost.Diagnostics;
using Hearthstone_Deck_Tracker.API;

namespace HdtPluginHost.Events
{
    public sealed class EventBridgeStatus
    {
        public int ActiveHooks { get; set; }
        public int TotalHooks { get; set; }
        public List<string> ActiveHookNames { get; } = new List<string>();
        public List<string> MissingHookNames { get; } = new List<string>();
    }

    public sealed class HdtEventBridge
    {
        private const string HarmonyId = "HdtPluginLoader.EventBridge";
        private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags AnyStatic = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        private static int _predamageTagValue = 318;
        private static FieldInfo _gehGameField;
        private static FieldInfo _gehLastGameStartField;
        private static PropertyInfo _gameStatsProp;
        private static PropertyInfo _gameEntitiesProp;
        private static PropertyInfo _gameCurrentModeProp;
        private static MethodInfo _databaseGetCardFromId;

        [ThreadStatic]
        private static int _saveDeckUpdateDepth;

        private readonly object _sync = new object();
        private Harmony _harmony;
        private EventBridgeStatus _status = new EventBridgeStatus();
        private object _deckListInstance;
        private EventInfo _activeDeckChangedEvent;
        private Delegate _activeDeckChangedHandler;

        public EventBridgeStatus Status
        {
            get
            {
                lock (_sync)
                    return _status;
            }
        }

        public EventBridgeStatus Install(Assembly hdtAssembly)
        {
            lock (_sync)
            {
                if (_harmony != null)
                    return _status;

                var status = new EventBridgeStatus();
                if (hdtAssembly == null)
                {
                    _status = status;
                    return status;
                }

                try
                {
                    ResolvePredamageTagValue();
                    CacheHelperMembers(hdtAssembly);

                    _harmony = new Harmony(HarmonyId);

                    var gehType = hdtAssembly.GetType("Hearthstone_Deck_Tracker.GameEventHandler", throwOnError: false);
                    var tcaType = hdtAssembly.GetType("Hearthstone_Deck_Tracker.LogReader.Handlers.TagChangeActions", throwOnError: false);
                    var gameV2Type = hdtAssembly.GetType("Hearthstone_Deck_Tracker.Hearthstone.GameV2", throwOnError: false);

                    // Core lifecycle events (used by TurnWarning, OpponentMemory, HistoryCombatSimulation, and most plugins)
                    TryPatch(status, "OnGameStart",
                        FindMethod(gehType, "HandleGameStart"),
                        prefix: nameof(PrefixGameStart),
                        postfix: nameof(PostfixGameStart));

                    TryPatch(status, "OnGameEnd",
                        FindMethod(gehType, "HandleGameEnd"),
                        prefix: nameof(PrefixHasGameStats),
                        postfix: nameof(PostfixGameEnd));

                    TryPatch(status, "OnInMenu",
                        FindMethod(gehType, "HandleInMenu"),
                        postfix: nameof(PostfixInMenu));

                    TryPatch(status, "OnTurnStart",
                        FindMethod(gehType, "HandleTurnStart"),
                        postfix: nameof(PostfixHandleTurnStart));

                    TryPatch(status, "OnGameWon",
                        FindMethod(gehType, "HandleWin"),
                        prefix: nameof(PrefixHasGameStats),
                        postfix: nameof(PostfixGameWon));

                    TryPatch(status, "OnGameLost",
                        FindMethod(gehType, "HandleLoss"),
                        prefix: nameof(PrefixHasGameStats),
                        postfix: nameof(PostfixGameLost));

                    TryPatch(status, "OnGameTied",
                        FindMethod(gehType, "HandleTied"),
                        prefix: nameof(PrefixHasGameStats),
                        postfix: nameof(PostfixGameTied));

                    TryPatch(status, "OnEntityWillTakeDamage",
                        FindMethod(tcaType, "FindAction"),
                        postfix: nameof(PostfixFindAction));

                    TryPatch(status, "OnModeChanged",
                        gameV2Type?.GetProperty("CurrentMode", AnyInstance)?.GetSetMethod(nonPublic: true),
                        prefix: nameof(PrefixSetCurrentMode),
                        postfix: nameof(PostfixSetCurrentMode));

                    // Additional standard HDT GameEvents (for broader plugin compatibility)
                    TryPatch(status, "OnPlayerHeroPower", FindMethod(gehType, "HandlePlayerHeroPower"), postfix: nameof(PostfixPlayerHeroPower));
                    var oppHeroPower = FindMethod(gehType, "HandleOpponentHeroPower");
                    if (oppHeroPower != null)
                        TryPatch(status, "OnOpponentHeroPower", oppHeroPower, postfix: nameof(PostfixOpponentHeroPower));
                    TryPatch(status, "OnPlayerFatigue", FindMethod(gehType, "HandlePlayerFatigue"), postfix: nameof(PostfixPlayerFatigue));
                    TryPatch(status, "OnOpponentFatigue", FindMethod(gehType, "HandleOpponentFatigue"), postfix: nameof(PostfixOpponentFatigue));
                    TryPatch(status, "OnOpponentDraw", FindMethod(gehType, "HandleOpponentDraw"), postfix: nameof(PostfixOpponentDraw));
                    TryPatch(status, "OnOpponentGet", FindMethod(gehType, "HandleOpponentGet"), postfix: nameof(PostfixOpponentGet));
                    TryPatch(status, "OnOpponentMulligan", FindMethod(gehType, "HandleOpponentMulligan"), postfix: nameof(PostfixOpponentMulligan));

                    TryPatch(status, "OnPlayerDraw", FindMethod(gehType, "HandlePlayerDraw"), postfix: nameof(PostfixPlayerDraw));
                    TryPatch(status, "OnPlayerGet", FindMethod(gehType, "HandlePlayerGet"), postfix: nameof(PostfixPlayerGet));
                    TryPatch(status, "OnPlayerPlay", FindMethod(gehType, "HandlePlayerPlay"), postfix: nameof(PostfixPlayerPlay));
                    TryPatch(status, "OnPlayerHandDiscard", FindMethod(gehType, "HandlePlayerHandDiscard"), postfix: nameof(PostfixPlayerHandDiscard));
                    TryPatch(status, "OnPlayerMulligan", FindMethod(gehType, "HandlePlayerMulligan"), postfix: nameof(PostfixPlayerMulligan));
                    TryPatch(status, "OnPlayerDeckDiscard", FindMethod(gehType, "HandlePlayerDeckDiscard"), postfix: nameof(PostfixPlayerDeckDiscard));
                    TryPatch(status, "OnPlayerPlayToDeck", FindMethod(gehType, "HandlePlayerPlayToDeck"), postfix: nameof(PostfixPlayerPlayToDeck));
                    TryPatch(status, "OnPlayerPlayToHand", FindMethod(gehType, "HandlePlayerBackToHand") ?? FindMethod(gehType, "HandlePlayerPlayToHand"), postfix: nameof(PostfixPlayerPlayToHand));
                    TryPatch(status, "OnPlayerPlayToGraveyard", FindMethod(gehType, "HandlePlayerPlayToGraveyard"), postfix: nameof(PostfixPlayerPlayToGraveyard));
                    TryPatch(status, "OnPlayerCreateInPlay", FindMethod(gehType, "HandlePlayerCreateInPlay"), postfix: nameof(PostfixPlayerCreateInPlay));
                    TryPatch(status, "OnPlayerDeckToPlay", FindMethod(gehType, "HandlePlayerDeckToPlay"), postfix: nameof(PostfixPlayerDeckToPlay));

                    TryPatch(status, "OnOpponentPlay", FindMethod(gehType, "HandleOpponentPlay"), postfix: nameof(PostfixOpponentPlay));
                    TryPatch(status, "OnOpponentHandDiscard", FindMethod(gehType, "HandleOpponentHandDiscard"), postfix: nameof(PostfixOpponentHandDiscard));
                    TryPatch(status, "OnOpponentDeckDiscard", FindMethod(gehType, "HandleOpponentDeckDiscard"), postfix: nameof(PostfixOpponentDeckDiscard));
                    TryPatch(status, "OnOpponentPlayToDeck", FindMethod(gehType, "HandleOpponentPlayToDeck"), postfix: nameof(PostfixOpponentPlayToDeck));
                    TryPatch(status, "OnOpponentHandToDeck", FindMethod(gehType, "HandleOpponentHandToDeck"), postfix: nameof(PostfixOpponentHandToDeck));
                    TryPatch(status, "OnOpponentPlayToHand", FindMethod(gehType, "HandleOpponentPlayToHand"), postfix: nameof(PostfixOpponentPlayToHand));
                    TryPatch(status, "OnOpponentPlayToGraveyard", FindMethod(gehType, "HandleOpponentPlayToGraveyard"), postfix: nameof(PostfixOpponentPlayToGraveyard));
                    TryPatch(status, "OnOpponentSecretTriggered", FindMethod(gehType, "HandleOpponentSecretTrigger"), postfix: nameof(PostfixOpponentSecretTriggered));
                    TryPatch(status, "OnOpponentCreateInPlay", FindMethod(gehType, "HandleOpponentCreateInPlay"), postfix: nameof(PostfixOpponentCreateInPlay));
                    TryPatch(status, "OnOpponentDeckToPlay", FindMethod(gehType, "HandleOpponentDeckToPlay"), postfix: nameof(PostfixOpponentDeckToPlay));

                    // DeckManagerEvents (ActiveDeckChanged + SaveDeck / DeleteDeck)
                    TrySubscribeActiveDeckChanged(status, hdtAssembly);
                    var deckManagerType = hdtAssembly.GetType("Hearthstone_Deck_Tracker.DeckManager", throwOnError: false);
                    var saveDeckCreate = FindStaticMethod(deckManagerType, "SaveDeck", parameterCount: 1);
                    if (saveDeckCreate != null)
                        TryPatch(status, "OnDeckCreated", saveDeckCreate, postfix: nameof(PostfixDeckCreated));
                    var saveDeckUpdate = FindStaticMethod(deckManagerType, "SaveDeck", parameterCount: 3);
                    if (saveDeckUpdate != null)
                        TryPatch(status, "OnDeckUpdated", saveDeckUpdate, prefix: nameof(PrefixDeckUpdated), postfix: nameof(PostfixDeckUpdated), finalizer: nameof(FinalizerDeckUpdated));
                    var mainWindowType = hdtAssembly.GetType("Hearthstone_Deck_Tracker.Windows.MainWindow", throwOnError: false);
                    var deleteDeck = FindMethod(mainWindowType, "DeleteDeck", parameterCount: 2);
                    if (deleteDeck != null)
                        TryPatch(status, "OnDeckDeleted", deleteDeck, postfix: nameof(PostfixDeckDeleted));

                    HostLogger.Info(string.Format(
                        "EventBridge installed: {0}/{1} hooks active{2}.",
                        status.ActiveHooks,
                        status.TotalHooks,
                        status.MissingHookNames.Count > 0
                            ? " (missing: " + string.Join(", ", status.MissingHookNames) + ")"
                            : string.Empty));
                }
                catch (Exception ex)
                {
                    HostLogger.Error("EventBridge installation encountered an error.", ex);
                }

                _status = status;
                return status;
            }
        }

        public void Uninstall()
        {
            lock (_sync)
            {
                try
                {
                    if (_activeDeckChangedEvent != null && _activeDeckChangedHandler != null)
                    {
                        try
                        {
                            _activeDeckChangedEvent.RemoveEventHandler(_deckListInstance, _activeDeckChangedHandler);
                        }
                        catch
                        {
                            // Ignore unsubscribe failure during teardown.
                        }
                        finally
                        {
                            _deckListInstance = null;
                            _activeDeckChangedEvent = null;
                            _activeDeckChangedHandler = null;
                        }
                    }

                    _harmony?.UnpatchAll(HarmonyId);
                }
                catch (Exception ex)
                {
                    HostLogger.Error("EventBridge uninstall failed.", ex);
                }
                finally
                {
                    _harmony = null;
                }
            }
        }

        private void TryPatch(EventBridgeStatus status, string hookName, MethodBase target, string prefix = null, string postfix = null, string finalizer = null)
        {
            status.TotalHooks++;
            if (target == null)
            {
                status.MissingHookNames.Add(hookName);
                return;
            }

            try
            {
                var pre = string.IsNullOrEmpty(prefix)
                    ? null
                    : new HarmonyMethod(typeof(HdtEventBridge).GetMethod(prefix, BindingFlags.NonPublic | BindingFlags.Static));
                var post = string.IsNullOrEmpty(postfix)
                    ? null
                    : new HarmonyMethod(typeof(HdtEventBridge).GetMethod(postfix, BindingFlags.NonPublic | BindingFlags.Static));
                var fin = string.IsNullOrEmpty(finalizer)
                    ? null
                    : new HarmonyMethod(typeof(HdtEventBridge).GetMethod(finalizer, BindingFlags.NonPublic | BindingFlags.Static));

                _harmony.Patch(target, prefix: pre, postfix: post, finalizer: fin);
                status.ActiveHooks++;
                status.ActiveHookNames.Add(hookName);
            }
            catch (Exception ex)
            {
                status.MissingHookNames.Add(hookName);
                HostLogger.Error("Failed to patch " + hookName + " (" + target.DeclaringType?.Name + "." + target.Name + ")", ex);
            }
        }

        private void TrySubscribeActiveDeckChanged(EventBridgeStatus status, Assembly hdtAssembly)
        {
            status.TotalHooks++;
            try
            {
                var deckListType = hdtAssembly.GetType("Hearthstone_Deck_Tracker.DeckList", throwOnError: false);
                if (deckListType == null)
                {
                    status.MissingHookNames.Add("OnDeckSelected");
                    return;
                }

                var ev = deckListType.GetEvent("ActiveDeckChanged", AnyInstance | AnyStatic);
                if (ev == null)
                {
                    status.MissingHookNames.Add("OnDeckSelected");
                    return;
                }

                object instance = null;
                if (!ev.AddMethod.IsStatic)
                {
                    var instProp = deckListType.GetProperty("Instance", AnyStatic);
                    var instField = deckListType.GetField("_instance", AnyStatic) ?? deckListType.GetField("Instance", AnyStatic);
                    instance = instProp != null ? instProp.GetValue(null, null) : instField?.GetValue(null);
                    if (instance == null)
                    {
                        status.MissingHookNames.Add("OnDeckSelected");
                        return;
                    }
                }

                var handlerType = ev.EventHandlerType;
                var invokeMethod = handlerType?.GetMethod("Invoke");
                var invokeParams = invokeMethod?.GetParameters();
                if (invokeParams == null || invokeParams.Length != 1)
                {
                    status.MissingHookNames.Add("OnDeckSelected");
                    return;
                }

                var param = Expression.Parameter(invokeParams[0].ParameterType, "deck");
                var targetMethod = typeof(HdtEventBridge).GetMethod(nameof(OnActiveDeckChanged), BindingFlags.NonPublic | BindingFlags.Static);
                var call = Expression.Call(targetMethod, Expression.Convert(param, typeof(object)));
                var handler = Expression.Lambda(handlerType, call, param).Compile();

                ev.AddEventHandler(instance, handler);
                _deckListInstance = instance;
                _activeDeckChangedEvent = ev;
                _activeDeckChangedHandler = handler;

                status.ActiveHooks++;
                status.ActiveHookNames.Add("OnDeckSelected");
            }
            catch (Exception ex)
            {
                status.MissingHookNames.Add("OnDeckSelected");
                HostLogger.Error("Failed to subscribe to DeckList.ActiveDeckChanged.", ex);
            }
        }

        private static MethodInfo FindMethod(Type type, string name, int? parameterCount = null)
        {
            if (type == null || string.IsNullOrEmpty(name))
                return null;

            foreach (var m in type.GetMethods(AnyInstance | BindingFlags.DeclaredOnly))
            {
                if (!string.Equals(m.Name, name, StringComparison.Ordinal))
                    continue;
                if (parameterCount.HasValue && m.GetParameters().Length != parameterCount.Value)
                    continue;
                return m;
            }

            return null;
        }

        private static MethodInfo FindStaticMethod(Type type, string name, int? parameterCount = null)
        {
            if (type == null || string.IsNullOrEmpty(name))
                return null;

            foreach (var m in type.GetMethods(AnyStatic | BindingFlags.DeclaredOnly))
            {
                if (!string.Equals(m.Name, name, StringComparison.Ordinal))
                    continue;
                if (parameterCount.HasValue && m.GetParameters().Length != parameterCount.Value)
                    continue;
                return m;
            }

            return null;
        }

        private static void ResolvePredamageTagValue()
        {
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (!string.Equals(asm.GetName().Name, "HearthDb", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var tagType = asm.GetType("HearthDb.Enums.GameTag", throwOnError: false);
                    if (tagType != null && tagType.IsEnum)
                    {
                        var val = Enum.Parse(tagType, "PREDAMAGE", ignoreCase: false);
                        _predamageTagValue = Convert.ToInt32(val);
                        return;
                    }
                }
            }
            catch
            {
                // Keep default GameTag.PREDAMAGE == 318.
            }
        }

        private static void CacheHelperMembers(Assembly hdtAssembly)
        {
            var gehType = hdtAssembly.GetType("Hearthstone_Deck_Tracker.GameEventHandler", throwOnError: false);
            _gehGameField = gehType?.GetField("_game", AnyInstance);
            _gehLastGameStartField = gehType?.GetField("_lastGameStart", AnyInstance);

            var gameV2Type = hdtAssembly.GetType("Hearthstone_Deck_Tracker.Hearthstone.GameV2", throwOnError: false);
            _gameStatsProp = gameV2Type?.GetProperty("CurrentGameStats", AnyInstance);
            _gameEntitiesProp = gameV2Type?.GetProperty("Entities", AnyInstance);
            _gameCurrentModeProp = gameV2Type?.GetProperty("CurrentMode", AnyInstance);

            var dbType = hdtAssembly.GetType("Hearthstone_Deck_Tracker.Hearthstone.Database", throwOnError: false);
            _databaseGetCardFromId = dbType?.GetMethod("GetCardFromId", AnyStatic, null, new[] { typeof(string) }, null);
        }

        private static bool HasCurrentGameStats(object gameEventHandler)
        {
            try
            {
                if (gameEventHandler == null || _gehGameField == null)
                    return true;
                var game = _gehGameField.GetValue(gameEventHandler);
                if (game == null)
                    return false;
                var statsProp = _gameStatsProp ?? game.GetType().GetProperty("CurrentGameStats", AnyInstance);
                return statsProp?.GetValue(game, null) != null;
            }
            catch
            {
                return true;
            }
        }

        private static void DispatchPredamage(object game, int entityId, int value)
        {
            try
            {
                if (game == null || value <= 0)
                    return;

                var entitiesProp = _gameEntitiesProp ?? game.GetType().GetProperty("Entities", AnyInstance);
                var entities = entitiesProp?.GetValue(game, null) as IDictionary;
                if (entities == null || !entities.Contains(entityId))
                    return;

                var entity = entities[entityId];
                if (entity != null)
                    ShimEventDispatcher.RaiseEntityWillTakeDamage(entity, value);
            }
            catch (Exception ex)
            {
                HostLogger.ErrorThrottled("predamage", "Predamage dispatch failed.", ex);
            }
        }

        private static void DispatchCardById(string eventName, string cardId)
        {
            try
            {
                if (string.IsNullOrEmpty(cardId) || _databaseGetCardFromId == null)
                    return;

                var card = _databaseGetCardFromId.Invoke(null, new object[] { cardId });
                if (card != null)
                    ShimEventDispatcher.RaiseCardEvent(eventName, card);
            }
            catch (Exception ex)
            {
                HostLogger.ErrorThrottled("card_" + eventName, "Card event dispatch failed (" + eventName + ").", ex);
            }
        }

        // --- Harmony Patch Handlers ---

        private static void PrefixHasGameStats(object __instance, out bool __state)
        {
            __state = HasCurrentGameStats(__instance);
        }

        private static DateTime ReadLastGameStart(object gameEventHandler)
        {
            try
            {
                if (gameEventHandler == null || _gehLastGameStartField == null)
                    return DateTime.MinValue;
                var val = _gehLastGameStartField.GetValue(gameEventHandler);
                return val is DateTime dt ? dt : DateTime.MinValue;
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private static void PrefixGameStart(object __instance, out DateTime __state)
        {
            __state = ReadLastGameStart(__instance);
        }

        private static void PostfixGameStart(object __instance, DateTime __state)
        {
            // HDT ignores duplicate HandleGameStart calls within 5 seconds by returning before
            // updating _lastGameStart. Only dispatch OnGameStart when HDT accepted the start.
            if (_gehLastGameStartField != null)
            {
                var after = ReadLastGameStart(__instance);
                if (after == __state)
                    return;
            }

            ShimEventDispatcher.RaiseGameStart();
        }

        private static void OnActiveDeckChanged(object deck)
        {
            try
            {
                ShimEventDispatcher.RaiseDeckSelected(deck);
            }
            catch (Exception ex)
            {
                HostLogger.ErrorThrottled("deck_selected", "OnActiveDeckChanged dispatch failed.", ex);
            }
        }

        private static void PostfixDeckCreated(object __0)
        {
            if (_saveDeckUpdateDepth > 0 || __0 == null)
                return;
            ShimEventDispatcher.RaiseDeckCreated(__0);
        }

        private static void PrefixDeckUpdated()
        {
            _saveDeckUpdateDepth++;
        }

        private static void PostfixDeckUpdated(object __1)
        {
            if (__1 != null)
                ShimEventDispatcher.RaiseDeckUpdated(__1);
        }

        private static Exception FinalizerDeckUpdated(Exception __exception)
        {
            if (_saveDeckUpdateDepth > 0)
                _saveDeckUpdateDepth--;
            return __exception;
        }

        private static void PostfixDeckDeleted(object __0)
        {
            if (__0 != null)
                ShimEventDispatcher.RaiseDeckDeleted(__0);
        }

        private static void PostfixGameEnd(bool __state)
        {
            if (__state)
                ShimEventDispatcher.RaiseGameEnd();
        }

        private static void PostfixInMenu()
        {
            ShimEventDispatcher.RaiseInMenu();
        }

        private static void PostfixHandleTurnStart(object __0)
        {
            if (__0 == null)
                return;

            try
            {
                var item1Prop = __0.GetType().GetProperty("Item1", BindingFlags.Public | BindingFlags.Instance);
                var activePlayer = item1Prop?.GetValue(__0, null);
                if (activePlayer != null)
                    ShimEventDispatcher.RaiseTurnStart(activePlayer);
            }
            catch (Exception ex)
            {
                HostLogger.ErrorThrottled("turn_start", "HandleTurnStart dispatch failed.", ex);
            }
        }

        private static void PostfixGameWon(bool __state)
        {
            if (__state)
                ShimEventDispatcher.RaiseGameWon();
        }

        private static void PostfixGameLost(bool __state)
        {
            if (__state)
                ShimEventDispatcher.RaiseGameLost();
        }

        private static void PostfixGameTied(bool __state)
        {
            if (__state)
                ShimEventDispatcher.RaiseGameTied();
        }

        private static void PostfixFindAction(object __0, object __1, int __3, int __4, ref Action __result)
        {
            try
            {
                if (__0 == null || __4 <= 0)
                    return;

                if (Convert.ToInt32(__0) != _predamageTagValue)
                    return;

                var existing = __result;
                var game = __1;
                var id = __3;
                var value = __4;
                __result = () =>
                {
                    existing?.Invoke();
                    DispatchPredamage(game, id, value);
                };
            }
            catch (Exception ex)
            {
                HostLogger.ErrorThrottled("find_action", "FindAction predamage hook failed.", ex);
            }
        }

        private static void PrefixSetCurrentMode(object __instance, out int __state)
        {
            __state = int.MinValue;
            try
            {
                if (__instance == null)
                    return;
                var prop = _gameCurrentModeProp ?? __instance.GetType().GetProperty("CurrentMode", AnyInstance);
                var prev = prop?.GetValue(__instance, null);
                if (prev != null)
                    __state = Convert.ToInt32(prev);
            }
            catch
            {
                __state = int.MinValue;
            }
        }

        private static void PostfixSetCurrentMode(object __0, int __state)
        {
            try
            {
                if (__0 == null)
                    return;
                var current = Convert.ToInt32(__0);
                if (current != __state)
                    ShimEventDispatcher.RaiseModeChanged(__0);
            }
            catch (Exception ex)
            {
                HostLogger.ErrorThrottled("mode_changed", "ModeChanged dispatch failed.", ex);
            }
        }

        private static void PostfixPlayerHeroPower() => ShimEventDispatcher.RaisePlayerHeroPower();
        private static void PostfixOpponentHeroPower() => ShimEventDispatcher.RaiseOpponentHeroPower();
        private static void PostfixPlayerFatigue(int __0) => ShimEventDispatcher.RaisePlayerFatigue(__0);
        private static void PostfixOpponentFatigue(int __0) => ShimEventDispatcher.RaiseOpponentFatigue(__0);
        private static void PostfixOpponentDraw() => ShimEventDispatcher.RaiseOpponentDraw();
        private static void PostfixOpponentGet() => ShimEventDispatcher.RaiseOpponentGet();
        private static void PostfixOpponentMulligan() => ShimEventDispatcher.RaiseOpponentMulligan();

        private static void PostfixPlayerDraw(string cardId) => DispatchCardById("OnPlayerDraw", cardId);
        private static void PostfixPlayerGet(string cardId) => DispatchCardById("OnPlayerGet", cardId);
        private static void PostfixPlayerPlay(string cardId) => DispatchCardById("OnPlayerPlay", cardId);
        private static void PostfixPlayerHandDiscard(string cardId) => DispatchCardById("OnPlayerHandDiscard", cardId);
        private static void PostfixPlayerMulligan(string cardId) => DispatchCardById("OnPlayerMulligan", cardId);
        private static void PostfixPlayerDeckDiscard(string cardId) => DispatchCardById("OnPlayerDeckDiscard", cardId);
        private static void PostfixPlayerPlayToDeck(string cardId) => DispatchCardById("OnPlayerPlayToDeck", cardId);
        private static void PostfixPlayerPlayToHand(string cardId) => DispatchCardById("OnPlayerPlayToHand", cardId);
        private static void PostfixPlayerPlayToGraveyard(string cardId) => DispatchCardById("OnPlayerPlayToGraveyard", cardId);
        private static void PostfixPlayerCreateInPlay(string cardId) => DispatchCardById("OnPlayerCreateInPlay", cardId);
        private static void PostfixPlayerDeckToPlay(string cardId) => DispatchCardById("OnPlayerDeckToPlay", cardId);

        private static void PostfixOpponentPlay(string cardId) => DispatchCardById("OnOpponentPlay", cardId);
        private static void PostfixOpponentHandDiscard(string cardId) => DispatchCardById("OnOpponentHandDiscard", cardId);
        private static void PostfixOpponentDeckDiscard(string cardId) => DispatchCardById("OnOpponentDeckDiscard", cardId);
        private static void PostfixOpponentPlayToDeck(string cardId) => DispatchCardById("OnOpponentPlayToDeck", cardId);
        private static void PostfixOpponentHandToDeck(string cardId) => DispatchCardById("OnOpponentHandToDeck", cardId);
        private static void PostfixOpponentPlayToHand(string cardId) => DispatchCardById("OnOpponentPlayToHand", cardId);
        private static void PostfixOpponentPlayToGraveyard(string cardId) => DispatchCardById("OnOpponentPlayToGraveyard", cardId);
        private static void PostfixOpponentSecretTriggered(string cardId) => DispatchCardById("OnOpponentSecretTriggered", cardId);
        private static void PostfixOpponentCreateInPlay(string cardId) => DispatchCardById("OnOpponentCreateInPlay", cardId);
        private static void PostfixOpponentDeckToPlay(string cardId) => DispatchCardById("OnOpponentDeckToPlay", cardId);
    }
}
