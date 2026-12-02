using System;
using System.Reflection;
using System.Windows;

[assembly: AssemblyTitle("HearthstoneDeckTracker Reference Stub")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Hearthstone_Deck_Tracker
{
    public static class Core
    {
        public static Hearthstone.GameV2 Game => throw new NotImplementedException();
        public static Windows.OverlayWindow Overlay => throw new NotImplementedException();
        public static Windows.MainWindow MainWindow => throw new NotImplementedException();
        public static bool Initialized => throw new NotImplementedException();
    }
}

namespace Hearthstone_Deck_Tracker.Hearthstone
{
    public class GameV2 { }
    public class Card { }
    public class Deck { }
}

namespace Hearthstone_Deck_Tracker.Hearthstone.Entities
{
    public class Entity { }
}

namespace Hearthstone_Deck_Tracker.Windows
{
    public class OverlayWindow : Window { }
    public class MainWindow : Window { }
}

namespace Hearthstone_Deck_Tracker.Enums
{
    public enum ActivePlayer
    {
        Player,
        Opponent
    }
}

namespace Hearthstone_Deck_Tracker.Enums.Hearthstone
{
    public enum Mode
    {
        INVALID,
        STARTUP,
        LOGIN,
        HUB,
        GAMEPLAY,
        COLLECTIONMANAGER,
        PACKOPENING,
        TOURNAMENT,
        FRIENDLY,
        FATAL_ERROR,
        DRAFT,
        CREDITS,
        RESET,
        ADVENTURE,
        TAVERN_BRAWL,
        FIRESIDE_GATHERING,
        BACON,
        GAME_MODE,
        PVP_DUNGEON_RUN,
        BACON_COLLECTION,
        LETTUCE_VILLAGE,
        LETTUCE_BOUNTY_BOARD,
        LETTUCE_MAP,
        LETTUCE_PLAY,
        LETTUCE_COLLECTION,
        LETTUCE_COOP,
        LETTUCE_FRIENDLY,
        LETTUCE_BOUNTY_TEAM_SELECT,
        LETTUCE_PACK_OPENING
    }
}
