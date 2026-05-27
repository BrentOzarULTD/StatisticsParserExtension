using System.Globalization;
using StatisticsParser.Core.Parsing;

namespace StatisticsParser.Vsix.Controls.Formatting
{
    internal static class NumberFormatHelper
    {
        // Cloned from the invariant culture so group sizes / minus signs stay stable regardless
        // of the SSMS UI locale; only the grouping and decimal separators follow the parsed
        // language (English "1,234.5" vs. Spanish/Italian "1.234,5").
        public static NumberFormatInfo NumberFormatFor(ParserLanguage lang)
        {
            var nfi = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
            nfi.NumberGroupSeparator = lang.NumberFormat.ThousandSeparator;
            nfi.NumberDecimalSeparator = lang.NumberFormat.DecimalSeparator;
            return nfi;
        }
    }
}
