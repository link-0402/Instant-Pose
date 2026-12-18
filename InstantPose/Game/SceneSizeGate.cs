namespace InstantPose.Game;

/// <summary>
/// Holds post-processing off for the first tick after the DLSS render size changes.
/// The depth scale is sampled on the framework thread and the render thread can still be
/// drawing a frame at the old size, so that one frame would read depth with the wrong
/// sub-rect. A flip happens on GPose entry and exit; skipping one frame there is unseen.
/// </summary>
public sealed class SceneSizeGate
{
    private uint lastWidth;
    private uint lastHeight;

    /// <summary>True when this tick's size matches the previous tick's, so drawing is safe.</summary>
    public bool Settled(uint width, uint height)
    {
        var settled = width == lastWidth && height == lastHeight;
        lastWidth = width;
        lastHeight = height;
        return settled;
    }

    /// <summary>Forgets the last size, so the next tick after a restart counts as a change.</summary>
    public void Reset()
    {
        lastWidth = 0;
        lastHeight = 0;
    }
}
