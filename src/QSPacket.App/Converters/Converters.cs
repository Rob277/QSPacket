using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Converters;

/// <summary>
/// Colours a console line by its kind.
/// <para>
/// Done in a converter rather than with XAML style classes because the line
/// kind arrives as data. A wrong-looking console is worse than no console: a
/// sysop scanning output needs warnings to stand out from ordinary text without
/// having to read every line.
/// </para>
/// </summary>
public sealed class ConsoleLineBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Info = new(Color.Parse("#8A9199"));
    private static readonly SolidColorBrush Command = new(Color.Parse("#4FA3D1"));
    private static readonly SolidColorBrush Output = new(Color.Parse("#D8DBE0"));
    private static readonly SolidColorBrush Warning = new(Color.Parse("#D1A85F"));
    private static readonly SolidColorBrush Error = new(Color.Parse("#D16B6B"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ConsoleLineKind kind
            ? kind switch
            {
                ConsoleLineKind.Command => Command,
                ConsoleLineKind.Output => Output,
                ConsoleLineKind.Warning => Warning,
                ConsoleLineKind.Error => Error,
                _ => Info,
            }
            : Output;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// A port's state dot: green when up, red when down.
/// <para>
/// The dot is the one thing a sysop should be able to read at a glance from
/// across the room, so it carries real meaning rather than decoration.
/// </para>
/// </summary>
public sealed class BoolToStateBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Up = new(Color.Parse("#5FB878"));
    private static readonly SolidColorBrush Down = new(Color.Parse("#D16B6B"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Up : Down;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>True when the value is a warning or an error.</summary>
public sealed class IsProblemConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ConsoleLineKind.Warning or ConsoleLineKind.Error;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
