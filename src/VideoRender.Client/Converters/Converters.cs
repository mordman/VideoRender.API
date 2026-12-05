using System.Globalization;

namespace VideoRender.Client.Converters;

/// <summary>int (0–100) -> double (0.0–1.0) для ProgressBar.Progress.</summary>
public class ProgressToDoubleConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int percent) return Math.Clamp(percent, 0, 100) / 100.0;
        if (value is double d) return Math.Clamp(d, 0, 100) / 100.0;
        return 0.0;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is double progress) return (int)Math.Clamp(progress * 100, 0, 100);
        return 0;
    }
}

/// <summary>null -> false, не-null -> true (для IsEnabled кнопок результата).</summary>
public class IsNotNullConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => !string.IsNullOrWhiteSpace(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>bool -> строка; ConverterParameter: 'trueText|falseText'.</summary>
public class BoolToStringConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string texts = parameter as string ?? "True|False";
        string[] parts = texts.Split('|');
        return (value is true) ? parts[0] : (parts.Length > 1 ? parts[1] : parts[0]);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Инверсия bool. ConverterParameter='false' — ConvertBack-совместимость не требуется.</summary>
public class InvertedBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is not true;
}

/// <summary>HTML-строка -> HtmlWebViewSource для WebView (предпросмотр страницы рендера).</summary>
public class StringToHtmlWebViewSourceConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => new HtmlWebViewSource { Html = value as string ?? string.Empty };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>bool -> Brush; ConverterParameter: '#greenHex|#redHex'.</summary>
public class BoolToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string colors = parameter as string ?? "#34C759|#FF3B30";
        string[] parts = colors.Split('|');
        string hex = value is true ? parts[0] : (parts.Length > 1 ? parts[1] : parts[0]);
        return new SolidColorBrush(Color.FromArgb(hex));
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
