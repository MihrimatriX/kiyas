using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;

namespace Kiyas.App.Controls;

/// <summary>Seçim düğmelerini bir değere bağlar: değer parametreye eşitse seçili.</summary>
public sealed class IsValue : IValueConverter
{
    public static readonly IsValue Converter = new();
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value, Match(parameter, value?.GetType()));
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? Match(parameter, targetType) : BindingOperations.DoNothing;

    private static object? Match(object? parameter, Type? type) => parameter switch
    {
        string s when type == typeof(int) => int.Parse(s, CultureInfo.InvariantCulture),
        string s when type == typeof(double) => double.Parse(s, CultureInfo.InvariantCulture),
        _ => parameter,
    };
}
