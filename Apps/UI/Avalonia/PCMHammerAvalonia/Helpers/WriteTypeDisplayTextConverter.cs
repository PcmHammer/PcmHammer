using System;
using System.Globalization;
using Avalonia.Data.Converters;
using PcmHacking;

namespace PCMHammerAvalonia.Helpers;

public class WriteTypeDisplayTextConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value == null)
            return string.Empty;

        // The shared labels, so both apps name each operation the same way.
        return value is WriteType writeType ? OperationOptions.Label(writeType) : value.ToString();
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}