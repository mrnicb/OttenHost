namespace OttenHost.Core;

public readonly record struct RectBounds(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>
/// Clamps saved window bounds against currently active monitor work areas so windows never open off-screen.
/// </summary>
public static class WindowPlacementHelper
{
    public static RectBounds ClampToVirtualWorkArea(
        RectBounds saved,
        IReadOnlyList<RectBounds> screens,
        RectBounds primaryWorkArea,
        double minWidth = 1040,
        double minHeight = 660)
    {
        var maxW = Math.Max(minWidth, primaryWorkArea.Width);
        var maxH = Math.Max(minHeight, primaryWorkArea.Height);

        var width = double.IsFinite(saved.Width) && saved.Width > 0
            ? Math.Clamp(saved.Width, minWidth, maxW)
            : Math.Min(1360, maxW);
        var height = double.IsFinite(saved.Height) && saved.Height > 0
            ? Math.Clamp(saved.Height, minHeight, maxH)
            : Math.Min(840, maxH);

        var left = double.IsFinite(saved.Left) ? saved.Left : primaryWorkArea.Left + Math.Max(0, (primaryWorkArea.Width - width) / 2.0);
        var top = double.IsFinite(saved.Top) ? saved.Top : primaryWorkArea.Top + Math.Max(0, (primaryWorkArea.Height - height) / 2.0);

        var candidate = new RectBounds(left, top, width, height);
        if (HasVisibleTitleBarIntersection(candidate, screens))
            return candidate;

        // Disconnected monitor or off-screen coordinates: center safely on primary monitor
        var centeredLeft = primaryWorkArea.Left + Math.Max(0, (primaryWorkArea.Width - width) / 2.0);
        var centeredTop = primaryWorkArea.Top + Math.Max(0, (primaryWorkArea.Height - height) / 2.0);
        return new RectBounds(centeredLeft, centeredTop, width, height);
    }

    private static bool HasVisibleTitleBarIntersection(RectBounds window, IReadOnlyList<RectBounds> screens)
    {
        if (screens.Count == 0)
            return false;

        foreach (var screen in screens)
        {
            var interLeft = Math.Max(window.Left, screen.Left);
            var interTop = Math.Max(window.Top, screen.Top);
            var interRight = Math.Min(window.Right, screen.Right);
            var interBottom = Math.Min(window.Bottom, screen.Bottom);

            var interWidth = interRight - interLeft;
            var interHeight = interBottom - interTop;
            var titleBarVisible = window.Top >= screen.Top - 24 && window.Top <= screen.Bottom - 40;

            if (interWidth >= 120 && interHeight >= 80 && titleBarVisible)
                return true;
        }

        return false;
    }
}
