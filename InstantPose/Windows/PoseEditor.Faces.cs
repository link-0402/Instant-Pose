using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The named expressions on the chosen actor (<see cref="WornFace"/>): picking one, or one for the eyes and another for the mouth, its strength, and
/// the face as it stands saved as one of yours. Each pick, each strength drag and each save is one gesture on the face's bones and one undo
/// step; the sliders and the bones' own edits stay on top.
/// </summary>
internal sealed partial class PoseEditor
{
    // The gesture a preset slider began.
    private PoseGesture? faceGesture;
    // Whether the next expression picked is combined, while none is worn.
    private bool faceCombine;

    /// <summary>Why the chosen actor can't wear a named expression, or null (<see cref="NamedFaces.Refusal"/>).</summary>
    public string? FaceRefusal =>
        Actor is not { } actor ? "No actor selected." : NamedFaces.Refusal(actor.Body.IsHuman && actor.Body.RaceSexId != 0, actor.Body.Model);

    /// <summary>Whether the chosen actor's body is an adult's (<see cref="NamedFace.AdultsOnly"/>).</summary>
    public unsafe bool FaceAdult =>
        session.Tracker.Find(ActorIndex) is { } tracked && AnimationPlayer.SlappyPairs(session.Tracker.Validate(tracked));

    /// <summary>The named expression the chosen actor wears, null for none.</summary>
    public WornFace? FaceWorn => Actor != null ? session.Expressions.Get(ActorIndex)?.Worn : null;

    /// <summary>Whether the eyes and the mouth each take their own expression.</summary>
    public bool FaceCombine => FaceWorn is { IsNone: false } worn ? worn.Combine : faceCombine;

    public bool FaceDragging => faceGesture != null && gesture == faceGesture;

    /// <summary>Whether the chosen actor's face has something to save: an edit on its partial.</summary>
    public bool FaceEdited =>
        FaceIndex is { } face && session.Edits.Snapshot.Any(edit => edit.Key.PartialKey == new PartialKey(ActorIndex, SkeletonSlot.Body, face));

    public bool IsFavouriteFace(string id) => config.FaceFavourites.Contains(id);

    public void SetFavouriteFace(string id, bool favourite)
    {
        if (favourite ? config.FaceFavourites.Add(id) : config.FaceFavourites.Remove(id))
            save();
    }

    /// <summary>
    /// The actor wears <paramref name="face"/> (null for none), combined for the mouth and cheeks (<paramref name="mouth"/>) or the eyes and brows
    /// alone, at the strength worn (100 % when none was). False, saying why in <see cref="LastGesture"/>, when refused.
    /// </summary>
    public bool FacePick(NamedFace? face, bool mouth = false)
    {
        if (face is { AdultsOnly: true } && !FaceAdult)
        {
            LastGesture = $"{face.DisplayName} is a custom expression for adult bodies only.";
            return false;
        }
        var worn = FaceWorn;
        var combine = FaceCombine;
        var next = new WornFace(mouth ? worn?.Eyes : face, mouth ? face : combine ? worn?.Mouth : null, combine,
            worn is { IsNone: false } ? worn.Strength : 1);
        if (combine && worn != null)
            next = next with { Adjustments = worn.KeepHalf(!mouth) };
        return FaceSet("Expression", next);
    }

    /// <summary>Combine on: the mouth keeps the expression the whole face had. Off: the whole face takes the eyes' one, or the mouth's when they have none.</summary>
    public void FaceSetCombine(bool combine)
    {
        if (FaceWorn is { IsNone: false } worn && worn.Combine != combine)
        {
            var next = worn with { Combine = combine, Eyes = combine ? worn.Eyes : worn.Eyes ?? worn.Mouth, Mouth = combine ? worn.Eyes : null };
            if (!combine && !NamedFace.Same(worn.Eyes, worn.Mouth))
                next = next with { Adjustments = worn.KeepHalf(worn.Eyes == null) };
            if (!FaceSet("Combine expressions", next))
                return;
        }
        faceCombine = combine;
    }

    public void FaceResetParts()
    {
        if (FaceWorn is { IsNone: false } worn)
            FaceSet("Reset expression parts", worn with { Adjustments = worn.Adjustments.Clear() });
    }

    /// <summary>One gesture per preset slider drag. The command without a part changes overall strength.</summary>
    public bool FaceBegin(string label = "Strength") => FaceWorn is { IsNone: false } && FaceStart($"Expression {label}");

    public bool FaceMove(float value, FaceAdjustment? part = null) =>
        FaceDragging && Editing && float.IsFinite(value) && gesture!.WeightsStart?.Worn is { } worn &&
        FaceSend(part is { } key ? worn.Adjust(key, value) : worn with { Strength = Math.Clamp(value, 0, WornFace.MaxStrength) });

    /// <summary>The preset slider was let go: one undo step.</summary>
    public void FaceEnd()
    {
        if (FaceDragging)
            Finish();
        faceGesture = null;
    }

    /// <summary>
    /// Saves the face as it stands (<see cref="WornFaces.Taken"/>) as one of your expressions, in place of one of the same name, and the actor wears
    /// that from here on: nothing on the face changes, the sliders start again from 0. Why not, or null.
    /// </summary>
    public string? FaceSave(string name, bool persist = true)
    {
        if (!CanChange)
            return "Finish the current edit first.";
        if (NamedFaceFiles.NameProblem(name) is { } unnamed)
            return unnamed;
        if (!FaceStart("Save expression"))
            return LastGesture;
        var key = gesture!.Key;
        var worn = session.Captures.Latest(key) is { } capture && capture.Partial == gesture.Partial
            ? WornFaces.Taken(gesture.Partial, capture.Base, gesture.StartOffsets, session.SavedFaces.Named(name)?.Id ?? $"own-{Guid.NewGuid():N}", name.Trim(), gesture.WeightsStart?.Worn)
            : null;
        if ((worn == null ? "Change the face first." : session.SavedFaces.Save(worn.Eyes!, persist)) is { } why)
        {
            session.Gestures.Cancel();
            Forget();
            return why;
        }
        // As it was kept, maybe under another id.
        worn = worn! with { Eyes = session.SavedFaces.Named(name) };
        session.Expressions.Restore(ActorIndex, Posing.ExpressionWeights.With(null, worn, Actor!.Body.RaceSexId, Actor.Body.Face));
        Finish();
        return null;
    }

    private bool FaceSet(string name, WornFace to)
    {
        if (!CanChange)
        {
            LastGesture = $"{name}: finish the current edit first.";
            return false;
        }
        if (!FaceStart(name))
            return false;
        if (!FaceSend(to))
        {
            session.Gestures.Cancel();
            Forget();
            LastGesture = $"{name}: couldn't apply, the face changed.";
            return false;
        }
        Finish();
        return true;
    }

    private bool FaceSend(WornFace to) =>
        WornFaces.Send(session.Gestures, session.Expressions, gesture!.Key, Actor!.Body.RaceSexId, Actor.Body.Face, to, LockedIn(SkeletonSlot.Body, gesture.Partial));

    /// <summary>One gesture on the face partial begins, as <see cref="ExpressionBegin"/>'s.</summary>
    private bool FaceStart(string name)
    {
        if (!StartPart(FaceIndex ?? -1, name, FaceRefusal, "face"))
            return false;
        faceGesture = gesture;
        return true;
    }
}
