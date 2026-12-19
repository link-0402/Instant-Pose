using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// The light presets' game side, shared by the light editor and the Bridge tool: a light's record (one Instant Pose made, by its id, or a camera
/// light, by its slot) with its position relative to the anchor now, the camera presets' anchor (<see cref="CameraPresetActions.Anchor"/>: the
/// GPose target when tracked, else your GPose character), the store's save, and a preset loaded as a new light placed by the anchor now
/// (<see cref="LightList.Load"/>). A change with <c>persist</c> false (the Bridge's) goes to the store's unsaved copy. Framework thread only.
/// </summary>
internal sealed class LightPresetActions(PoseSession session, CameraPresetActions anchors)
{
    /// <summary>The anchor now, as the camera presets take it.</summary>
    public CameraAnchorSpot Anchor() => anchors.Anchor();

    /// <summary>
    /// The record of a light Instant Pose made (<paramref name="id"/>) or of the camera light in the slot (<paramref name="camera"/>, 0 to 2),
    /// named <paramref name="name"/> (trimmed), its position relative to the anchor now; on is the light's own switch for one made, whether it is
    /// drawn for a camera light. The record, or why not: no such light, or values a record can't hold.
    /// </summary>
    public (LightRecord? Record, string? Problem) Record(string name, int? id, int? camera)
    {
        bool visible;
        LightRead? read;
        string? gobo = null, fixture = null;
        if (id is { } light)
        {
            if (session.Lights.Find(light) is not { } view)
                return (null, $"There is no light {light}.");
            if (view.Studio)
                return (null, "This light belongs to the studio set. Clone it to save it as a preset.");
            if (view.Stage)
                return (null, "This light belongs to the stage. Clone it to save it as a preset.");
            read = session.Lights.Read(light);
            visible = !view.Hidden;
            gobo = view.Gobo;
            fixture = view.Fixture;
        }
        else
        {
            read = session.Lights.ReadCamera(camera ?? -1);
            visible = read?.Visible ?? false;
        }
        if (read is not { } now)
            return (null, "That light is gone.");
        var anchor = Anchor();
        var record = LightRecords.From(name.Trim(), now.Values, visible, anchor.Anchor, anchor.Spot, gobo, fixture);
        return LightRecords.Problem(record) is { } why ? (null, $"Couldn't save the light as a preset: {why}") : (record, null);
    }

    /// <summary>Saves the light as the preset <paramref name="name"/>, replacing one of that name, its position relative to the anchor now. The record, or why not.</summary>
    public (LightRecord? Record, string? Problem) Save(string name, int? id, int? camera, bool persist = true)
    {
        if (LightPresetStore.NameProblem(name) is { } bad)
            return (null, bad);
        var (record, problem) = Record(name, id, camera);
        if (record == null)
            return (null, problem);
        return session.LightPresets.Save(record, persist) is { } why ? (null, why) : (session.LightPresets.Find(record.Name), null);
    }

    /// <summary>
    /// Loads the preset <paramref name="name"/> as a new light placed by the anchor now (on or off as saved). The light (with a problem when it
    /// was made but couldn't be turned off), or why not, and the anchor it was placed by.
    /// </summary>
    public (LightView? Light, string? Problem, CameraAnchorSpot Anchor) Load(string name)
    {
        var anchor = Anchor();
        if (session.LightPresets.Find(name) is not { } record)
            return (null, LightPresetStore.NoPreset, anchor);
        if (LightRecords.Place(record, anchor.Anchor == CameraAnchor.None ? null : anchor.Spot) is not { } values)
            return (null, LightRecords.NoAnchor, anchor);
        var (light, problem) = session.Lights.Load(values, record.Visible, gobo: record.Gobo, fixture: record.Fixture);
        return (light, problem, anchor);
    }
}
