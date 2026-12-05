using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Lights and Props tabs' bone link row (P9.5, <see cref="BoneLinkList"/>): what the light or prop is attached to, Attach to bone (the Pose
/// tab's actor and primary bone, of its body skeleton) and Detach, and the note of a link its actor took away. Framework thread only.
/// </summary>
internal static class BoneLinkRow
{
    /// <summary>The Pose tab's actor and primary bone a light or prop would attach to, or null with why not.</summary>
    public static (ActorId Actor, string Bone)? Choice(PoseEditor? editor, out string? refusal)
    {
        refusal = null;
        if (editor?.Actor is not { } actor)
            refusal = "Pick an actor and one of its bones in the Pose tab first.";
        else if (editor.Slot != SkeletonSlot.Body)
            refusal = "Pick a bone of the actor's body in the Pose tab: a weapon's, prop's or ornament's can't hold a light or prop.";
        else if (editor.Selection.Primary is not { } bone)
            refusal = "Pick a bone in the Pose tab first.";
        else
            return (new ActorId(actor.ObjectIndex, actor.Address), bone);
        return null;
    }

    /// <summary>What the link names, in a line: the bone's readable name and the actor's shown name (its object index while it isn't tracked).</summary>
    public static string Describe(PoseSession session, BoneLink link)
    {
        var actor = session.Tracker.Find(link.Actor.ObjectIndex) is { } pose && pose.Address == link.Actor.Address
            ? session.ShownName(pose)
            : $"object {link.Actor.ObjectIndex}";
        return $"{BoneNames.Readable(link.Bone)} of {actor}";
    }

    /// <summary>The row for <paramref name="target"/>; the problem of a click, or null.</summary>
    public static string? Draw(PoseSession session, PoseEditor? editor, BoneLinkTarget target)
    {
        var links = session.BoneLinks;
        string? problem = null;
        Ui.SectionHeader("Bone");
        var linked = links.Find(target);
        if (linked != null)
            Ui.HintWrapped($"Attached to {Describe(session, linked.Link)}{(linked.Waiting ? ": the bone can't be read now (a redraw?), so it holds where it is." : ".")}");
        else
            Ui.Hint("Not attached to a bone.");
        var choice = Choice(editor, out var refusal);
        var what = choice is { } chosen ? Describe(session, new BoneLink(chosen.Actor, chosen.Bone, default, default)) : null;
        if (Ui.IconTextButton(FontAwesomeIcon.Link, linked != null ? "Attach to another bone" : "Attach to bone",
                refusal ?? $"Attaches it to {what} (the Pose tab's actor and selected bone): it stays where it is and follows the bone. Moving it afterwards moves it on the bone.",
                enabled: choice != null))
            problem = links.Attach(target, choice!.Value.Actor, choice.Value.Bone);
        if (linked != null)
        {
            ImGui.SameLine();
            if (Ui.IconTextButton(FontAwesomeIcon.Unlink, "Detach", "Takes it off the bone; it stays where it is now."))
                links.Detach(target);
        }
        if (links.Note is { } note)
            Ui.HintWrapped(note);
        return problem;
    }
}
