using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The light and prop editors' bone link row (P9.5, <see cref="BoneLinkList"/>): what the light or prop is attached to, Attach (to the posed
/// actor's active bone, of its body skeleton, named on the button) and Detach, and the note of a link its actor took away. Framework thread only.
/// </summary>
internal static class BoneLinkRow
{
    /// <summary>The posed actor and active bone a light or prop would attach to, or null with why not.</summary>
    public static (ActorId Actor, string Bone)? Choice(PoseEditor? editor, out string? refusal)
    {
        refusal = null;
        if (editor?.Actor is not { } actor)
            refusal = "Pick an actor in the Scene window and select one of its bones.";
        else if (editor.Slot != SkeletonSlot.Body)
            refusal = "Select a body bone. Weapon, prop and ornament bones can't hold anything.";
        else if (editor.Selection.Primary is not { } bone)
            refusal = "Select a bone on the posed actor first.";
        else
            return (new ActorId(actor.ObjectIndex, actor.Address), bone);
        return null;
    }

    /// <summary>What the link names, in a line: the bone's readable name and the actor's shown name ("an actor that's gone" while it isn't tracked).</summary>
    public static string Describe(PoseSession session, BoneLink link) => $"{BoneNames.Readable(link.Bone)} of {ActorName(session, link.Actor)}";

    private static string ActorName(PoseSession session, ActorId actor) =>
        session.Tracker.Find(actor.ObjectIndex) is { } pose && pose.Address == actor.Address ? session.ShownName(pose) : "an actor that's gone";

    /// <summary>The row for <paramref name="target"/>; the problem of a click, or null.</summary>
    public static string? Draw(PoseSession session, PoseEditor? editor, BoneLinkTarget target)
    {
        var links = session.BoneLinks;
        string? problem = null;
        Ui.SectionHeader("Bone link");
        var linked = links.Find(target);
        if (linked != null)
            Ui.HintWrapped($"Attached to {Describe(session, linked.Link)}.{(linked.Waiting ? " The bone can't be read right now, so it stays put." : "")}");
        else
            Ui.Hint("Not attached.");
        var choice = Choice(editor, out var refusal);
        // The target named on the button itself, in the bone list's terms: "Attach to Right hand (Actor 1)".
        var label = choice is { } chosen
            ? $"Attach to {BoneNames.Readable(chosen.Bone)} ({ActorName(session, chosen.Actor)})###bone-link-attach"
            : "Attach to bone###bone-link-attach";
        if (Ui.IconTextButton(FontAwesomeIcon.Link, label, refusal ?? "It stays where it is and follows the bone from now on.", enabled: choice != null))
            problem = links.Attach(target, choice!.Value.Actor, choice.Value.Bone);
        if (linked != null)
        {
            // Beside Attach when it fits, else on the next line (a long bone or actor name on a narrow window).
            var attachEnd = ImGui.GetItemRectMax().X;
            var rowEnd = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
            var detachWidth = ImGui.CalcTextSize("Detach").X + ImGui.GetFrameHeight() + ImGui.GetStyle().FramePadding.X * 2;
            if (attachEnd + ImGui.GetStyle().ItemSpacing.X + detachWidth <= rowEnd)
                ImGui.SameLine();
            if (Ui.IconTextButton(FontAwesomeIcon.Unlink, "Detach", "It stays where it is now."))
                links.Detach(target);
        }
        if (links.Note is { } note)
            Ui.HintWrapped(note);
        return problem;
    }
}
