using System;
using System.Globalization;

namespace HdtPluginLoader.Core
{
    public static class AppLocalization
    {
        private static bool _isRussian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            .Equals("ru", StringComparison.OrdinalIgnoreCase);

        public static bool IsRussian => _isRussian;

        public static void ApplyLanguage(string languageSetting)
        {
            if (string.Equals(languageSetting, "ru", StringComparison.OrdinalIgnoreCase))
            {
                _isRussian = true;
            }
            else if (string.Equals(languageSetting, "en", StringComparison.OrdinalIgnoreCase))
            {
                _isRussian = false;
            }
            else
            {
                _isRussian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
                    .Equals("ru", StringComparison.OrdinalIgnoreCase);
            }
        }

        public static string T(string ru, string en) => _isRussian ? ru : en;
    }
}
