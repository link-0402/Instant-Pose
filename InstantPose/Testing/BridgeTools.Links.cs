using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The lights and props tools' attach and detach (P9.5): a light or prop attached to an actor's bone through the same <see cref="BoneLinkList"/>
/// the editors use, and each light's and prop's link in their replies.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>
    /// attach (<paramref name="attach"/>) or detach: index (an actor's object index) and bone (a body bone's name) when given, else the posed
    /// actor and primary bone, as the editor's button. The message; refused with why. Framework thread.
    /// </summary>
    private string BoneLinkChange(JsonObject arguments, BoneLinkTarget target, bool attach)
    {
        // Another GPose Together member editing the light or prop: refused as its editor greys.
        if (session.HeldBy(target.Kind == BoneLinkKind.Light ? InstantPose.Together.SceneKind.Light : InstantPose.Together.SceneKind.Prop, target.Id) is { } held)
            throw new ArgumentException(held);
        var links = session.BoneLinks;
        if (!attach)
            return links.Detach(target) ? $"Detached {target}." : throw new ArgumentException($"{Capital(target)} isn't attached to a bone.");
        var index = Int(arguments, "index");
        var named = String(arguments, "bone");
        ActorId actor;
        string bone;
        if (index == null && named == null)
            (actor, bone) = BoneLinkRow.Choice(editor, out var why) ?? throw new ArgumentException($"{why} Or give index and bone.");
        else
        {
            var pose = index is { } wanted
                ? session.Tracker.Find(wanted) ?? throw new ArgumentException($"Object {wanted} isn't a tracked actor.")
                : editor.Actor ?? throw new ArgumentException("Give index, or pick an actor in the list.");
            actor = new ActorId(pose.ObjectIndex, pose.Address);
            var picked = editor.Actor?.ObjectIndex == pose.ObjectIndex && editor.Slot == SkeletonSlot.Body ? editor.Selection.Primary : null;
            bone = named ?? picked ?? throw new ArgumentException("Give bone, or select one of the actor's body bones in the pose editor.");
        }
        Refuse(links.Attach(target, actor, bone));
        return $"Attached {target} to {bone} of object {actor.ObjectIndex}.";
    }

    /// <summary>A light's or prop's link: the actor, bone, offset (metres) and turn, waiting (the bone didn't read), the place last written, and the list's writes so far; null when not attached.</summary>
    private JsonObject? BoneLinkNode(BoneLinkTarget target)
    {
        if (session.BoneLinks.Find(target) is not { } view)
            return null;
        var link = view.Link;
        return new JsonObject
        {
            ["actor"] = new JsonObject { ["index"] = link.Actor.ObjectIndex, ["address"] = Hex(link.Actor.Address) },
            ["bone"] = link.Bone,
            ["offset"] = Vector(link.Offset),
            ["turn"] = Quaternion(link.Turn),
            ["turnDegrees"] = Vector(BoneOffset.ToEuler(link.Turn)),
            ["waiting"] = view.Waiting,
            ["lastWritten"] = view.Written is { } written
                ? new JsonObject { ["position"] = Vector(written.Position), ["rotation"] = Quaternion(written.Rotation), ["rotationDegrees"] = Vector(BoneOffset.ToEuler(written.Rotation)) }
                : null,
            ["writes"] = session.BoneLinks.Writes,
        };
    }

    private static string Capital(BoneLinkTarget target) => target.Kind == BoneLinkKind.Light ? $"Light {target.Id}" : $"Prop {target.Id}";
}
