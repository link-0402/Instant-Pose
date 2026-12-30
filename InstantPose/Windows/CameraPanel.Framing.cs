using System.Numerics;
using Dalamud.Bindings.ImGui;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// One-click framing (<see cref="CameraFraming"/>): a button per shot moves the current camera there (<see cref="CameraList.Frame"/>), from the
/// side and height picked below, with the shot's lens while Set lens is on. The subject is the posed actor, else your character; Group's are the
/// picked actors, or every shown one with fewer than two picked (a click on an actor's row picks it).
/// </summary>
internal sealed partial class CameraPanel
{
    private static readonly (FramingShot Shot, string Label)[] Shots =
    [
        (FramingShot.Face, "Face"), (FramingShot.Bust, "Bust"), (FramingShot.Half, "Half body"), (FramingShot.Full, "Full body"), (FramingShot.Group, "Group"),
    ];

    // In FramingFrom's and FramingHeight's order.
    private static readonly string[] FromNames = ["Front", "Front left", "Front right", "Left side", "Right side", "Back"];
    private static readonly string[] HeightNames = ["Eye level", "Low", "High"];

    private int framingFrom;
    private int framingHeight;
    private bool framingLens = true;
    // What the last shot said: a distance limit, a skeleton it doesn't fit, tracking stopped.
    private string? framingNote;

    private void DrawFraming(PoseSession session, CameraControl control, PoseEditor? editor, CameraGuides? guides, bool disabled)
    {
        var open = UiHelpers.Section("camera-framing", "Framing");
        if (framingNote != null)
            Ui.HintWrapped(framingNote);
        if (!open)
            return;
        using var scope = Ui.Disabled(disabled);
        foreach (var (shot, label) in Shots)
        {
            if (shot != Shots[0].Shot)
                UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(label));
            var none = Subjects(session, editor, shot).Count == 0;
            using (Ui.Disabled(none))
            {
                if (ImGui.Button($"{label}##framing-{shot}"))
                    (_, framingNote, problem) = Frame(session, editor, guides, shot, (FramingFrom)framingFrom, (FramingHeight)framingHeight, framingLens);
            }
            if (none)
                Ui.Tooltip(CameraFraming.NoSubject);
            else if (shot == FramingShot.Group)
                Ui.Tooltip("Frames the picked actors, or every shown actor if fewer than two are picked.");
        }
        Ui.LabeledCombo("From", "##framing-from", ref framingFrom, FromNames, "Left and right are the actor's own.");
        Ui.LabeledCombo("Height", "##framing-height", ref framingHeight, HeightNames);
        var ortho = control.Setup.Ortho;
        using (Ui.Disabled(ortho))
            Ui.Checkbox("Set lens##framing-lens", ref framingLens);
        Ui.Tooltip(ortho ? CameraLens.OrthoLens : "Uses 85 mm for Face and Bust, 50 mm for Half and Full body, 35 mm for Group.");
    }

    /// <summary>The object indices of the actors a shot frames.</summary>
    private static List<int> Subjects(PoseSession session, PoseEditor? editor, FramingShot shot)
    {
        if (shot == FramingShot.Group)
            return session.Picks.Count > 1
                ? [.. session.Picks.Picked.Select(picked => (int)picked.ObjectIndex)]
                : [.. session.Tracker.Actors.Select(actor => (int)actor.ObjectIndex).Where(index => !session.Actions.Hidden(index))];
        if (editor?.Actor != null)
            return [editor.ActorIndex];
        return session.Tracker.Find(session.YourCopy.Index) != null ? [session.YourCopy.Index] : [];
    }

    /// <summary>
    /// Frames <paramref name="shot"/> with the current camera, for the panel and the Bridge tool: the subjects' bones read as the game shows them
    /// now, the shot planned for the game view, or the aspect mask's frame while the guides show one, and the camera put there. The plan with the
    /// bodies and the frame it was made for, its note, and why it didn't, or null. Framework thread only.
    /// </summary>
    public static ((CameraShot Shot, List<FramedBody> Bodies, GuideRect Frame)? Done, string? Note, string? Problem) Frame(PoseSession session, PoseEditor? editor,
        CameraGuides? guides, FramingShot shot, FramingFrom from, FramingHeight height, bool setLens)
    {
        if (session.Cameras.EditRefusal is { } refused)
            return (null, null, refused);
        var control = session.CameraControl;
        if (control.Live is not { } now || control.View is not { } view)
            return (null, null, control.Problem ?? CameraControl.Unreadable);
        var screen = ImGui.GetMainViewport().Size;
        var aspect = guides?.Settings is { Show: true } settings ? settings.Aspect : GuideAspect.None;
        if (CompositionGuides.Frame(screen, aspect) is not { } frame)
            return (null, null, CameraControl.Unreadable);
        var subjects = Subjects(session, editor, shot);
        var bodies = subjects.Select(index => ReadBody(session, index)).OfType<FramedBody>().ToList();
        if (bodies.Count == 0 && subjects.Count > 0)
            return (null, null, CameraFraming.NotRead);
        var (planned, note, problem) = CameraFraming.Plan(bodies, shot, from, height, setLens,
            new FramingCamera(now, control.Setup, view.Roll, control.Flight != null, screen, frame));
        if (planned is not { } plan)
            return (null, null, problem);
        return session.Cameras.Frame(plan) is { } why ? (null, null, why) : ((plan, bodies, frame), note, null);
    }

    /// <summary>An actor's posed body, face and hair bones in the world, read live; null when its skeleton can't be read.</summary>
    private static FramedBody? ReadBody(PoseSession session, int objectIndex)
    {
        var live = new LiveSlot();
        if (!session.Writer.ReadLive(objectIndex, SkeletonSlot.Body, live) || live.Model is not { } model)
            return null;
        var world = PoseGizmo.World(live.Position, live.Rotation, live.Scale);
        var bones = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        foreach (var partial in model.Partials)
        {
            if (partial == null)
                continue;
            // The body's own bone before a partial's copy of it.
            foreach (var bone in partial.Bones)
                if (live.TryGet(bone, out var transform))
                    bones.TryAdd(bone.Name, Vector3.Transform(transform.Position, world));
        }
        return new FramedBody(bones, live.Position, live.Rotation);
    }
}
