using InstantPose.Camera;

namespace InstantPose.Windows;

/// <summary>
/// The composition guides' preference (<see cref="GuideSettings"/>, saved in the configuration) and their toggle key, shared by the camera
/// editor's Guides section, the overlay that draws them (<see cref="PosingOverlay"/>) and the Bridge tool. Reached through
/// <see cref="FreeCameraKeys.Guides"/>, which all three already hold and whose framework tick reads the key. The settings are read through
/// the configuration each time, since a Bridge test's release puts a copy in its place.
/// </summary>
internal sealed class CameraGuides(Configuration config, Action save)
{
    private bool keyHeld;

    public GuideSettings Settings => config.Guides;

    /// <summary>Saves the settings after a change (skipped while a Bridge test holds them).</summary>
    public void Save() => save();

    /// <summary>Shows or hides the guides, saved. What it did, for the Bridge.</summary>
    public string Toggle()
    {
        config.Guides.Show = !config.Guides.Show;
        save();
        return config.Guides.Show ? "Guides shown." : "Guides hidden.";
    }

    /// <summary>One framework tick of the toggle key: <paramref name="down"/> (bound, its modifiers held, ours to take); a press toggles once.</summary>
    public void Key(bool down)
    {
        if (down && !keyHeld)
            Toggle();
        keyHeld = down;
    }
}
