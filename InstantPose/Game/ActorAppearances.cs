namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="ActorAppearances"/> (<c>AppearanceGame</c>), each on one actor named by object index and address. Every
/// write refuses an index outside the GPose actors and an object that no longer sits at its index. Framework thread only.
/// </summary>
internal interface IAppearanceGame
{
    bool InGPose { get; }

    /// <summary>The tracked GPose actor at the index while it still sits there, or null.</summary>
    LookActor? Tracked(int objectIndex);

    /// <summary>Whether the object table still holds a character at the actor's index and address (tracked or not).</summary>
    bool Exists(LookActor actor);

    /// <summary>Both reads of the actor's look, or null when it can't be read.</summary>
    LookRead? Read(LookActor actor);

    /// <summary>The customize bytes drawn in place by <c>Human.UpdateDrawData</c> (equipment skipped); false when the game refused (a redraw is needed).</summary>
    bool UpdateCustomize(LookActor actor, byte[] customize);

    /// <summary>A gear slot drawn in place by <c>SetEquipmentSlotModel</c>; the game's answer.</summary>
    bool SetGear(LookActor actor, int slot, LookGear gear);

    /// <summary>A weapon loaded in place by <c>LoadWeapon</c>, its <c>DrawData</c> id written too.</summary>
    void SetWeapon(LookActor actor, int slot, LookWeapon weapon);

    void SetGlasses(LookActor actor, int slot, ushort id);

    /// <summary>Hides the hat (an empty head slot is drawn) or shows it, drawn as <paramref name="head"/>: the game's own call draws <c>DrawData</c>'s.</summary>
    void SetHatHidden(LookActor actor, bool hidden, LookGear head);

    void SetVisor(LookActor actor, bool toggled);

    void SetWeaponHidden(LookActor actor, bool hidden);

    void SetVieraEarsHidden(LookActor actor, bool hidden);

    void SetAlpha(LookActor actor, float alpha);

    /// <summary>Writes the parts a redraw rebuilds (<see cref="LookPlanner.Rebuilt"/>) into the actor's <c>DrawData</c> and model container; no draw call.</summary>
    void WriteData(LookActor actor, ActorLook data);

    void DisableDraw(LookActor actor);

    bool IsReadyToDraw(LookActor actor);

    void EnableDraw(LookActor actor);

    bool HasDrawObject(LookActor actor);

    /// <summary>Asks Penumbra to redraw the actor (it runs the redraw itself, over the next frames); false when Penumbra isn't there.</summary>
    bool PenumbraRedraw(LookActor actor);

    /// <summary>Whether the game's files hold the path (<see cref="LookFiles"/>'s face and hair models).</summary>
    bool FileExists(string path);
}

/// <summary>Why the appearance put back runs, which decides how it redraws (p7-map section 5).</summary>
internal enum LookExit
{
    /// <summary>GPose ended: put back on the actors still there, a redraw by disable and enable back to back.</summary>
    GPoseEnded,

    /// <summary>The plugin unloads in GPose: put back, a redraw by Penumbra when it is there (it finishes after we are gone), else back to back.</summary>
    Unload,

    /// <summary>As <see cref="Unload"/> without Penumbra (the Bridge's restore_check, for p7-map open check 10).</summary>
    UnloadWithoutPenumbra,

    /// <summary>The zone changed: every baseline and redraw forgotten, nothing written.</summary>
    ZoneChanged,

    /// <summary>Logout: as <see cref="ZoneChanged"/>.</summary>
    Logout,
}

/// <summary>A redraw under way: the actor disabled and waiting for <c>IsReadyToDraw</c>, then enabled and waiting for its new draw object.</summary>
internal sealed class LookRedraw(LookActor actor, ActorLook? target)
{
    public LookActor Actor { get; } = actor;

    /// <summary>The look the redraw draws; its toggles are set again once the new draw object is there, where they read otherwise. Null: none are.</summary>
    public ActorLook? Target { get; } = target;

    /// <summary>Whether <c>EnableDraw</c> was called.</summary>
    public bool Enabled { get; set; }

    /// <summary>Frames in the current stage, and since the disable.</summary>
    public int Frames { get; set; }

    public int TotalFrames { get; set; }

    /// <summary>Whether the enable came after <see cref="ActorAppearances.MaxWaitFrames"/> without <c>IsReadyToDraw</c>.</summary>
    public bool TimedOut { get; set; }
}

/// <summary>What a set did: the parts changed, those the sanitizer made fit, why it redrew, how (<see cref="Path"/>), <c>UpdateDrawData</c>'s and each gear slot's answer.</summary>
internal sealed record LookOutcome(LookActor Actor, LookFields Changed, LookFields Fitted, LookFields RedrawCause, string Path, bool? UpdateDrawData,
    IReadOnlyList<(int Slot, bool Answer)> Gear, bool Redrawing)
{
    /// <summary>The hat and weapon toggles set in place that didn't take: Glamourer answers the game's call with its own state's value.</summary>
    public LookFields Refused { get; init; }

    /// <summary>Whether a hat was picked under one Glamourer hides for the plugins route, and it couldn't be shown.</summary>
    public bool HatKept { get; init; }

    /// <summary>What to tell the user about <see cref="HatKept"/> or <see cref="Refused"/>, or null.</summary>
    public string? RefusedNote => HatKept ? "The hat is on but still hidden: Glamourer couldn't show it."
        : Refused == LookFields.None ? null
        : $"Another plugin, probably Glamourer, keeps the {(Refused == LookFields.HatHidden ? "hat" : Refused == LookFields.WeaponHidden ? "weapons" : "hat and weapons")} as they were. "
          + "Switch this actor's route to Plugins, or change it in Glamourer.";
}

/// <summary>What a put back did for one actor: how, the drawn parts and the <c>DrawData</c> parts it wrote.</summary>
internal sealed record LookRestore(LookActor Actor, string Path, LookFields Drawn, LookFields Data);

/// <summary>
/// The appearance setter (p7-map row P7.1): an actor's look changed in place where <see cref="LookPlanner"/> allows, else written into its
/// <c>DrawData</c> (the whole drawn look with the change, so the redraw keeps what is drawn now) and redrawn by <c>DisableDraw</c>, waiting for
/// <c>IsReadyToDraw</c> (at least <see cref="MinDisabledFrames"/> frames, Brio's <c>ActorRedrawService.DrawWhenReady</c>), <c>EnableDraw</c>,
/// then the toggles set again once its new draw object is there; an <c>UpdateDrawData</c> the game refuses falls back to the redraw
/// (Ktisis's <c>CustomizeEditor.UpdateCustomizeData</c>). Every write passes the guard first: an object index in the GPose range
/// (<see cref="GPoseIndices"/>, so never your real character 0 or the world below 200), a tracked GPose actor still at its address, and GPose
/// on for a set. A customize whose face or hair has no model file is refused (<see cref="LookFiles"/>). The first touch of an actor takes its
/// baseline (<see cref="AppearanceBaseline"/>); <see cref="Exit"/> puts the touched parts back. Every set registers the parts it changed, in
/// place or by a redraw, in the override table (<see cref="Overrides"/>, P7.2), which the create hook replays at every redraw of that actor,
/// and gives every part the table holds that it asks for its value, changed or not; the table drops an actor that goes and is emptied first
/// thing on every exit, so no put back is replayed over. A set that redraws then asks <c>dropLook</c> to drop the Glamourer state Instant Pose
/// put on the actor when it is our spawn (p7-map decision 2's fallback, <see cref="ActorSpawns.DropLook"/>): Glamourer records that state as
/// fixed and draws it over <c>DrawData</c> at a redraw (the 2026-12-05 round's failure 2); the drop comes after the disable, before the enable.
/// A set that changes anything on an actor <c>looked</c> says still carries that state redraws even where in place would do, so the drop
/// comes first: in place, Glamourer puts the state's values back over the change (the recheck of ba99eae, check 3), and the copied look isn't
/// in <c>DrawData</c>, which a drop in place would leave for the next redraw to draw; the redraw writes the whole drawn look there first.
/// The drop keeps the colours of Glamourer's advanced customization the set doesn't ask to change (<see cref="LookColours"/>); a set that
/// does change one of those redraws again (<c>recolours</c>), as Glamourer holds it too, and a revert puts them all back.
/// An actor this code disabled is never left undrawn: an actor going, GPose's end and an unload enable it at once, and a wait past
/// <see cref="MaxWaitFrames"/> enables it anyway. No plugin's state is read or written here (the drop above is the callback's); the only plugin call is Penumbra's redraw on unload.
/// No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="overridesChanged">Hands the hooks each new snapshot of the override table (on while it holds an entry).</param>
/// <param name="dropLook">Drops the Glamourer state Instant Pose put on the actor when it is our spawn, but for the colours the edit leaves; why it couldn't, or null.</param>
/// <param name="looked">Whether the actor is our spawn still carrying that state (what <paramref name="dropLook"/> would drop).</param>
/// <param name="standIn">
/// Whether the object at the index is a GPose Together stand-in following its source (<see cref="ActorSpawns.FollowsSource"/>): Glamourer
/// takes it for the real player, so its hooks veto a game call on it or write the change into that player's state. The guard refuses it.
/// </param>
/// <param name="recolours">Whether the edit changes a colour a drop kept on the actor, our spawn.</param>
/// <param name="coloursBack">Puts the colours sets on our spawn dropped since its first change back on; why it couldn't, or null.</param>
/// <param name="hiddenHat">The hat the plugins route had Glamourer hide on the actor at the index, or null (<see cref="ActorLinks.HiddenHat"/>).</param>
/// <param name="hatUnder">Told the hat a set or a revert leaves under a hidden one, not drawn (<see cref="ActorLinks.HatUnder"/>).</param>
/// <param name="showHat">Has Glamourer show the hat it hides for the plugins route again; whether it did.</param>
internal sealed class ActorAppearances(IAppearanceGame game, Action<string>? warn = null, Action<LookOverride[]>? overridesChanged = null,
    Func<LookActor, LookEdit, string?>? dropLook = null, Func<LookActor, bool>? looked = null, Func<int, bool>? standIn = null,
    Func<LookActor, LookEdit, bool>? recolours = null, Func<LookActor, string?>? coloursBack = null, Func<int, LookGear?>? hiddenHat = null,
    Action<int, LookGear>? hatUnder = null, Func<int, ActorLook, bool>? showHat = null)
{
    /// <summary>Frames a disabled actor waits before <c>IsReadyToDraw</c> is asked (Brio's <c>dontStartFor: 2</c>).</summary>
    public const int MinDisabledFrames = 2;

    /// <summary>Frames a redraw stage waits (Brio's 100 tries): then the actor is enabled anyway, or the wait for its draw object ends.</summary>
    public const int MaxWaitFrames = 100;

    /// <summary>Frames after a hat was hidden here in which its slot may still name it: the empty head loads first.</summary>
    public const int HatFrames = 60;

    public const string AlreadyRedrawing = "The actor is already redrawing.";

    public const string NotGPosing = "Look changes only work in GPose.";

    public const string StandInLook =
        "Penumbra links this stand-in to the player it stands in for, so look changes would land on that player.";

    // The parts set by their own game call, in place, by a set or a put back.
    private const LookFields Direct = LookFields.Weapons | LookFields.Glasses | LookFields.Toggles | LookFields.Alpha;

    // The toggles whose game call Glamourer's hooks can answer with its own value.
    private const LookFields VetoedToggles = LookFields.HatHidden | LookFields.WeaponHidden;

    private readonly Dictionary<int, LookRedraw> redraws = [];

    /// <summary>The first-touch reads and touched parts of each actor changed. Framework thread only.</summary>
    public AppearanceBaseline Baseline { get; } = new();

    /// <summary>The values the create hook replays at each redraw, per actor. Framework thread only.</summary>
    public LookOverrides Overrides { get; } = new(overridesChanged);

    /// <summary>The redraws under way, by object index.</summary>
    public IReadOnlyCollection<LookRedraw> Redraws => redraws.Values;

    /// <summary>
    /// Why the look of the actor at the index is someone else's to change, or null: another GPose Together member's spawn made here (G4b,
    /// <c>RemoteActors.LookRefusal</c>, which lets its own look through), while Together runs. The guard refuses it as it refuses a stand-in.
    /// </summary>
    public Func<int, string?>? Refusal { get; set; }

    /// <summary>The last set's outcome, for the reports.</summary>
    public LookOutcome? Last { get; private set; }

    /// <summary>Redraws finished since the plugin started, and those whose enable or draw object wait ran out.</summary>
    public int RedrawsDone { get; private set; }

    public int RedrawsTimedOut { get; private set; }

    /// <summary>The redraw under way for the actor at the index, or null.</summary>
    public LookRedraw? Redrawing(int objectIndex) => redraws.GetValueOrDefault(objectIndex);

    /// <summary>Why an object index is never written (outside the GPose actors), or null.</summary>
    public static string? OutOfRange(int objectIndex) => GPoseIndices.InRange(objectIndex)
        ? null
        : "Only GPose actors' looks can be changed, never your real character or others in the world.";

    /// <summary>
    /// The guard for a set, a revert and a <c>.chara</c> apply, and the Appearance tabs' refusal: the tracked GPose actor at the index, in GPose,
    /// not a stand-in following its source; or why not.
    /// </summary>
    public (LookActor? Actor, string? Problem) Resolve(int objectIndex)
    {
        var resolved = ResolveRead(objectIndex);
        if (resolved.Actor != null && standIn?.Invoke(objectIndex) == true)
            return (null, StandInLook);
        if (resolved.Actor != null && Refusal?.Invoke(objectIndex) is { } refused)
            return (null, refused);
        return resolved;
    }

    /// <summary>
    /// <see cref="Resolve"/> for a read only (a scene capture's look): a stand-in following its source is taken too, as a read makes no game
    /// call Glamourer's hooks could take for the real player.
    /// </summary>
    public (LookActor? Actor, string? Problem) ResolveRead(int objectIndex)
    {
        if (OutOfRange(objectIndex) is { } outside)
            return (null, outside);
        if (!game.InGPose)
            return (null, NotGPosing);
        if (game.Tracked(objectIndex) is not { } actor || !game.Exists(actor))
            return (null, "The actor is gone.");
        return (actor, null);
    }

    /// <summary>Whether Glamourer hides the actor's hat for the plugins route.</summary>
    public bool HidesHat(int objectIndex) => hiddenHat?.Invoke(objectIndex) != null;

    /// <summary>The look of the tracked actor at the index, read only (no baseline taken), a hidden hat in its head slot, or null.</summary>
    public LookRead? Read(int objectIndex) => game.Tracked(objectIndex) is { } actor ? Read(actor, Baseline.Find(objectIndex)) : null;

    /// <summary>
    /// The actor's look with a hidden hat in its head slot, which the game draws empty: the hat hidden here (<see cref="LookBaseline.Hat"/>), else
    /// <c>DrawData</c>'s, so whatever edits, redraws, saves or shows it again has it. A hat drawn though the game's flag hides it reads as shown
    /// (Glamourer shows one without the flag), but for the <see cref="HatFrames"/> after one was hidden here, when the slot may still name it.
    /// One Glamourer hides for the plugins route, without the flag too, keeps reading as shown (<see cref="LookRead.HatOff"/>).
    /// </summary>
    private LookRead? Read(LookActor actor, LookBaseline? baseline)
    {
        if (game.Read(actor) is not { } read)
            return null;
        if (!read.Human)
            return read;
        if (!read.Drawn.HatHidden)
            return read.Drawn.Gear[GearSlot.Head].Id == 0 && hiddenHat?.Invoke(actor.ObjectIndex) is { } hat
                ? read with { Drawn = read.Drawn.WithHead(hat), HatOff = true }
                : read;
        var ours = baseline?.Actor == actor ? baseline : null;
        return read with
        {
            Drawn = read.Drawn.Gear[GearSlot.Head].Id != 0 && ours is not { HatSettling: > 0 }
                ? read.Drawn with { HatHidden = false }
                : read.Drawn.WithHead(ours?.Hat ?? read.Data.Gear[GearSlot.Head]),
        };
    }

    /// <summary>
    /// Sets the actor's look to <paramref name="target"/> (a whole look: the parts not changed as they are drawn now), after the sanitizer for
    /// the parts in <paramref name="asked"/>; <paramref name="forceRedraw"/> redraws even when in place would do (p7-map open check 2).
    /// <paramref name="picked"/>: the user picked the asked colour itself, so one set in Glamourer over it goes even when the byte is the same.
    /// <paramref name="worn"/>: the hat worn before the plugins route sent the hat toggle just now, as the head slot follows some frames later.
    /// The outcome, or why it was refused (nothing written then).
    /// </summary>
    public (LookOutcome? Outcome, string? Problem) Set(int objectIndex, ActorLook target, LookFields asked, bool forceRedraw = false, bool picked = false,
        LookGear? worn = null)
    {
        var (resolved, problem) = Resolve(objectIndex);
        if (resolved is not { } actor)
            return (null, problem);
        if (redraws.ContainsKey(objectIndex))
            return (null, "The actor is redrawing. Try again in a moment.");
        if (target.Problem is { } bad)
            return (null, $"The look can't be written: {bad}.");
        if ((asked & LookFields.Alpha) != 0 && (!float.IsFinite(target.Alpha) || target.Alpha is < 0 or > 1))
            return (null, $"Transparency {target.Alpha} must be 0 to 1.");
        if ((asked & LookFields.ModelId) != 0 && target.ModelId < 0)
            return (null, $"Model id {target.ModelId} can't be negative.");
        if (Read(actor, Baseline.Find(objectIndex)) is not { } now)
            return (null, "Couldn't read the actor's look. It may still be loading.");
        var customize = (byte[])target.Customize.Clone();
        if (LookSanitizer.Sanitize(customize, asked) is { } unfit)
            return (null, unfit);
        if (LookFiles.Problem(customize, asked, target.ModelId, game.FileExists) is { } missing)
            return (null, missing);
        var fitted = target with { Customize = customize };
        var head = LookBits.GearSlot(GearSlot.Head);
        var justHidden = worn != null && HidesHat(objectIndex);
        // Shown just now, its slot is still empty.
        if (worn is { } hat && !justHidden && now.Drawn.Gear[GearSlot.Head].Id == 0)
            now = now with { Drawn = now.Drawn.WithHead(hat) };
        // A hat asked for without the toggle is put on to be seen, whoever hides the one before.
        var picksHat = (asked & (head | LookFields.HatHidden)) == head && fitted.Gear[GearSlot.Head].Id != 0;
        if (fitted.HatHidden && !justHidden && picksHat)
            fitted = fitted with { HatHidden = false };
        var hatOff = justHidden || now.HatOff && !(worn == null && picksHat && showHat?.Invoke(objectIndex, fitted) == true);
        var changed = now.Drawn.Diff(fitted);
        // The toggle asked for sets the game's flag too where a hat was drawn over it.
        if ((asked & LookFields.HatHidden) != 0 && now.Data.HatHidden != fitted.HatHidden)
            changed |= LookFields.HatHidden;
        // A change on our spawn still carrying its copied Glamourer state redraws, so the redraw drops the state before the change is drawn.
        var edit = new LookEdit(now.Drawn, fitted, asked);
        var carries = looked?.Invoke(actor) == true;
        var dropping = changed != LookFields.None && carries;
        var recolouring = !dropping && (changed != LookFields.None || picked) && recolours?.Invoke(actor, edit) == true;
        var plan = LookPlanner.Plan(changed, now.Human, forceRedraw || dropping || recolouring);
        List<(int, bool)> gear = [];
        // Every part the table holds that this set asks for takes the set's value, changed or not (a full look's 0 or own gear over an NPC's,
        // the 2026-12-05 round's failure 3), so a later redraw never replays an older value than the one asked for. When the redraw drops a
        // Glamourer state, every part held does: a design or MCDF put on since drew over it, and without the state the old value would show again.
        Overrides.Update(actor, fitted, carries && plan.Redraw ? LookOverrides.Kept : asked);
        if (!plan.Redraw && changed == LookFields.None)
            return (Last = new LookOutcome(actor, changed, LookFields.None, LookFields.None, "nothing changed", null, gear, false), null);
        Baseline.Touch(actor, now, changed, LookFields.None).Hat = fitted.HatHidden ? fitted.Gear[GearSlot.Head] : null;
        var refused = LookFields.None;
        var redraw = plan.Redraw;
        var path = forceRedraw && plan.RedrawCause == LookFields.None ? "redraw (asked for)"
            : dropping && plan.RedrawCause == LookFields.None ? "redraw (drops the copied Glamourer look)"
            : recolouring && plan.RedrawCause == LookFields.None ? "redraw (changes a colour set in Glamourer)" : redraw ? "redraw" : "in place";
        bool? updated = null;
        if (!redraw && (changed & LookFields.Customize) != 0)
        {
            updated = game.UpdateCustomize(actor, fitted.Customize);
            if (updated == false)
            {
                redraw = true;
                path = "redraw (UpdateDrawData refused the change)";
            }
        }
        // The parts this set changed are ours to replay at any later redraw, set in place or not (an in place change is lost to the drawn look
        // as found otherwise, the 2026-12-05 round's failure 4); the rest of what a redraw writes into DrawData is the drawn look as found.
        Overrides.Register(actor, fitted, changed);
        // A hat Glamourer hides isn't drawn in place, as one the game's flag hides isn't: it is kept for when it shows again.
        var drawnHere = changed;
        if ((changed & head) != 0 && hatOff)
        {
            drawnHere &= ~head;
            hatUnder?.Invoke(objectIndex, fitted.Gear[GearSlot.Head]);
        }
        if (redraw)
        {
            // The whole drawn look with the change goes into DrawData, so a redraw of an actor Glamourer drew, or one changed in place
            // before, keeps what is drawn now.
            var data = now.Data.Merge(fitted, LookPlanner.Rebuilt);
            var baseline = Baseline.Touch(actor, now, LookFields.None, now.Data.Diff(data) & LookPlanner.Rebuilt);
            Apply(actor, fitted, changed & LookFields.Alpha);
            game.WriteData(actor, data);
            game.DisableDraw(actor);
            redraws[objectIndex] = new LookRedraw(actor, fitted);
            // p7-map decision 2's fallback: the Glamourer state put on our spawn goes before the enable, or it is drawn over DrawData.
            // Asked before the drop, a forced redraw that changes nothing included: once it is gone, a put back aims DrawData at the drawn look.
            var carried = looked?.Invoke(actor) == true;
            if (dropLook?.Invoke(actor, edit) is { } kept)
                warn?.Invoke($"Actor {objectIndex}: {kept}");
            else if (carried)
                baseline.CopiedLookDropped = true;
        }
        else
        {
            gear = DrawGear(actor, fitted, drawnHere);
            Apply(actor, fitted, changed & Direct);
            // The game's flag is set by the call itself, unless a plugin's hook on it said otherwise.
            if ((changed & VetoedToggles) != 0 && game.Read(actor) is { } after)
                refused = after.Data.Diff(fitted) & changed & VetoedToggles;
        }
        return (Last = new LookOutcome(actor, changed, target.Diff(fitted), plan.RedrawCause, path, updated, gear, redraw)
        {
            Refused = refused, HatKept = hatOff && worn == null && picksHat,
        }, null);
    }

    /// <summary>Whether a change here put <paramref name="hat"/> on the actor.</summary>
    public bool OwnHat(int objectIndex, LookGear hat) => Overrides.Find(objectIndex) is { } held && game.Tracked(objectIndex) == held.Actor
        && (held.Fields & LookBits.GearSlot(GearSlot.Head)) != 0 && held.Values.Gear[GearSlot.Head] == hat;

    /// <summary>Draws a hat put on here, as Glamourer shows the one from before again; a redraw under way draws it already.</summary>
    public void DrawHat(int objectIndex, LookGear hat)
    {
        if (!redraws.ContainsKey(objectIndex) && Resolve(objectIndex).Actor is { } actor)
            game.SetGear(actor, GearSlot.Head, hat);
    }

    /// <summary>
    /// Draws the actor again with nothing changed (the actor list's Redraw): no look is written, so <c>DrawData</c>, a plugin's state and our
    /// overrides are drawn as at any redraw, and stepped like a set's. No toggle is set after it either, so a stand-in or another member's spawn is
    /// taken too. Why not, or null.
    /// </summary>
    public string? Redraw(int objectIndex)
    {
        var (resolved, problem) = ResolveRead(objectIndex);
        if (resolved is not { } actor)
            return problem;
        if (redraws.ContainsKey(objectIndex))
            return AlreadyRedrawing;
        if (!game.HasDrawObject(actor))
            return "The actor isn't drawn right now.";
        game.DisableDraw(actor);
        redraws[objectIndex] = new LookRedraw(actor, null);
        return null;
    }

    /// <summary>
    /// The Appearance window's revert (p7-map section 5): the actor back to its first-touch look, in GPose, only while the baseline's actor (the
    /// same index and address) is the tracked one there. Its override goes first, so a redraw rebuilds from <c>DrawData</c> as first read rather
    /// than replaying our values; then the put back's aims (<see cref="LookBaseline.Targets"/>) in place where the plan allows, else
    /// <c>DrawData</c> as first read and a redraw stepped like a set's; on our spawn whose copied Glamourer look a set dropped, <c>DrawData</c>
    /// takes the drawn aim instead (<see cref="LookBaseline.CopiedLookDropped"/>) and the Glamourer colours sets dropped go on again, before the
    /// enable of a redraw. A spawn carrying a Glamourer state again (the one from before a design, back on as the design came off) redraws and
    /// drops it as a set does: it holds the edits. No sanitizer or file check: the look was the game's. The baseline is
    /// forgotten, so the next change takes a new first touch. The outcome, or why nothing was written.
    /// </summary>
    public (LookOutcome? Outcome, string? Problem) Revert(int objectIndex)
    {
        var (resolved, problem) = Resolve(objectIndex);
        if (resolved is not { } actor)
            return (null, problem);
        if (redraws.ContainsKey(objectIndex))
            return (null, "The actor is redrawing. Try again in a moment.");
        if (Baseline.Find(objectIndex) is not { } baseline || baseline.Actor != actor)
            return (null, "This actor has no look changes to revert.");
        if (Read(actor, baseline) is not { } now)
            return (null, "Couldn't read the actor's look. It may still be loading.");
        Overrides.Remove(objectIndex);
        Baseline.Forget(objectIndex);
        var (drawn, data) = baseline.Targets(now);
        var changed = now.Drawn.Diff(drawn);
        var dataChanged = now.Data.Diff(data) & LookPlanner.Rebuilt;
        var plan = LookPlanner.Plan(changed, now.Human);
        // Glamourer holds no transparency: one that goes back alone leaves the state on.
        var dropping = (changed & ~LookFields.Alpha) != LookFields.None && looked?.Invoke(actor) == true;
        var redraw = plan.Redraw || dropping;
        var path = dropping ? "revert by redraw (drops the Glamourer look)" : redraw ? "revert by redraw" : "revert in place";
        bool? updated = null;
        if (!redraw && (changed & LookFields.Customize) != 0)
        {
            updated = game.UpdateCustomize(actor, drawn.Customize);
            if (updated == false)
            {
                redraw = true;
                path = "revert by redraw (UpdateDrawData refused the change)";
            }
        }
        // As in a set: a hat Glamourer hides stays undrawn.
        var head = LookBits.GearSlot(GearSlot.Head);
        var under = now.HatOff && (changed & head) != 0;
        if (under)
            hatUnder?.Invoke(objectIndex, drawn.Gear[GearSlot.Head]);
        List<(int, bool)> gear = [];
        if (redraw)
        {
            Apply(actor, drawn, changed & LookFields.Alpha);
            // Without the state only DrawData holds the look: the whole of it, as a set's redraw writes it.
            game.WriteData(actor, dropping ? now.Data.Merge(drawn, LookPlanner.Rebuilt) : data);
            game.DisableDraw(actor);
            redraws[objectIndex] = new LookRedraw(actor, drawn);
            if (dropping && dropLook?.Invoke(actor, new LookEdit(now.Drawn, drawn, baseline.Touched)) is { } kept)
            {
                warn?.Invoke($"Actor {objectIndex}: {kept}");
                game.WriteData(actor, data);
            }
        }
        else
        {
            gear = DrawGear(actor, drawn, under ? changed & ~head : changed);
            Apply(actor, drawn, changed & Direct);
            if (dataChanged != LookFields.None)
                game.WriteData(actor, data);
        }
        if (coloursBack?.Invoke(actor) is { } lost)
            warn?.Invoke($"Actor {objectIndex}: {lost}");
        if (changed == LookFields.None && dataChanged == LookFields.None)
            path = "nothing to revert";
        return (Last = new LookOutcome(actor, changed, LookFields.None, plan.RedrawCause, path, updated, gear, redraw), null);
    }

    /// <summary>
    /// Another look went on the actor at the index through Glamourer, not one of our spawns: the parts edited before it are no longer replayed
    /// at a redraw, and the next edit goes back to that look (a transparency, which Glamourer holds none of, still to its own).
    /// </summary>
    public void LookPut(int objectIndex)
    {
        Overrides.Remove(objectIndex);
        Baseline.Put(objectIndex, null);
    }

    /// <summary>
    /// Called every framework tick: steps each redraw. A disabled actor is enabled once <c>IsReadyToDraw</c> says so (not before
    /// <see cref="MinDisabledFrames"/>; anyway after <see cref="MaxWaitFrames"/>); an enabled one, once its draw object is there, gets the toggles
    /// it reads otherwise than the redraw's look. An actor no longer at its index is dropped with no call; outside GPose a redraw is finished at once.
    /// </summary>
    public void Step()
    {
        foreach (var baseline in Baseline.Entries)
            if (baseline.HatSettling > 0)
                baseline.HatSettling--;
        foreach (var redraw in redraws.Values.ToList())
        {
            var actor = redraw.Actor;
            if (!game.Exists(actor))
            {
                redraws.Remove(actor.ObjectIndex);
                continue;
            }
            if (!game.InGPose)
            {
                Finish(redraw);
                redraws.Remove(actor.ObjectIndex);
                continue;
            }
            redraw.Frames++;
            redraw.TotalFrames++;
            if (!redraw.Enabled)
            {
                if (redraw.Frames < MinDisabledFrames)
                    continue;
                var ready = game.IsReadyToDraw(actor);
                if (!ready && redraw.Frames < MaxWaitFrames)
                    continue;
                if (!ready)
                {
                    redraw.TimedOut = true;
                    RedrawsTimedOut++;
                    warn?.Invoke($"Actor {actor.ObjectIndex} wasn't ready to draw after {MaxWaitFrames} frames: enabled anyway.");
                }
                game.EnableDraw(actor);
                redraw.Enabled = true;
                redraw.Frames = 0;
                continue;
            }
            if (!game.HasDrawObject(actor))
            {
                if (redraw.Frames < MaxWaitFrames)
                    continue;
                redraw.TimedOut = true;
                RedrawsTimedOut++;
                warn?.Invoke($"Actor {actor.ObjectIndex} had no draw object {MaxWaitFrames} frames after the redraw: its toggles weren't set again.");
                redraws.Remove(actor.ObjectIndex);
                continue;
            }
            if (redraw.Target is { } target && game.Read(actor) is { } read)
                Apply(actor, target, read.Drawn.Diff(target) & LookFields.Toggles);
            redraws.Remove(actor.ObjectIndex);
            RedrawsDone++;
        }
    }

    /// <summary>
    /// The tracker dropped the actor at the index: its override goes first (so the enable below replays nothing), its baseline is forgotten
    /// unwritten, and a redraw that disabled it enables it now if it is still there (GPose's end drops every actor while they still sit at their
    /// indices), then is dropped.
    /// </summary>
    public void ActorGone(int objectIndex)
    {
        Overrides.Remove(objectIndex);
        Baseline.Forget(objectIndex);
        if (redraws.Remove(objectIndex, out var redraw))
            Finish(redraw);
    }

    /// <summary>
    /// The exit path (p7-map section 5). Every exit first empties the override table, which turns the hooks off, so a put back's redraw
    /// below is the game's own. A zone change, logout and GPose's end forget every baseline and redraw with no game call: the exit runs
    /// a tick after the game's own, which takes the GPose actors (200 and up, the only ones ever edited) down with GPose, so nothing of theirs is
    /// left to put back and a freed actor must not be drawn. An unload in GPose first enables every actor a redraw left disabled, then put back each baseline's touched parts on the actor it came from, while it is
    /// still a tracked GPose actor at its address: in place where the plan allows, else <c>DrawData</c> as first read and a redraw that can't
    /// wait frames (Penumbra's on unload when it is there, else disable and enable back to back), the toggles set before it. A baseline whose
    /// actor <paramref name="deletedNext"/> names (our spawns, deleted right after) is forgotten unwritten. What each put back did.
    /// </summary>
    public List<LookRestore> Exit(LookExit exit, Func<int, bool>? deletedNext = null)
    {
        var results = new List<LookRestore>();
        Overrides.Clear();
        if (exit is LookExit.ZoneChanged or LookExit.Logout or LookExit.GPoseEnded)
        {
            redraws.Clear();
            Baseline.TakeAll();
            return results;
        }
        foreach (var redraw in redraws.Values.ToList())
            Finish(redraw);
        redraws.Clear();
        foreach (var baseline in Baseline.TakeAll())
        {
            try
            {
                results.Add(deletedNext?.Invoke(baseline.Actor.ObjectIndex) == true
                    ? new LookRestore(baseline.Actor, "left: our spawn is deleted next", LookFields.None, LookFields.None)
                    : PutBack(baseline, exit));
            }
            catch (Exception e)
            {
                warn?.Invoke($"Putting the look of actor {baseline.Actor.ObjectIndex} back failed ({exit}): {e.GetType().Name}: {e.Message}");
                results.Add(new LookRestore(baseline.Actor, $"failed: {e.Message}", LookFields.None, LookFields.None));
            }
        }
        return results;
    }

    /// <summary>A redraw ended early: the actor enabled now if it was disabled and is still there (in the GPose range).</summary>
    private void Finish(LookRedraw redraw)
    {
        if (!redraw.Enabled && GPoseIndices.InRange(redraw.Actor.ObjectIndex) && game.Exists(redraw.Actor))
            game.EnableDraw(redraw.Actor);
        redraw.Enabled = true;
    }

    private LookRestore PutBack(LookBaseline baseline, LookExit exit)
    {
        var actor = baseline.Actor;
        // The guard for a put back: GPose may have just ended, but the actor must still be the tracked GPose actor the baseline came from.
        if (OutOfRange(actor.ObjectIndex) != null || game.Tracked(actor.ObjectIndex) != actor || !game.Exists(actor))
        {
            warn?.Invoke($"Actor {actor.ObjectIndex} isn't the one whose look was changed ({exit}): its look was left as it is.");
            return new LookRestore(actor, "left: the actor changed or went", LookFields.None, LookFields.None);
        }
        if (Read(actor, baseline) is not { } now)
            return new LookRestore(actor, "left: the look can't be read", LookFields.None, LookFields.None);
        var (drawn, data) = baseline.Targets(now);
        var changed = now.Drawn.Diff(drawn);
        var dataChanged = now.Data.Diff(data) & LookPlanner.Rebuilt;
        if (changed == LookFields.None && dataChanged == LookFields.None)
            return new LookRestore(actor, "nothing to put back", LookFields.None, LookFields.None);
        var redraw = LookPlanner.Plan(changed, now.Human).Redraw;
        if (!redraw && (changed & LookFields.Customize) != 0 && !game.UpdateCustomize(actor, drawn.Customize))
            redraw = true;
        if (!redraw)
        {
            DrawGear(actor, drawn, changed);
            Apply(actor, drawn, changed & Direct);
            if (dataChanged != LookFields.None)
                game.WriteData(actor, data);
            return new LookRestore(actor, "in place", changed, dataChanged);
        }
        // No frame can be waited for: the toggles go first, then DrawData as first read and the redraw.
        Apply(actor, drawn, changed & (LookFields.Toggles | LookFields.Alpha));
        game.WriteData(actor, data);
        if (exit == LookExit.Unload && game.PenumbraRedraw(actor))
            return new LookRestore(actor, "redraw (Penumbra)", changed, dataChanged);
        game.DisableDraw(actor);
        game.EnableDraw(actor);
        return new LookRestore(actor, "redraw (disable and enable back to back)", changed, dataChanged);
    }

    /// <summary>Draws the gear slots in <paramref name="fields"/> as <paramref name="look"/> has them, a hidden hat left undrawn; each slot's answer.</summary>
    private List<(int Slot, bool Answer)> DrawGear(LookActor actor, ActorLook look, LookFields fields)
    {
        var answers = new List<(int, bool)>();
        for (var slot = 0; slot < ActorLook.GearSlots; slot++)
            if ((fields & LookBits.GearSlot(slot)) != 0 && !(slot == GearSlot.Head && look.HatHidden))
                answers.Add((slot, game.SetGear(actor, slot, look.Gear[slot])));
        return answers;
    }

    /// <summary>Sets <paramref name="fields"/> of the parts with a game call of their own (weapons, glasses, toggles with the Viera ears, alpha) to <paramref name="look"/>'s.</summary>
    private void Apply(LookActor actor, ActorLook look, LookFields fields)
    {
        for (var slot = 0; slot < ActorLook.WeaponSlots; slot++)
            if ((fields & LookBits.WeaponSlot(slot)) != 0)
                game.SetWeapon(actor, slot, look.Weapons[slot]);
        for (var slot = 0; slot < ActorLook.GlassesSlots; slot++)
            if ((fields & LookBits.GlassesSlot(slot)) != 0)
                game.SetGlasses(actor, slot, look.Glasses[slot]);
        if ((fields & LookFields.HatHidden) != 0)
        {
            game.SetHatHidden(actor, look.HatHidden, look.Gear[GearSlot.Head]);
            if (Baseline.Find(actor.ObjectIndex) is { } baseline)
                baseline.HatSettling = look.HatHidden ? HatFrames : 0;
        }
        if ((fields & LookFields.VisorToggled) != 0)
            game.SetVisor(actor, look.VisorToggled);
        if ((fields & LookFields.WeaponHidden) != 0)
            game.SetWeaponHidden(actor, look.WeaponHidden);
        if ((fields & LookFields.VieraEarsHidden) != 0)
            game.SetVieraEarsHidden(actor, look.VieraEarsHidden);
        if ((fields & LookFields.Alpha) != 0)
            game.SetAlpha(actor, look.Alpha);
    }
}
