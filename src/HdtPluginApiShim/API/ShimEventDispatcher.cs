using System;
using Hearthstone_Deck_Tracker.Enums;
using Hearthstone_Deck_Tracker.Enums.Hearthstone;
using Hearthstone_Deck_Tracker.Hearthstone;
using Hearthstone_Deck_Tracker.Hearthstone.Entities;

namespace Hearthstone_Deck_Tracker.API
{
    internal static class ShimEventDispatcher
    {
        public static void RaiseGameStart() => GameEvents.OnGameStart.Execute();
        public static void RaiseGameEnd() => GameEvents.OnGameEnd.Execute();
        public static void RaiseInMenu() => GameEvents.OnInMenu.Execute();
        public static void RaiseGameWon() => GameEvents.OnGameWon.Execute();
        public static void RaiseGameLost() => GameEvents.OnGameLost.Execute();
        public static void RaiseGameTied() => GameEvents.OnGameTied.Execute();

        public static void RaiseTurnStart(object activePlayer)
        {
            if (activePlayer is ActivePlayer p)
            {
                GameEvents.OnTurnStart.Execute(p);
                return;
            }

            if (activePlayer != null)
                GameEvents.OnTurnStart.Execute((ActivePlayer)Convert.ToInt32(activePlayer));
        }

        public static void RaiseModeChanged(object mode)
        {
            if (mode is Mode m)
            {
                GameEvents.OnModeChanged.Execute(m);
                return;
            }

            if (mode != null)
                GameEvents.OnModeChanged.Execute((Mode)Convert.ToInt32(mode));
        }

        public static void RaiseEntityWillTakeDamage(object entity, int value)
        {
            if (value <= 0)
                return;

            if (entity is Entity e)
                GameEvents.OnEntityWillTakeDamage.Execute(new PredamageInfo(e, value));
        }

        public static void RaisePlayerHeroPower() => GameEvents.OnPlayerHeroPower.Execute();
        public static void RaiseOpponentHeroPower() => GameEvents.OnOpponentHeroPower.Execute();
        public static void RaiseOpponentDraw() => GameEvents.OnOpponentDraw.Execute();
        public static void RaiseOpponentGet() => GameEvents.OnOpponentGet.Execute();
        public static void RaiseOpponentMulligan() => GameEvents.OnOpponentMulligan.Execute();
        public static void RaisePlayerFatigue(int damage) => GameEvents.OnPlayerFatigue.Execute(damage);
        public static void RaiseOpponentFatigue(int damage) => GameEvents.OnOpponentFatigue.Execute(damage);

        public static void RaiseDeckSelected(object deckObj)
        {
            if (deckObj == null || deckObj is Deck)
                DeckManagerEvents.OnDeckSelected.Execute(deckObj as Deck);
        }

        public static void RaiseDeckCreated(object deckObj)
        {
            if (deckObj is Deck deck)
                DeckManagerEvents.OnDeckCreated.Execute(deck);
        }

        public static void RaiseDeckUpdated(object deckObj)
        {
            if (deckObj is Deck deck)
                DeckManagerEvents.OnDeckUpdated.Execute(deck);
        }

        public static void RaiseDeckDeleted(object deckObj)
        {
            if (deckObj is Deck deck)
                DeckManagerEvents.OnDeckDeleted.Execute(new[] { deck });
        }

        public static void RaiseCardEvent(string eventName, object cardObj)
        {
            if (!(cardObj is Card card))
                return;

            switch (eventName)
            {
                case nameof(GameEvents.OnPlayerDraw): GameEvents.OnPlayerDraw.Execute(card); break;
                case nameof(GameEvents.OnPlayerGet): GameEvents.OnPlayerGet.Execute(card); break;
                case nameof(GameEvents.OnPlayerPlay): GameEvents.OnPlayerPlay.Execute(card); break;
                case nameof(GameEvents.OnPlayerHandDiscard): GameEvents.OnPlayerHandDiscard.Execute(card); break;
                case nameof(GameEvents.OnPlayerMulligan): GameEvents.OnPlayerMulligan.Execute(card); break;
                case nameof(GameEvents.OnPlayerDeckDiscard): GameEvents.OnPlayerDeckDiscard.Execute(card); break;
                case nameof(GameEvents.OnPlayerPlayToDeck): GameEvents.OnPlayerPlayToDeck.Execute(card); break;
                case nameof(GameEvents.OnPlayerPlayToHand): GameEvents.OnPlayerPlayToHand.Execute(card); break;
                case nameof(GameEvents.OnPlayerPlayToGraveyard): GameEvents.OnPlayerPlayToGraveyard.Execute(card); break;
                case nameof(GameEvents.OnPlayerCreateInDeck): GameEvents.OnPlayerCreateInDeck.Execute(card); break;
                case nameof(GameEvents.OnPlayerCreateInPlay): GameEvents.OnPlayerCreateInPlay.Execute(card); break;
                case nameof(GameEvents.OnPlayerJoustReveal): GameEvents.OnPlayerJoustReveal.Execute(card); break;
                case nameof(GameEvents.OnPlayerDeckToPlay): GameEvents.OnPlayerDeckToPlay.Execute(card); break;
                case nameof(GameEvents.OnOpponentPlay): GameEvents.OnOpponentPlay.Execute(card); break;
                case nameof(GameEvents.OnOpponentHandDiscard): GameEvents.OnOpponentHandDiscard.Execute(card); break;
                case nameof(GameEvents.OnOpponentDeckDiscard): GameEvents.OnOpponentDeckDiscard.Execute(card); break;
                case nameof(GameEvents.OnOpponentPlayToDeck): GameEvents.OnOpponentPlayToDeck.Execute(card); break;
                case nameof(GameEvents.OnOpponentHandToDeck): GameEvents.OnOpponentHandToDeck.Execute(card); break;
                case nameof(GameEvents.OnOpponentPlayToHand): GameEvents.OnOpponentPlayToHand.Execute(card); break;
                case nameof(GameEvents.OnOpponentPlayToGraveyard): GameEvents.OnOpponentPlayToGraveyard.Execute(card); break;
                case nameof(GameEvents.OnOpponentSecretTriggered): GameEvents.OnOpponentSecretTriggered.Execute(card); break;
                case nameof(GameEvents.OnOpponentCreateInDeck): GameEvents.OnOpponentCreateInDeck.Execute(card); break;
                case nameof(GameEvents.OnOpponentCreateInPlay): GameEvents.OnOpponentCreateInPlay.Execute(card); break;
                case nameof(GameEvents.OnOpponentJoustReveal): GameEvents.OnOpponentJoustReveal.Execute(card); break;
                case nameof(GameEvents.OnOpponentDeckToPlay): GameEvents.OnOpponentDeckToPlay.Execute(card); break;
            }
        }
    }
}
