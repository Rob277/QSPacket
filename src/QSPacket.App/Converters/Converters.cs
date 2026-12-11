using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Converters;

/// <summary>
/// Palette brushes for the converters below.
/// <para>
/// Looked up on every call rather than cached: a theme change has to repaint
/// the lamps without a restart, and a cached brush would keep the old colour.
/// The fallback is the shipped palette, which is what a unit test with no
/// application resources gets.
/// </para>
/// </summary>
internal static class ThemedBrushes
{
    public static IBrush Get(string key, string fallback) =>
        Avalonia.Application.Current?.Resources.TryGetValue(key, out object? value) == true
        && value is IBrush brush
            ? brush
            : new SolidColorBrush(Color.Parse(fallback));
}

/// <summary>
/// A state lamp: green when up, grey when off, red only when a thing that was
/// expected has failed.
/// <para>
/// The dot is the one thing a sysop should be able to read at a glance from
/// across the room, so it carries real meaning rather than decoration. Red is
/// kept for faults, so a station that is simply switched off does not wear the
/// colour reserved for trouble.
/// </para>
/// </summary>
public sealed class StateBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is LampState state
            ? StateBrush(state)
            : ThemedBrushes.Get("MutedBrush", "#8A9199");

    public static IBrush StateBrush(LampState state) => state switch
    {
        LampState.Up => ThemedBrushes.Get("UpBrush", "#5FB878"),
        LampState.Fault => ThemedBrushes.Get("DownBrush", "#D16B6B"),
        _ => ThemedBrushes.Get("MutedBrush", "#8A9199"),
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// A fault reads as a square and every other state as a round dot.
/// <para>
/// Shape carries the state where colour cannot: in the red Night theme, or for
/// a sysop who cannot tell red from amber, the square is the difference between
/// a fault and a warning.
/// </para>
/// </summary>
public sealed class MarkerShapeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value switch
        {
            LampState.Fault => new CornerRadius(0),
            string word when word.Equals("error", StringComparison.OrdinalIgnoreCase) => new CornerRadius(0),
            _ => new CornerRadius(4),
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// True when a string matches the converter parameter, ignoring case.
/// <para>
/// Used to show one Setup section at a time from the section list, so the
/// window's view holds the same names the deep links and the search use.
/// </para>
/// </summary>
public sealed class StringMatchConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text
        && parameter is string wanted
        && string.Equals(text, wanted, StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// The fill of a state lamp: solid when up, clear when not, so a lamp has a
/// shape as well as a colour. The stroke still carries the state brush, so a
/// down lamp reads as a ring and an up lamp as a filled dot.
/// </summary>
public sealed class StateFillConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is LampState state ? Fill(state) : Brushes.Transparent;

    /// <summary>Solid only when up, so a lamp that is off or failed is a ring.</summary>
    public static IBrush Fill(LampState state) =>
        state == LampState.Up ? StateBrushConverter.StateBrush(LampState.Up) : Brushes.Transparent;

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
/// <summary>
/// Turns a palette key chosen in code into the brush in use.
/// <para>
/// A tab's state is decided in the view model, but the colour belongs to the
/// theme, so a theme change recolours the tabs with everything else and no hex
/// value ends up in the view.
/// </para>
/// </summary>
public sealed class PaletteBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        ThemedBrushes.Get(value as string ?? "", "#8A9199");

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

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
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() switch
        {
            "Error" => ThemedBrushes.Get("DownBrush", "#D16B6B"),
            "Warning" => ThemedBrushes.Get("WarnBrush", "#D1A85F"),
            _ => ThemedBrushes.Get("MutedBrush", "#8A9199"),
        };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// The first value divided by the second: the room a scaled layout has, in its
/// own units.
/// <para>
/// The layout transform measures its child with the window's width and then
/// scales it. At a text size above 100% that lets the child take more than the
/// window holds, so its right edge is drawn off the window. A maximum width of
/// the viewport divided by the scale keeps the scaled content inside the window
/// without stopping it from filling a larger window.
/// </para>
/// </summary>
public sealed class ScaleDivideConverter : IMultiValueConverter
{
    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count < 2
            || values[0] is not double size
            || values[1] is not double scale
            || scale <= 0
            || double.IsNaN(size))
        {
            return double.PositiveInfinity;
        }

        return size / scale;
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// The room a scaled layout has, in its own units, but never less than the
/// design's floor: viewport divided by scale, held at or above the floor.
/// <para>
/// The page takes exactly the window's height, so a workspace with its own
/// scroll pane (the console) is bounded and scrolls inside itself instead of
/// growing the page. Below the floor there is not enough room to lay the design
/// out, and the page keeps the floor so the window's scroll viewer takes over.
/// </para>
/// </summary>
public sealed class ScaleFloorConverter : IMultiValueConverter
{
    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count < 3
            || values[0] is not double size
            || values[1] is not double scale
            || values[2] is not double floor
            || scale <= 0
            || double.IsNaN(size))
        {
            return double.PositiveInfinity;
        }

        return Math.Max(size / scale, floor);
    }

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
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
