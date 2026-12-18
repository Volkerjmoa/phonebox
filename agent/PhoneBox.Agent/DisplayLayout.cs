using System.Text.RegularExpressions;

namespace PhoneBox.Agent;

/// <summary>One display's place on the desktop, in the coordinates the pointer uses there.</summary>
public readonly record struct DisplayRect(int X, int Y, int Width, int Height);

/// <summary>The displays the Camera widget captures and points at: 1 is the main one, 0 the whole desktop.</summary>
public static partial class DisplayLayout
{
    internal static Func<IReadOnlyList<DisplayRect>>? Fake;

    public static IReadOnlyList<DisplayRect> All()
    {
        if (Fake is not null) return Fake();
        try { return Native(); }
        catch (Exception) { return []; }
    }

    /// <summary>Null when that display is gone.</summary>
    public static DisplayRect? Area(int display)
    {
        var all = All();
        if (display == 0) return Union(all);
        return display >= 1 && display <= all.Count ? all[display - 1] : null;
    }

    internal static DisplayRect? Union(IReadOnlyList<DisplayRect> all)
    {
        if (all.Count == 0) return null;
        int left = all.Min(d => d.X), top = all.Min(d => d.Y);
        int right = all.Max(d => d.X + d.Width), bottom = all.Max(d => d.Y + d.Height);
        return new DisplayRect(left, top, right - left, bottom - top);
    }

    /// <summary>x and y run from 0 to 1 across the area.</summary>
    internal static (int X, int Y) Point(DisplayRect area, double x, double y) =>
        (area.X + (int)Math.Round(Math.Clamp(x, 0, 1) * Math.Max(area.Width - 1, 0)),
         area.Y + (int)Math.Round(Math.Clamp(y, 0, 1) * Math.Max(area.Height - 1, 0)));

    /// <summary>The main display first, then left to right and top to bottom.</summary>
    internal static List<DisplayRect> Order(IEnumerable<(DisplayRect Rect, bool Main)> displays) =>
        [.. displays.OrderByDescending(d => d.Main).ThenBy(d => d.Rect.X).ThenBy(d => d.Rect.Y).Select(d => d.Rect)];

    // xrandr --listmonitors: " 0: +*DP-1 2560/597x1440/336+0+0  DP-1"; the star marks the primary
    internal static List<DisplayRect> ParseXrandr(string output) => Order(XrandrLine().Matches(output).Select(m => (
        new DisplayRect(int.Parse(m.Groups["x"].Value), int.Parse(m.Groups["y"].Value), int.Parse(m.Groups["w"].Value), int.Parse(m.Groups["h"].Value)),
        m.Groups["main"].Success)));

    [GeneratedRegex(@"^\s*\d+:\s+\+?(?<main>\*)?\S+\s+(?<w>\d+)/\d+x(?<h>\d+)/\d+\+(?<x>-?\d+)\+(?<y>-?\d+)", RegexOptions.Multiline)]
    private static partial Regex XrandrLine();

#if !WINDOWS
    internal static int? CaptureOutput(DisplayRect area) => null;

    private static IReadOnlyList<DisplayRect> Native()
    {
        if (OperatingSystem.IsMacOS()) return MacMouse.DisplayRects();
        return Sh.RunWithTimeout(3000, "xrandr", "--listmonitors") is { } output ? ParseXrandr(output) : [];
    }
#endif
}
