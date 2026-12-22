using System;
using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace AiSniProxy.App.Views;

public sealed class LevelToBrushConverter : IValueConverter
{
    public static readonly LevelToBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value switch
        {
            "ERROR" => new SolidColorBrush(Color.Parse("#FF6B78")),
            "WARN" => new SolidColorBrush(Color.Parse("#FFB454")),
            _ => new SolidColorBrush(Color.Parse("#98A1B3")),
        };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => BindingOperations.DoNothing;
}
