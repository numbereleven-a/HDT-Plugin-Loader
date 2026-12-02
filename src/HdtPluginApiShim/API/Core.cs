using System;
using System.Reflection;
using System.Windows.Controls;
using Hearthstone_Deck_Tracker.Hearthstone;
using Hearthstone_Deck_Tracker.Windows;

namespace Hearthstone_Deck_Tracker.API
{
    public class Core
    {
        private const BindingFlags StaticFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        private const BindingFlags InstanceFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        private static Type _hdtCoreType;
        private static PropertyInfo _gameProp;
        private static PropertyInfo _overlayProp;
        private static PropertyInfo _mainWindowProp;
        private static FieldInfo _canvasInfoField;
        private static PropertyInfo _canvasInfoProp;

        public static GameV2 Game => GetCoreProperty<GameV2>(ref _gameProp, "Game");

        public static OverlayWindow OverlayWindow => GetCoreProperty<OverlayWindow>(ref _overlayProp, "Overlay");

        public static MainWindow MainWindow => GetCoreProperty<MainWindow>(ref _mainWindowProp, "MainWindow");

        public static Canvas OverlayCanvas
        {
            get
            {
                var overlay = OverlayWindow;
                if (overlay == null)
                    return null;

                var overlayType = overlay.GetType();
                if (_canvasInfoField == null && _canvasInfoProp == null)
                {
                    _canvasInfoField = overlayType.GetField("CanvasInfo", InstanceFlags);
                    if (_canvasInfoField == null)
                        _canvasInfoProp = overlayType.GetProperty("CanvasInfo", InstanceFlags);
                }

                if (_canvasInfoField != null)
                    return _canvasInfoField.GetValue(overlay) as Canvas;

                return _canvasInfoProp?.GetValue(overlay, null) as Canvas;
            }
        }

        private static T GetCoreProperty<T>(ref PropertyInfo cachedProp, string propertyName) where T : class
        {
            var prop = cachedProp;
            if (prop == null)
            {
                var coreType = ResolveHdtCoreType();
                if (coreType == null)
                    return null;

                prop = coreType.GetProperty(propertyName, StaticFlags);
                cachedProp = prop;
            }

            return prop?.GetValue(null, null) as T;
        }

        private static Type ResolveHdtCoreType()
        {
            if (_hdtCoreType != null)
                return _hdtCoreType;

            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (var i = 0; i < assemblies.Length; i++)
            {
                try
                {
                    var asm = assemblies[i];
                    if (string.Equals(asm.GetName().Name, "HearthstoneDeckTracker", StringComparison.OrdinalIgnoreCase))
                    {
                        var core = asm.GetType("Hearthstone_Deck_Tracker.Core", throwOnError: false);
                        if (core != null)
                        {
                            _hdtCoreType = core;
                            return core;
                        }
                    }
                }
                catch
                {
                    // Ignore dynamic assemblies.
                }
            }

            return null;
        }
    }
}
