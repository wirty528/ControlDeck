namespace ControlDeck.Core.Models;

public sealed record DisplayMonitorInfo(
    int Number,
    bool IsPrimary,
    int Left,
    int Top,
    int Width,
    int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;
    public string ResolutionText => $"{Width}×{Height}";
}

public sealed record WorkspaceWindowInfo(
    nint Handle,
    int ProcessId,
    string ProcessName,
    string ShortTitle,
    string FullTitle,
    int Left,
    int Top,
    int Width,
    int Height,
    bool IsMaximized,
    int ZOrder);

public sealed record WorkspaceMapSnapshot(
    IReadOnlyList<DisplayMonitorInfo> Monitors,
    IReadOnlyList<WorkspaceWindowInfo> Windows);

/// <summary>
/// Projects virtual desktop coordinates (including negative coordinates for monitors above/left of primary)
/// onto a compact UI Canvas and maps drag coordinates back to real desktop pixels.
/// </summary>
public readonly record struct WorkspaceMapProjection(
    double MinX,
    double MinY,
    double Scale,
    double OffsetX,
    double OffsetY)
{
    public static WorkspaceMapProjection Fit(
        IReadOnlyList<DisplayMonitorInfo> monitors,
        double canvasWidth,
        double canvasHeight,
        double padding = 10)
    {
        if (monitors.Count == 0 || canvasWidth <= padding * 2 || canvasHeight <= padding * 2)
            return new WorkspaceMapProjection(0, 0, 1, padding, padding);

        double minX = monitors.Min(static m => m.Left);
        double minY = monitors.Min(static m => m.Top);
        double maxX = monitors.Max(static m => m.Right);
        double maxY = monitors.Max(static m => m.Bottom);

        double worldW = Math.Max(1, maxX - minX);
        double worldH = Math.Max(1, maxY - minY);

        double availW = canvasWidth - padding * 2;
        double availH = canvasHeight - padding * 2;

        double scale = Math.Min(availW / worldW, availH / worldH);
        double scaledW = worldW * scale;
        double scaledH = worldH * scale;

        double offsetX = padding + (availW - scaledW) / 2.0;
        double offsetY = padding + (availH - scaledH) / 2.0;

        return new WorkspaceMapProjection(minX, minY, scale, offsetX, offsetY);
    }

    public (double X, double Y, double W, double H) ToCanvasRect(int left, int top, int width, int height)
        => (
            OffsetX + (left - MinX) * Scale,
            OffsetY + (top - MinY) * Scale,
            Math.Max(1, width * Scale),
            Math.Max(1, height * Scale)
        );

    public (int DesktopX, int DesktopY) ToDesktopPoint(double canvasX, double canvasY)
        => (
            (int)Math.Round(MinX + (canvasX - OffsetX) / Scale),
            (int)Math.Round(MinY + (canvasY - OffsetY) / Scale)
        );
}
