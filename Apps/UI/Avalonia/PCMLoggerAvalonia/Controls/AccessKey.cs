using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace PCMLoggerAvalonia.Controls;

/// <summary>
/// Marks a letter of a button's text as its Alt-key shortcut by putting an underscore in front of the first
/// occurrence of the letter given as the converter parameter ("Connect" with "c" becomes "_Connect",
/// "Disconnect" becomes "Dis_connect"). For text that comes from the view model, which the phone layout uses
/// too: the phone has no keyboard, so the shared strings stay plain and only the desktop view adds the mark.
/// </summary>
public sealed class AccessKey : IValueConverter
{
    public static readonly AccessKey Converter = new();

    /// <summary>
    /// The text without its underscore marks, for the name that screen readers and UI automation use: they
    /// would otherwise read "_Connect". Gives nothing for content that is not text.
    /// </summary>
    public static readonly IValueConverter Plain = new PlainText();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string text = value as string ?? string.Empty;
        string key = parameter as string ?? string.Empty;
        if (key.Length == 0)
        {
            return text;
        }

        int index = text.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? text : text.Insert(index, "_");
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    private sealed class PlainText : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string text)
            {
                return null;
            }

            // "_x" marks a shortcut and "__" is a literal underscore.
            System.Text.StringBuilder plain = new();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '_' && i + 1 < text.Length)
                {
                    i++;
                }

                plain.Append(text[i]);
            }

            return plain.ToString();
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
