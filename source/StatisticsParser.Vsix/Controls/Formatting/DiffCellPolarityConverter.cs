using System;
using System.Globalization;
using System.Windows.Data;
using StatisticsParser.Core.Comparison;

namespace StatisticsParser.Vsix.Controls.Formatting
{
    // MultiValue converter that returns a polarity tag string used by DataTrigger style switches.
    // Inputs: [0]=Delta (int? or double?), [1]=LowerIsBetter (bool), [2]=Presence (DiffPresence)
    // Outputs: "better" | "worse" | "neutral" | "new" | "removed"
    internal sealed class DiffCellPolarityConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values == null || values.Length < 3) return "neutral";

            var delta = values[0];
            var lowerIsBetter = values[1] is bool b && b;
            var presence = values[2] as DiffPresence? ?? DiffPresence.BothMatched;

            if (presence == DiffPresence.OnlyInNew) return "new";
            if (presence == DiffPresence.OnlyInBase) return "removed";

            double? d = null;
            if (delta is int i) d = i;
            else if (delta is double dd) d = dd;
            if (d == null) return "neutral";

            if (d.Value == 0) return "neutral";
            if (lowerIsBetter)
                return d.Value < 0 ? "better" : "worse";
            // Higher-is-better polarity (currently unused; reserved for future metrics).
            return d.Value > 0 ? "better" : "worse";
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
