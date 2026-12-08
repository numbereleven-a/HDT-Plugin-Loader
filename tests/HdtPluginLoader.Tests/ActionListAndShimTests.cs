using System;
using System.Collections.Generic;
using Hearthstone_Deck_Tracker.API;
using Hearthstone_Deck_Tracker.Enums;
using Hearthstone_Deck_Tracker.Enums.Hearthstone;
using Hearthstone_Deck_Tracker.Hearthstone;
using Hearthstone_Deck_Tracker.Hearthstone.Entities;
using Xunit;

namespace HdtPluginLoader.Tests
{
    [Collection(SharedRuntimeStateCollection.Name)]
    public sealed class ActionListAndShimTests : IDisposable
    {
        public ActionListAndShimTests()
        {
            ResetShimState();
        }

        public void Dispose()
        {
            ResetShimState();
        }

        private static void ResetShimState()
        {
            ShimRuntime.IsPluginAssemblyEnabled = null;
            ShimRuntime.IsSubscriberEnabled = null;
            ShimRuntime.ErrorLogger = null;
            ShimRuntime.WarnLogger = null;
            GameEvents.OnGameStart.Clear();
            GameEvents.OnTurnStart.Clear();
            GameEvents.OnEntityWillTakeDamage.Clear();
            GameEvents.OnModeChanged.Clear();
            GameEvents.OnPlayerPlay.Clear();
        }

        [Fact]
        public void ActionList_IsolatesExceptionsAndDeduplicatesHandlers()
        {
            var list = new ActionList();
            var calls = 0;
            Exception logged = null;
            ShimRuntime.ErrorLogger = (_, ex) => logged = ex;

            Action throwing = () => throw new InvalidOperationException("boom");
            Action healthy = () => calls++;

            list.Add(throwing);
            list.Add(healthy);
            list.Add(healthy); // duplicate should be ignored

            list.Execute();

            Assert.Equal(1, calls);
            Assert.IsType<InvalidOperationException>(logged);
        }

        [Fact]
        public void ActionList_SkipsDisabledAssemblyWithoutRemovingSoReEnableWorks()
        {
            var list = new ActionList<int>();
            var received = new List<int>();
            var enabled = true;
            ShimRuntime.IsPluginAssemblyEnabled = _ => enabled;

            list.Add(v => received.Add(v));

            list.Execute(1);
            enabled = false;
            list.Execute(2);
            enabled = true;
            list.Execute(3);

            Assert.Equal(new[] { 1, 3 }, received);
        }

        [Fact]
        public void ActionList_AllowsReEntrantSubscriptionDuringExecute()
        {
            var list = new ActionList();
            var secondCalled = 0;

            list.Add(() => list.Add(() => secondCalled++));
            list.Execute();
            Assert.Equal(0, secondCalled);

            list.Execute();
            Assert.Equal(1, secondCalled);
        }

        [Fact]
        public void ShimEventDispatcher_RoutesTypedEventsToGameEvents()
        {
            var started = 0;
            ActivePlayer? turnPlayer = null;
            PredamageInfo predamage = null;
            Mode? mode = null;
            Card played = null;

            GameEvents.OnGameStart.Add(() => started++);
            GameEvents.OnTurnStart.Add(p => turnPlayer = p);
            GameEvents.OnEntityWillTakeDamage.Add(info => predamage = info);
            GameEvents.OnModeChanged.Add(m => mode = m);
            GameEvents.OnPlayerPlay.Add(c => played = c);

            var entity = new Entity();
            var card = new Card();

            ShimEventDispatcher.RaiseGameStart();
            ShimEventDispatcher.RaiseTurnStart(ActivePlayer.Opponent);
            ShimEventDispatcher.RaiseEntityWillTakeDamage(entity, 14);
            ShimEventDispatcher.RaiseEntityWillTakeDamage(entity, 0); // ignored
            ShimEventDispatcher.RaiseModeChanged(Mode.BACON);
            ShimEventDispatcher.RaiseCardEvent("OnPlayerPlay", card);

            Assert.Equal(1, started);
            Assert.Equal(ActivePlayer.Opponent, turnPlayer);
            Assert.NotNull(predamage);
            Assert.Same(entity, predamage.Entity);
            Assert.Equal(14, predamage.Value);
            Assert.Equal(Mode.BACON, mode);
            Assert.Same(card, played);
        }
    }
}
