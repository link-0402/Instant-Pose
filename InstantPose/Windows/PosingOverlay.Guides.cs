using System.Numerics;
using Dalamud.Bindings.ImGui;
using InstantPose.Camera;

namespace InstantPose.Windows;

/// <summary>
/// The composition guides (<see cref="CameraGuides"/>) over the game view: in GPose with their switch on, whether or not the posing window is
/// open, behind the bones, lights and gizmos. The aspect mask's bands are dimmed, then the guides switched on are drawn as thin lines inside its
/// frame (<see cref="CompositionGuides"/>). They hide with the other windows (a cutscene's hide, Dalamud's UI hide).
/// </summary>
internal sealed partial class PosingOverlay
{
    /// <summary>Whether the overlay draws the guides: in GPose, with their switch on.</summary>
    public bool GuidesWanted => editor.Session.GPose.IsGPosing && window.FreeKeys?.Guides.Settings.Show == true;

    /// <summary>The ImGui frame the guides last drew on, -1 before the first.</summary>
    public int GuidesDrawnFrame { get; private set; } = -1;

    private void DrawGuides()
    {
        if (!GuidesWanted)
            return;
        var settings = window.FreeKeys!.Guides.Settings;
        var viewport = ImGui.GetMainViewport();
        if (CompositionGuides.Frame(viewport.Size, settings.Aspect) is not { } frame)
            return;
        GuidesDrawnFrame = ImGui.GetFrameCount();
        var drawList = ImGui.GetWindowDrawList();
        var origin = viewport.Pos;
        var dim = ImGui.GetColorU32(new Vector4(0, 0, 0, Math.Clamp(settings.MaskOpacity, 0, 1)));
        foreach (var band in CompositionGuides.Mask(viewport.Size, frame))
            drawList.AddRectFilled(origin + band.Min, origin + band.Max, dim);
        var colour = ImGui.GetColorU32(new Vector4(settings.Colour, Math.Clamp(settings.LineOpacity, 0, 1)));
        var thickness = Scaled(1);
        foreach (var (a, b) in CompositionGuides.Lines(frame, settings))
            drawList.AddLine(origin + a, origin + b, colour, thickness);
        if (!settings.Spiral)
            return;
        foreach (var point in CompositionGuides.Spiral(frame, settings.SpiralOrientation))
            drawList.PathLineTo(origin + point);
        drawList.PathStroke(colour, ImDrawFlags.None, thickness);
    }
}
