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

/// <summary>
/// Opacity for an activity lamp: bright while the thing it watches is happening,
/// nearly invisible when it is idle.
/// <para>
/// Dimming rather than hiding keeps the lamp in place, so the row does not
/// reflow when traffic starts and a sysop can tell where to look before the
/// first frame arrives.
/// </para>
/// </summary>
public sealed class BoolToOpacityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? 1.0 : 0.14;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// True when an index equals the converter parameter.
/// <para>
/// Used to show exactly one table at a time from the summary tiles that
/// replaced the tab strip, and to mark the tile that is currently open.
/// </para>
/// </summary>
public sealed class IndexMatchConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int index
        && parameter is not null
        && int.TryParse(parameter.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int target)
        && index == target;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Colours a configuration diagnostic by how serious it is.
/// <para>
/// The warnings view is read line by line rather than scanned like a table, so
/// the severity has to be legible as text: red for an error, amber for a
/// warning, and plain grey for something that is merely being reported.
/// </para>
/// </summary>
public sealed class SeverityBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush Info = new(Color.Parse("#8A9199"));
    private static readonly SolidColorBrush Warning = new(Color.Parse("#D1A85F"));
    private static readonly SolidColorBrush Error = new(Color.Parse("#D16B6B"));

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() switch
        {
            "Error" => Error,
            "Warning" => Warning,
            _ => Info,
        };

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
