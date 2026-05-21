using System;
using System.ComponentModel;
using Microsoft.VisualStudio.Utilities.UnifiedSettings;
using StatisticsParser.Core.Parsing;

namespace StatisticsParser.Vsix.Options
{
    public enum LanguageOption
    {
        Auto = 0,
        English = 1,
        Spanish = 2,
        Italian = 3,
    }

    public enum TempTableNameMode
    {
        [Description("Do not change names")]
        DoNotChange = 0,

        [Description("Shorten names")]
        Shorten = 1,

        [Description("Query names")]
        QueryName = 2,
    }

    public enum FontSizeOption
    {
        Small = 0,
        Normal = 1,
        Large = 2,
        ExtraLarge = 3,
    }

    // Cache populated from the Unified Settings store. The earlier BaseOptionModel<T> approach
    // wrote to Microsoft.VisualStudio.Settings.SettingsStore — a different store from the one
    // SSMS's Tools > Options page binds to via registration.json — so user changes never reached
    // the read-sites here regardless of the migration mode. Reading directly from ISettingsReader
    // is the canonical SSMS 22 / VS 2026 pattern (cf. Hadr.registration.json, which also has no
    // migration block).
    public static class StatisticsParserOptions
    {
        public const string LanguageMoniker = "statisticsParser.language";
        public const string ConvertCompletionTimeToLocalTimeMoniker = "statisticsParser.convertCompletionTimeToLocalTime";
        public const string TempTableNamesMoniker = "statisticsParser.tempTableNamesMode";
        public const string FontSizeMoniker = "statisticsParser.fontSize";
        public const string SuppressZeroColumnsMoniker = "statisticsParser.suppressZeroColumns";
        public const string BandedRowsMoniker = "statisticsParser.bandedRows";
        public const string CheckForUpdatesMoniker = "statisticsParser.checkForUpdates";

        // Initial values match registration.json defaults so reads before the first Refresh()
        // (e.g. a render that races package init) still produce sensible output.
        public static LanguageOption Language = LanguageOption.Auto;
        public static bool ConvertCompletionTimeToLocalTime;
        public static TempTableNameMode TempTableNames = TempTableNameMode.QueryName;
        public static FontSizeOption FontSize = FontSizeOption.Normal;
        public static bool SuppressZeroColumns = true;
        public static bool BandedRows = true;
        public static bool CheckForUpdates = true;

        public static double ScaleFactor(FontSizeOption option)
        {
            switch (option)
            {
                case FontSizeOption.Small: return 0.85;
                case FontSizeOption.Large: return 1.25;
                case FontSizeOption.ExtraLarge: return 1.5;
                default: return 1.0;
            }
        }

        // GetValueOrThrow returns the registration.json default when no user value is persisted,
        // and only throws on schema mismatch / unregistered moniker — both of which are bugs in
        // this code, not runtime conditions.
        // Resolves the ParserLanguage to parse a given Messages text with: a fixed user choice
        // when set, otherwise auto-detection from the text itself.
        public static ParserLanguage ResolveLanguage(string text)
        {
            switch (Language)
            {
                case LanguageOption.English: return ParserLanguage.English;
                case LanguageOption.Spanish: return ParserLanguage.Spanish;
                case LanguageOption.Italian: return ParserLanguage.Italian;
                case LanguageOption.Auto:
                default: return ParserLanguage.Detect(text);
            }
        }

        public static void Refresh(ISettingsReader reader)
        {
            var rawLang = reader.GetValueOrThrow<string>(LanguageMoniker);
            Language =
                string.Equals(rawLang, "en", StringComparison.OrdinalIgnoreCase) ? LanguageOption.English :
                string.Equals(rawLang, "es", StringComparison.OrdinalIgnoreCase) ? LanguageOption.Spanish :
                string.Equals(rawLang, "it", StringComparison.OrdinalIgnoreCase) ? LanguageOption.Italian :
                LanguageOption.Auto;

            ConvertCompletionTimeToLocalTime =
                reader.GetValueOrThrow<bool>(ConvertCompletionTimeToLocalTimeMoniker);

            var raw = reader.GetValueOrThrow<string>(TempTableNamesMoniker);
            TempTableNames =
                string.Equals(raw, "shorten",   StringComparison.OrdinalIgnoreCase) ? TempTableNameMode.Shorten   :
                string.Equals(raw, "queryName", StringComparison.OrdinalIgnoreCase) ? TempTableNameMode.QueryName :
                TempTableNameMode.DoNotChange;

            var rawFont = reader.GetValueOrThrow<string>(FontSizeMoniker);
            FontSize =
                string.Equals(rawFont, "small",      StringComparison.OrdinalIgnoreCase) ? FontSizeOption.Small      :
                string.Equals(rawFont, "large",      StringComparison.OrdinalIgnoreCase) ? FontSizeOption.Large      :
                string.Equals(rawFont, "extraLarge", StringComparison.OrdinalIgnoreCase) ? FontSizeOption.ExtraLarge :
                FontSizeOption.Normal;

            SuppressZeroColumns = reader.GetValueOrThrow<bool>(SuppressZeroColumnsMoniker);

            BandedRows = reader.GetValueOrThrow<bool>(BandedRowsMoniker);

            CheckForUpdates = reader.GetValueOrThrow<bool>(CheckForUpdatesMoniker);
        }
    }
}
