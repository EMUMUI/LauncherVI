using System;

namespace LauncherVI;

internal readonly record struct LauncherWindowRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

internal enum LauncherSizingEdge
{
    Left = 1, Right, Top, TopLeft, TopRight, Bottom, BottomLeft, BottomRight
}

internal static class LauncherWindowGeometry
{
    internal const int MinimumWidth = 1280;
    private const int RatioWidth = 16;

    internal static int MinimumHeight(int ratioHeight) => HeightForWidth(MinimumWidth, ratioHeight);

    internal static bool IsCompatibleMonitor(int pixelWidth, int pixelHeight)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0)
            return false;

        return IsNearRatio(pixelWidth, pixelHeight, 9) || IsNearRatio(pixelWidth, pixelHeight, 10);
    }

    internal static LauncherWindowRect ConstrainDrag(LauncherWindowRect proposed, LauncherWindowRect anchor,
        LauncherSizingEdge edge, int ratioHeight)
    {
        bool horizontalOnly = edge is LauncherSizingEdge.Left or LauncherSizingEdge.Right;
        bool verticalOnly = edge is LauncherSizingEdge.Top or LauncherSizingEdge.Bottom;
        int width = Math.Max(0, proposed.Width);
        int height = Math.Max(0, proposed.Height);

        if (verticalOnly)
        {
            height = Math.Max(height, MinimumHeight(ratioHeight));
            width = RoundDivide((long)height * RatioWidth, ratioHeight);
        }
        else
        {
            // Project the pointer's two axes onto the ratio line for corner drags.
            if (!horizontalOnly)
                width = RoundDivide(RatioWidth * ((long)width * RatioWidth + (long)height * ratioHeight),
                    RatioWidth * RatioWidth + ratioHeight * ratioHeight);

            width = Math.Max(width, MinimumWidth);
            height = HeightForWidth(width, ratioHeight);
        }

        // Single-edge drags keep the other axis centered on the original rectangle.
        int left = verticalOnly ? anchor.Left + (anchor.Width - width) / 2
            : edge is LauncherSizingEdge.Left or LauncherSizingEdge.TopLeft or LauncherSizingEdge.BottomLeft
                ? proposed.Right - width : proposed.Left;
        int top = horizontalOnly ? anchor.Top + (anchor.Height - height) / 2
            : edge is LauncherSizingEdge.Top or LauncherSizingEdge.TopLeft or LauncherSizingEdge.TopRight
                ? proposed.Bottom - height : proposed.Top;

        return new(left, top, left + width, top + height);
    }

    internal static LauncherWindowRect FitWidth(LauncherWindowRect current, LauncherWindowRect? workArea,
        int desiredWidth, int ratioHeight)
    {
        int width = Math.Max(desiredWidth, MinimumWidth);
        int left = current.Left;
        int top = current.Top;

        if (workArea is { Width: > 0, Height: > 0 } work)
        {
            // Largest width whose rounded height fits. The physical minimum takes precedence.
            int widthFromHeight = (int)(((long)work.Height * RatioWidth + RatioWidth / 2 - 1) / ratioHeight);
            width = Math.Max(MinimumWidth, Math.Min(width, Math.Min(work.Width, widthFromHeight)));
            left = Math.Clamp(left, work.Left, Math.Max(work.Left, work.Right - width));
            top = Math.Clamp(top, work.Top, Math.Max(work.Top, work.Bottom - HeightForWidth(width, ratioHeight)));
        }

        return new(left, top, left + width, top + HeightForWidth(width, ratioHeight));
    }

    private static bool IsNearRatio(int width, int height, int ratioHeight) =>
        Math.Abs((long)height * RatioWidth - (long)width * ratioHeight) <= RatioWidth;

    private static int HeightForWidth(int width, int ratioHeight) => RoundDivide((long)width * ratioHeight, RatioWidth);

    private static int RoundDivide(long numerator, int denominator) => (int)((numerator + denominator / 2) / denominator);
}
