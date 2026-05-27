using System;
using System.Globalization;
using System.Windows.Data;

namespace StatisticsParser.Vsix.Controls.Formatting
{
    // WPF Binding.StringFormat resolves against ConverterCulture, which falls back to en-US
    // when unset — not the parsed language. This converter formats with the NumberFormatInfo
    // of the language the input was parsed in.
    internal sealed class IntegerThousandsConverter : IValueConverter
    {
        private readonly NumberFormatInfo _nfi;

        public IntegerThousandsConverter(NumberFormatInfo nfi) => _nfi = nfi;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is int i ? i.ToString("N0", _nfi) : value?.ToString();

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    // Same shape, signed: positive integers get a "+" prefix; negatives carry the locale's
    // minus sign from int.ToString("N0", nfi). Null/blank inputs produce empty strings.
    internal sealed class SignedIntegerThousandsConverter : IValueConverter
    {
        private readonly NumberFormatInfo _nfi;

        public SignedIntegerThousandsConverter(NumberFormatInfo nfi) => _nfi = nfi;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null) return string.Empty;
            if (value is int i)
            {
                var s = i.ToString("N0", _nfi);
                return i > 0 ? "+" + s : s;
            }
            return value.ToString();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    // Percent change: x.xx% with a sign prefix for non-negative values; blank for null.
    internal sealed class SignedPercentConverter : IValueConverter
    {
        private readonly NumberFormatInfo _nfi;

        public SignedPercentConverter(NumberFormatInfo nfi) => _nfi = nfi;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null) return string.Empty;
            if (value is double d)
            {
                var s = d.ToString("F2", _nfi) + "%";
                return d > 0 ? "+" + s : s;
            }
            return value.ToString();
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
