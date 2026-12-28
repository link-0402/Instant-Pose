using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json.Nodes;

namespace InstantPose.Posing;

internal enum FaceAdjustment
{
    Blend, Eyelids, EyeRoll, Brows, Cheeks, Jaw, UpperLip, LowerLip, Tongue, TongueUp, TongueSide,
}

/// <summary>
/// What a worn expression did to one bone: its change as put on (at the strength it was worn with), and the bone's offset without it
/// (<paramref name="Under"/>) and with it (<paramref name="Put"/>). As long as the bone's edit still is <paramref name="Put"/>, taking the
/// expression off gives <paramref name="Under"/> back bit for bit; <paramref name="Frame"/> is its parent's turn in model space then, for one edited
/// since. A scene doesn't keep the three (null): the change is then taken off by the maths. A bone turned by hand that the expression leaves alone is
/// kept too, with no change, so an edit made above others later can be told from one made before.
/// </summary>
internal readonly record struct WornBone(MotionTransform Change, BoneOffset? Under = null, BoneOffset? Put = null, Quaternion? Frame = null)
{
    /// <summary>Whether the bone's edit holds something of the expression: a change, or its move carried by a change above.</summary>
    public bool Holds => Change != MotionTransform.Identity || Under != Put;
}

/// <summary>
/// The named expression an actor wears (<see cref="NamedFace"/>): one for the whole face, or with <paramref name="Combine"/>
/// <paramref name="Eyes"/> for the eyes and brows and <paramref name="Mouth"/> for the mouth and cheeks, at a strength of 0 to
/// <see cref="MaxStrength"/>; and what it did to each bone. Both null is None, kept only while a bone still holds a change: a locked one, or one the
/// face lacks now (the actor's race was changed) whose edit waits for it to come back. Beside the
/// sliders' weights (<see cref="ExpressionWeights.Worn"/>), so undo, a cancel, imports and scenes carry it with them. Never changed once made.
/// No game access: the offline tests compile this file.
/// </summary>
internal sealed record WornFace(NamedFace? Eyes, NamedFace? Mouth, bool Combine, float Strength)
{
    public const float MaxStrength = 1.5f;

    // How far past an expression's own limits a bone's change may be: it is at the strength worn, with room for rounding.
    private const float Reach = MaxStrength * 1.001f;

    /// <summary>By the name the partial gives the bone, not the expression's.</summary>
    public ImmutableSortedDictionary<string, WornBone> Bones { get; init; } = ImmutableSortedDictionary.Create<string, WornBone>(StringComparer.Ordinal);

    /// <summary>Whether no expression is chosen.</summary>
    public bool IsNone => Eyes == null && (!Combine || Mouth == null);

    // Sparse so old scenes and untouched expressions keep their shape. Tilt is in degrees, other values are fractions.
    public ImmutableSortedDictionary<FaceAdjustment, float> Adjustments { get; init; } = ImmutableSortedDictionary<FaceAdjustment, float>.Empty;

    public static bool Tilt(FaceAdjustment part) => part is FaceAdjustment.TongueUp or FaceAdjustment.TongueSide;
    public float Value(FaceAdjustment part) => Adjustments.GetValueOrDefault(part, Default(part));
    private static float Default(FaceAdjustment part) => part == FaceAdjustment.Blend || Tilt(part) ? 0 : 1;

    public WornFace Adjust(FaceAdjustment part, float value) =>
        this with { Adjustments = value == Default(part) ? Adjustments.Remove(part) : Adjustments.SetItem(part, value) };

    // When replacing one half in Combine, keep the other half's sliders, including its blend if it has an accent.
    public ImmutableSortedDictionary<FaceAdjustment, float> KeepHalf(bool mouth)
    {
        if ((mouth ? Mouth : Eyes)?.Accent == null)
            return Adjustments.Clear();
        return Adjustments.RemoveRange(Adjustments.Keys.Where(part => part != FaceAdjustment.Blend && Upper(part) == mouth));
    }

    private static bool Upper(FaceAdjustment part) => part is FaceAdjustment.Eyelids or FaceAdjustment.EyeRoll or FaceAdjustment.Brows;

    private static FaceAdjustment Region(string name) =>
        name is "j_f_eye_l" or "j_f_eye_r" ? FaceAdjustment.EyeRoll :
        name.Contains("mab") || name.StartsWith("j_f_eye", StringComparison.Ordinal) ? FaceAdjustment.Eyelids :
        name.Contains("mayu") || name.Contains("miken") ? FaceAdjustment.Brows :
        name is "j_ago" or "j_f_ago" or "j_f_dago" ? FaceAdjustment.Jaw :
        name.Contains("ulip") || name.Contains("uslip") || name.Contains("umlip") ? FaceAdjustment.UpperLip :
        name.Contains("lip") ? FaceAdjustment.LowerLip :
        name.StartsWith("j_f_bero", StringComparison.Ordinal) ? FaceAdjustment.Tongue : FaceAdjustment.Cheeks;

    /// <summary>Each region's share of the chosen still, before overall strength. Keep the original division for older presets.</summary>
    public IEnumerable<KeyValuePair<string, MotionTransform>> Changes =>
        Half(Eyes, false).Concat(Combine ? Half(Mouth, true) : []);

    private IEnumerable<KeyValuePair<string, MotionTransform>> Half(NamedFace? face, bool mouth)
    {
        if (face == null)
            yield break;
        var blend = Value(FaceAdjustment.Blend);
        foreach (var (name, start) in face.Bones)
        {
            var part = Region(name);
            if (NamedFaces.Kept(name) && part != FaceAdjustment.EyeRoll)
                continue;
            if (Combine && mouth != (Eyes?.Accent != null || Mouth?.Accent != null ? !Upper(part) : NamedFaces.OfMouth(name)))
                continue;
            if (face.Accent == null)
            {
                yield return new(name, start);
                continue;
            }
            var change = blend == 0 ? start : face.At(name, blend);
            if (part == FaceAdjustment.Tongue)
            {
                // Slappy's FaceWork.Tongue distributes the tilt from the root to the tip.
                var share = name switch { "j_f_bero_01" => .6f, "j_f_bero_02" => .3f, "j_f_bero_03" => .1f, _ => 0 };
                var radians = share * MathF.PI / 180;
                var up = Value(FaceAdjustment.TongueUp);
                var side = Value(FaceAdjustment.TongueSide);
                if (up != 0 || side != 0)
                    change = change with { Rotation = Quaternion.Normalize(change.Rotation * Quaternion.CreateFromYawPitchRoll(side * radians, 0, up * radians)) };
            }
            yield return new(name, WornFaces.At(change, Value(part)));
        }
    }

    /// <summary>
    /// What is still worn once the bones <paramref name="replaced"/> picks had their edits replaced (a reset, an import); null when the last bone
    /// holding a change is among them. At 0 % none holds one, and the expression stays chosen.
    /// </summary>
    public WornFace? Without(Func<string, bool> replaced)
    {
        var left = Bones.RemoveRange(Bones.Keys.Where(replaced));
        return left.Count == Bones.Count ? this
            : left.Values.Any(Changed) || !Bones.Values.Any(Changed) ? this with { Bones = left }
            : null;

        static bool Changed(WornBone bone) => bone.Change != MotionTransform.Identity;
    }

    public static bool Same(WornFace? a, WornFace? b) =>
        ReferenceEquals(a, b) || a != null && b != null && a.Combine == b.Combine && a.Strength == b.Strength && NamedFace.Same(a.Eyes, b.Eyes) &&
        NamedFace.Same(a.Mouth, b.Mouth) && a.Adjustments.SequenceEqual(b.Adjustments) && a.Bones.SequenceEqual(b.Bones);

    /// <summary>Why it can't be kept, or null.</summary>
    public static string? Problem(WornFace worn) =>
        !(worn.Strength is >= 0 and <= MaxStrength) ? "Its expression's strength isn't a number from 0 to 1.5."
        : worn.Adjustments.Any(pair => !(Tilt(pair.Key) ? pair.Value is >= -30 and <= 30 : pair.Value is >= 0 and <= 1)) ? "Invalid expression adjustment."
        : (worn.Eyes is { } eyes ? NamedFaceFiles.Problem(eyes) : null) ?? (worn.Mouth is { } mouth ? NamedFaceFiles.Problem(mouth) : null)
        ?? NamedFaceFiles.Problem(worn.Bones.ToDictionary(bone => bone.Key, bone => bone.Value.Change), Reach);

    // ---- Scenes ----

    public JsonObject Write()
    {
        var node = new JsonObject { ["Combine"] = Combine, ["Strength"] = Strength };
        if (Adjustments.Count > 0)
            node["Adjustments"] = new JsonObject(Adjustments.Select(pair => KeyValuePair.Create(pair.Key.ToString(), (JsonNode?)pair.Value)));
        if (Eyes != null)
            node["Eyes"] = NamedFaceFiles.Write(Eyes);
        if (Mouth != null)
            node["Mouth"] = NamedFaceFiles.Write(Mouth);
        node["Bones"] = NamedFaceFiles.Write(Bones.Where(bone => bone.Value.Change != MotionTransform.Identity)
            .Select(bone => KeyValuePair.Create(bone.Key, bone.Value.Change)));
        return node;
    }

    /// <summary>Throws <see cref="InvalidDataException"/> (or the JSON reader's own) for anything <see cref="Problem"/> refuses.</summary>
    public static WornFace Read(JsonObject node)
    {
        var adjustments = ImmutableSortedDictionary.CreateBuilder<FaceAdjustment, float>();
        if (node["Adjustments"] is { } data)
            foreach (var (key, value) in data.AsObject())
            {
                if (!Enum.TryParse<FaceAdjustment>(key, out var part) || !Enum.IsDefined(part) || part.ToString() != key)
                    throw new InvalidDataException("Unknown expression adjustment.");
                adjustments[part] = value?.GetValue<float>() ?? float.NaN;
            }
        var worn = new WornFace(node["Eyes"] is { } eyes ? NamedFaceFiles.Read(eyes, "expression") : null,
            node["Mouth"] is { } mouth ? NamedFaceFiles.Read(mouth, "expression") : null, node["Combine"]?.GetValue<bool>() ?? false,
            node["Strength"]?.GetValue<float>() ?? 1)
        {
            Adjustments = adjustments.ToImmutable(),
            Bones = NamedFaceFiles.ReadBones(node["Bones"], "worn expression", Reach).ToImmutableSortedDictionary(bone => bone.Key, bone => new WornBone(bone.Value), StringComparer.Ordinal),
        };
        return Problem(worn) is { } why ? throw new InvalidDataException(why) : worn;
    }
}

/// <summary>
/// Puts a named expression on the face's edits and takes it off again. It goes under every other edit, on the pose the game has: a bone's turn
/// is base, expression, then the slider's and gizmo's, so those stay as they are whatever expression is worn, and the sliders, which take
/// their own off on the right, never meet it. The move is in the parent's frame, the size multiplied on. Works on the offsets rather
/// than the pose, so nothing is converted twice, and a bone nothing else edited since gets its old offset back exactly. The strength bends a
/// change as Slappy &amp; Grabby does (<c>source/Faces.cs</c>, GPL-3.0, commit 7d3eb72), past 100 % too. Pure; the offline tests compile this file.
/// </summary>
internal static class WornFaces
{
    // The smallest a size gets when the strength carries it past its 100 %.
    private const float LeastSize = .1f;

    /// <summary>The change at <paramref name="strength"/>: the move and size on a line, the turn that many times as far.</summary>
    public static MotionTransform At(MotionTransform change, float strength) => strength == 1 ? change : new(
        change.Position * strength, MotionMath.Pow(change.Rotation, strength),
        Vector3.Max(new Vector3(LeastSize), Vector3.One + (change.Scale - Vector3.One) * strength));

    /// <summary>
    /// The partial's <paramref name="offsets"/> (by bone index, on <paramref name="basePose"/>) with <paramref name="from"/> taken off and
    /// <paramref name="to"/> put on (null for none), and what is worn then, null for nothing. A bone <paramref name="locked"/> picks keeps the change it has;
    /// one the partial lacks is left out, and what an expression put on it while the actor had it stays in what is worn, as its edit stays in the store.
    /// </summary>
    public static (BoneOffset[] Offsets, WornFace? Worn) Wear(PartialSkeleton partial, ReadOnlySpan<MotionTransform> basePose, ReadOnlySpan<BoneOffset> offsets,
        WornFace? from, WornFace? to, Func<int, bool>? locked = null)
    {
        var bones = partial.Bones;
        MotionTransform[] last = new MotionTransform[bones.Length], next = new MotionTransform[bones.Length];
        Array.Fill(last, MotionTransform.Identity);
        Array.Fill(next, MotionTransform.Identity);
        var held = new WornBone?[bones.Length];
        var worn = ImmutableSortedDictionary.CreateBuilder<string, WornBone>(StringComparer.Ordinal);
        if (from != null)
            foreach (var (name, bone) in from.Bones)
                if (partial.IndexOf(name) is var index and >= 0)
                    (held[index], last[index]) = (bone, bone.Change);
                else
                    worn[name] = bone;
        foreach (var (name, change) in to?.Changes ?? [])
            if (NamedFaces.IndexIn(partial, name) is var index and >= 0)
                next[index] = At(change, to!.Strength);

        // Each bone's turn in model space as it is, without the expression, and with the new one; and the first two less the edits made since it was put on.
        Quaternion[] was = new Quaternion[bones.Length], bare = new Quaternion[bones.Length], now = new Quaternion[bones.Length],
            put = new Quaternion[bones.Length], kept = new Quaternion[bones.Length];
        // Whether those edits were made with the head as it is or as it was when the expression was put on isn't known: whichever leaves the bones less of their own.
        float own = 0, ownThen = 0;
        for (var b = 0; b < bones.Length; b++)
        {
            var parent = bones[b].ParentIndex;
            var (wasFrame, putFrame) = parent < 0 ? (Quaternion.Identity, Quaternion.Identity) : (was[parent], put[parent]);
            if (held[b] is { Put: { } putThen, Frame: { } frameThen } && !Near(offsets[b], putThen))
            {
                own += Own(offsets[b], putThen, wasFrame, putFrame, Quaternion.Identity).Length();
                ownThen += Own(offsets[b], putThen, wasFrame, putFrame, Head(frameThen, putFrame)).Length();
            }
            was[b] = Quaternion.Normalize(wasFrame * Local(basePose, parent, b) * offsets[b].Rotation);
            // A bone without an entry had no turn when the expression was put on.
            put[b] = Quaternion.Normalize(putFrame * Local(basePose, parent, b) * (held[b]?.Put?.Rotation ?? Quaternion.Identity));
        }
        var result = new BoneOffset[bones.Length];
        for (var b = 0; b < bones.Length; b++)
        {
            var parent = bones[b].ParentIndex;
            var (wasFrame, bareFrame, nowFrame) = parent < 0 ? (Quaternion.Identity, Quaternion.Identity, Quaternion.Identity) : (was[parent], bare[parent], now[parent]);
            var (putFrame, keptFrame) = parent < 0 ? (Quaternion.Identity, Quaternion.Identity) : (put[parent], kept[parent]);
            if (locked?.Invoke(b) == true)
                next[b] = last[b];
            var offset = offsets[b];
            var name = bones[b].Name;
            var under = held[b] is not { Under: { } bareThen, Put: { } putThen, Frame: { } frameThen } ? Off(offset, last[b], wasFrame, bareFrame, basePose[b].Scale)
                : !Near(offset, putThen) ? Since(offset, last[b], bareThen, putThen, wasFrame, bareFrame, putFrame, keptFrame, ownThen < own ? Head(frameThen, putFrame) : Quaternion.Identity)
                : bareThen == putThen ? offset : bareThen;
            result[b] = next[b] == last[b] && nowFrame == wasFrame ? offset : On(under, next[b], bareFrame, nowFrame, basePose[b].Scale);
            var bone = new WornBone(next[b], under, result[b], nowFrame);
            // One put on as it was before stays known as it was: the same expression again is no change.
            if (bone.Holds || result[b].Rotation != Quaternion.Identity)
                worn[name] = held[b] is { } same && same with { Frame = nowFrame } == bone ? same : bone;

            var local = Local(basePose, parent, b);
            bare[b] = Quaternion.Normalize(bareFrame * local * under.Rotation);
            now[b] = Quaternion.Normalize(nowFrame * local * result[b].Rotation);
            kept[b] = Quaternion.Normalize(keptFrame * local * (held[b]?.Under?.Rotation ?? Quaternion.Identity));
        }
        if (to is not { IsNone: false } && !worn.Values.Any(bone => bone.Holds))
            return (result, null);
        return (result, (to ?? new WornFace(null, null, from!.Combine, from.Strength)) with { Bones = worn.ToImmutable() });

        static Quaternion Local(ReadOnlySpan<MotionTransform> pose, int parent, int b) =>
            parent < 0 ? pose[b].Rotation : Quaternion.Inverse(Quaternion.Normalize(pose[parent].Rotation)) * pose[b].Rotation;

        // The turn from the head as it is to the head as it was.
        static Quaternion Head(Quaternion then, Quaternion putFrame) => Quaternion.Normalize(then * Quaternion.Inverse(putFrame));
    }

    /// <summary>
    /// The face as it stands made into an expression called <paramref name="name"/>, everything edited on it included (sliders, expression, the
    /// bones' own edits; not what <see cref="NamedFaces.Kept"/> leaves alone), worn at 100 % by the edits as they are: none of them changes. Null
    /// when nothing is edited. What <paramref name="from"/>, worn until then, put on bones the partial lacks stays worn with it.
    /// </summary>
    public static WornFace? Taken(PartialSkeleton partial, ReadOnlySpan<MotionTransform> basePose, ReadOnlySpan<BoneOffset> offsets, string id, string name, WornFace? from = null)
    {
        var placed = OffsetConverter.Placed(partial, basePose, offsets);
        var face = ImmutableSortedDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
        var worn = ImmutableSortedDictionary.CreateBuilder<string, WornBone>(StringComparer.Ordinal);
        worn.AddRange(from?.Bones.Where(bone => partial.IndexOf(bone.Key) < 0) ?? []);
        for (var b = 0; b < offsets.Length; b++)
        {
            // Save only the preset's eye roll. A manual gaze under or over it stays the actor's own.
            var nameOnRig = partial.Bones[b].Name;
            if (from != null && from.Bones.TryGetValue(nameOnRig, out var roll) && roll.Change != MotionTransform.Identity &&
                nameOnRig is "j_f_eye_l" or "j_f_eye_r" or "j_eye_l" or "j_eye_r")
            {
                face[nameOnRig.EndsWith("_l", StringComparison.Ordinal) ? "j_f_eye_l" : "j_f_eye_r"] = roll.Change;
                worn[nameOnRig] = roll;
                continue;
            }
            if (offsets[b].IsIdentity)
                continue;
            var parent = partial.Bones[b].ParentIndex;
            var frame = parent < 0 ? Quaternion.Identity : Quaternion.Normalize(placed[parent].Rotation);
            if (NamedFaces.NameOf(partial, b) is not { } bone)
            {
                if (offsets[b].Rotation != Quaternion.Identity)
                    worn[partial.Bones[b].Name] = new WornBone(MotionTransform.Identity, offsets[b], offsets[b], frame);
                continue;
            }
            var change = new MotionTransform(Vector3.Transform(offsets[b].Position, Quaternion.Inverse(frame)), offsets[b].Rotation, placed[b].Scale / basePose[b].Scale);
            face[bone] = change;
            worn[partial.Bones[b].Name] = new WornBone(change, BoneOffset.Identity, offsets[b], frame);
        }
        return face.Count == 0 ? null : new WornFace(new NamedFace(id, name, face.ToImmutable()), null, false, 1) { Bones = worn.ToImmutable() };
    }

    /// <summary>
    /// <paramref name="pose"/> (the face partial's, in model space) with the expression taken off the bones <paramref name="bones"/> picks, for an
    /// import or a reset that replaces them (<see cref="ExpressionSliders.TakeOff"/>). Without the base pose at hand the turn comes off on the
    /// right, as a slider's does: on a bone edited since, a kept turn is that far off.
    /// </summary>
    public static MotionTransform[] TakeOff(PartialSkeleton partial, MotionTransform[] pose, WornFace worn, Func<int, bool> bones) =>
        ExpressionBlend.Apply(partial, pose, [.. worn.Bones.Select(bone => new ExpressionBone(bone.Key, bone.Value.Change))], _ => 1, 0, b => !bones(b));

    /// <summary>
    /// One update of an expression picked or its strength dragged: the active gesture on the face partial gets the edits it began with, with the
    /// expression worn then replaced by <paramref name="to"/>, and the actor wears that. The sliders keep their weights, unless they were made on
    /// another face. False, changing nothing, when no gesture is on <paramref name="key"/> or it refuses the update.
    /// </summary>
    public static bool Send(PoseGestures gestures, ExpressionStore store, PartialKey key, ushort raceSexId, byte face, WornFace? to, Func<int, bool>? locked = null)
    {
        if (gestures.Active is not { } active || active.Key != key)
            return false;
        WornFace? worn = null;
        if (!gestures.UpdateOffsets(key, (basePose, offsets) =>
            {
                (var result, worn) = Wear(active.Partial, basePose, offsets, active.WeightsStart?.Worn, to, locked);
                return result;
            }))
            return false;
        store.Restore(key.ObjectIndex, ExpressionWeights.With(active.WeightsStart, worn, raceSexId, face));
        return true;
    }

    /// <summary>The offset without <paramref name="change"/>, its move carried from the parent's frame as it is to the one without the expression.</summary>
    private static BoneOffset Off(BoneOffset offset, MotionTransform change, Quaternion frame, Quaternion bareFrame, Vector3 size)
    {
        if (change == MotionTransform.Identity && frame == bareFrame)
            return offset;
        var move = Carry(Vector3.Transform(offset.Position, Quaternion.Inverse(frame)) - change.Position, bareFrame);
        var turn = Quaternion.Normalize(Quaternion.Inverse(change.Rotation) * offset.Rotation);
        var grown = (size + offset.Scale) / change.Scale - size;
        // What float noise leaves of a bone nothing else edited is no edit.
        return new BoneOffset(Small(move) ? Vector3.Zero : move, Sine(turn) < OffsetConverter.TurnNoise ? Quaternion.Identity : turn, Small(grown) ? Vector3.Zero : grown);
    }

    /// <summary>
    /// The offset without <paramref name="change"/>, of a bone edited since that was put on: <paramref name="under"/> and what the edits added to
    /// <paramref name="put"/>. The move and size put on are taken as they were, not worked out from the pose, which the animation or a turned head has
    /// changed since. An edit above that turned the parent, from <paramref name="putFrame"/> to <paramref name="frame"/>, carried the move along, with the
    /// head turned by <paramref name="head"/> from how it is.
    /// </summary>
    private static BoneOffset Since(BoneOffset offset, MotionTransform change, BoneOffset under, BoneOffset put, Quaternion frame, Quaternion bareFrame, Quaternion putFrame,
        Quaternion keptFrame, Quaternion head)
    {
        var own = Own(offset, put, frame, putFrame, head);
        var move = Carry(under.Position, head * bareFrame * Quaternion.Inverse(head * keptFrame)) +
                   (Small(own) ? Vector3.Zero : Carry(own, head * bareFrame * Quaternion.Inverse(head * frame)));
        var turn = Quaternion.Normalize(Quaternion.Inverse(change.Rotation) * offset.Rotation);
        var grown = offset.Scale - put.Scale;
        return new BoneOffset(Small(move) ? Vector3.Zero : move, Sine(turn) < OffsetConverter.TurnNoise ? Quaternion.Identity : turn,
            Small(grown) ? under.Scale : under.Scale + grown / change.Scale);
    }

    /// <summary>What the bone's own edits since added to its move, that of the edits above off (<see cref="Since"/>).</summary>
    private static Vector3 Own(BoneOffset offset, BoneOffset put, Quaternion frame, Quaternion putFrame, Quaternion head) =>
        offset.Position - Carry(put.Position, head * frame * Quaternion.Inverse(head * putFrame));

    /// <summary>The offset with <paramref name="change"/> under it; the parts the change leaves alone stay bit for bit.</summary>
    private static BoneOffset On(BoneOffset under, MotionTransform change, Quaternion bareFrame, Quaternion frame, Vector3 size) => new(
        change.Position == Vector3.Zero && frame == bareFrame ? under.Position
            : Carry(Vector3.Transform(under.Position, Quaternion.Inverse(bareFrame)) + change.Position, frame),
        change.Rotation == Quaternion.Identity ? under.Rotation : Quaternion.Normalize(change.Rotation * under.Rotation),
        change.Scale == Vector3.One ? under.Scale : (size + under.Scale) * change.Scale - size);

    private static Vector3 Carry(Vector3 move, Quaternion frame) => move == Vector3.Zero ? move : Vector3.Transform(move, frame);

    /// <summary>Whether the offsets differ by float noise at most, as a slider moved and put back leaves them.</summary>
    private static bool Near(BoneOffset a, BoneOffset b) => a == b ||
        Small(a.Position - b.Position) && Small(a.Scale - b.Scale) && Sine(Quaternion.Inverse(a.Rotation) * b.Rotation) < OffsetConverter.TurnNoise;

    private static bool Small(Vector3 value) => Vector3.Abs(value) is var size && MathF.Max(size.X, MathF.Max(size.Y, size.Z)) <= OffsetConverter.Noise;

    /// <summary>The square of the sine of half the turn.</summary>
    private static float Sine(Quaternion turn) => new Vector3(turn.X, turn.Y, turn.Z).LengthSquared();
}
