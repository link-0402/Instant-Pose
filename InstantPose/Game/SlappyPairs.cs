namespace InstantPose.Game;

/// <summary>Whether Slappy &amp; Grabby can be paired from here: not installed or not loaded, loaded without the IPC this reads, or ready.</summary>
internal enum SlappyAvailability : byte
{
    NotInstalled,
    NoIpc,
    Ready,
}

/// <summary>One of Slappy's GPose DPS pairs: the giver's and receiver's game object indices and the spot (0 vagina to 4 right hand).</summary>
internal readonly record struct SlappyPair(int Giver, int Receiver, int Spot);

/// <summary>Slappy &amp; Grabby's GPose DPS pairs, as the Animation window's Slappy section uses them. Nothing throws.</summary>
internal interface ISlappy
{
    SlappyAvailability Availability { get; }

    /// <summary>Whether Slappy's master switch is on; true when Slappy has no such call (an older build) or it can't be read.</summary>
    bool Enabled { get; }

    /// <summary>Whether Slappy's DPS is on (its own switch, not the master one); false when it can't be read.</summary>
    bool DpsOn { get; }

    void TurnOn();

    /// <summary>Slappy's pairs now; empty when they can't be read.</summary>
    IReadOnlyList<SlappyPair> Pairs();

    /// <summary>Adds the pair, or moves the giver's pair there: false when Slappy refused it or can't be reached.</summary>
    bool Add(SlappyPair pair);

    bool Remove(SlappyPair pair);

    void Clear();
}

/// <summary>An actor the Slappy section offers: its identity (object index and address; never shown) and the name the lists show.</summary>
internal readonly record struct SlappyActor(ActorId Id, string Name)
{
    /// <summary>The game object index Slappy's pairs name.</summary>
    public int Index => Id.ObjectIndex;
}

/// <summary>What the Slappy section shows: nothing, a greyed note, the GPose note, the note that Slappy is off, or the form.</summary>
internal enum SlappyStage : byte
{
    Hidden,
    Greyed,
    OutsideGPose,
    Off,
    Form,
}

/// <summary>One of Slappy's pairs as the section lists it: the giver's name and the receiver's spot ("Partner One's left hand").</summary>
internal readonly record struct SlappyRow(SlappyPair Pair, string Giver, string Target);

/// <summary>
/// The Slappy section this frame: its stage, why it is greyed (null otherwise), whether DPS is off, the actors on offer, the picks (null while
/// unpicked or no longer offered), why Add is off (null when it is on), Slappy's pairs and why Slappy refused the last Add.
/// </summary>
internal sealed record SlappyView(SlappyStage Stage, string? Greyed, bool DpsOff, IReadOnlyList<SlappyActor> Actors, SlappyActor? Giver,
    SlappyActor? Receiver, int Spot, string? AddBlocked, IReadOnlyList<SlappyRow> Rows, string? Refused);

/// <summary>
/// Takes a pair out of Slappy once one of its actors no longer has an adult body, wherever the pair was made. Asked each tick, so the window needn't
/// be open. No game access: the offline tests compile this file.
/// </summary>
/// <param name="barred">Whether the actor at an object index may not be in a pair (<see cref="AnimationPlayer.SlappyBars"/>).</param>
internal sealed class SlappyGuard(ISlappy slappy, Func<int, bool> barred)
{
    /// <summary>Whether a pair was taken out since <see cref="Forget"/>, for the section's note.</summary>
    public bool Removed { get; private set; }

    public void Forget() => Removed = false;

    public void Step(bool gposing)
    {
        if (!gposing)
        {
            Removed = false;
            return;
        }
        // Slappy's own switches don't matter: a pair kept while it is off would show again with it on.
        if (slappy.Availability != SlappyAvailability.Ready)
            return;
        foreach (var pair in slappy.Pairs())
            if (barred(pair.Giver) || barred(pair.Receiver))
                Removed |= slappy.Remove(pair);
    }
}

/// <summary>
/// The Animation window's Slappy form, which pairs actors for Slappy &amp; Grabby's GPose DPS through its IPC, one pair at a time. Copied from
/// Instant Edit's <c>Ui/Timeline/SlappyPairs.cs</c>, without its You actor, with the picks prefilled from the window's ticked actors. The picks
/// are kept by actor identity (object index and address), so a pick that leaves the offered actors (a despawn) drops, and a later actor at
/// its index isn't picked. The pairs are read each time the view is built, so
/// pairs made in Slappy's own window show too. No game access: the offline tests compile this file.
/// </summary>
/// <param name="inGPose">Whether GPose is on.</param>
/// <param name="actors">The actors on offer: the tracked GPose actors with an adult human body (<see cref="Adult"/>).</param>
/// <param name="objectName">The name the lists show for the actor at an index, for a pair with an actor not on offer; null when there is none.</param>
internal sealed class SlappyPairs(ISlappy slappy, Func<bool> inGPose, Func<IReadOnlyList<SlappyActor>> actors, Func<int, string?> objectName)
{
    /// <summary>Slappy keeps at most this many pairs.</summary>
    public const int MaxPairs = 16;

    /// <summary>The spots by Slappy's number.</summary>
    public static readonly string[] Spots = ["Vagina", "Anus", "Mouth", "Left hand", "Right hand"];

    public const string PickBoth = "Pick a giver and a receiver.";
    public const string NoIpc = "Update Slappy & Grabby to pair actors from here.";
    public const string Unnamed = "Another actor";

    /// <summary>
    /// Whether a human's body is an adult's: an adult model (<c>xx01</c>; the game's children are <c>xx04</c>) of a known race other than Lalafell,
    /// with the body type Normal or Old. Anything else, unknown values included, isn't.
    /// </summary>
    internal static bool Adult(ushort raceSexId, byte race, byte bodyType) =>
        raceSexId % 100 == 1 && raceSexId / 100 is (>= 1 and <= 10) or (>= 13 and <= 18) && race is 1 or 2 or (>= 4 and <= 8) &&
        bodyType is LookSanitizer.Normal or LookSanitizer.Old;

    // By identity, so an actor spawned later at the same index isn't picked unseen.
    private ActorId? giver, receiver;
    private int spot;
    private string? refused;

    /// <summary>The section now; out of the form's stage it reads nothing from Slappy but its availability.</summary>
    public SlappyView View()
    {
        var availability = slappy.Availability;
        if (availability != SlappyAvailability.Ready)
            return Empty(availability == SlappyAvailability.NotInstalled ? SlappyStage.Hidden : SlappyStage.Greyed,
                availability == SlappyAvailability.NoIpc ? NoIpc : null);
        if (!inGPose())
            return Empty(SlappyStage.OutsideGPose);
        if (!slappy.Enabled)
            return Empty(SlappyStage.Off);
        var offered = actors();
        var pairs = slappy.Pairs();
        var pickedGiver = Find(offered, giver);
        var pickedReceiver = Find(offered, receiver);
        // A pick no longer on offer goes back to none, so a later actor in its slot isn't picked unseen.
        if (pickedGiver == null)
            giver = null;
        if (pickedReceiver == null)
            receiver = null;
        return new SlappyView(SlappyStage.Form, null, !slappy.DpsOn, offered, pickedGiver, pickedReceiver, spot,
            AddBlocked(pickedGiver, pickedReceiver, spot, pairs), [.. pairs.Select(pair => Row(pair, offered, objectName))], refused);
    }

    /// <summary>
    /// With neither picked, the giver and the receiver become the first two of <paramref name="ticked"/> (the window's ticked actors) that are
    /// on offer; one ticked actor picks the giver only.
    /// </summary>
    public void Prefill(IReadOnlyList<ActorId> ticked, IReadOnlyList<SlappyActor> offered)
    {
        if (giver != null || receiver != null)
            return;
        var picks = ticked.Where(id => Find(offered, id) != null).Take(2).ToArray();
        if (picks.Length > 0)
            giver = picks[0];
        if (picks.Length > 1)
            receiver = picks[1];
    }

    public void PickGiver(ActorId actor)
    {
        giver = actor;
        refused = null;
    }

    public void PickReceiver(ActorId actor)
    {
        receiver = actor;
        refused = null;
    }

    public void PickSpot(int picked)
    {
        spot = Math.Clamp(picked, 0, Spots.Length - 1);
        refused = null;
    }

    /// <summary>Adds the picked pair when <paramref name="view"/>, this frame's view, allows it; a refusal shows in the next view.</summary>
    public void Add(SlappyView view)
    {
        if (view.Stage != SlappyStage.Form || view.AddBlocked != null || view.Giver is not { } from || view.Receiver is not { } to)
            return;
        refused = slappy.Add(new SlappyPair(from.Index, to.Index, view.Spot)) ? null : "Slappy & Grabby didn't take that pair.";
    }

    public void Remove(SlappyPair pair) => slappy.Remove(pair);

    public void Clear()
    {
        slappy.Clear();
        refused = null;
    }

    public void TurnOn() => slappy.TurnOn();

    /// <summary>
    /// Why the picks can't be added (null when they can), as Slappy rules: an actor pairs with itself only by a hand, and at 16 pairs only an
    /// add that replaces one of the giver's pairs fits (<see cref="Replaces"/>).
    /// </summary>
    internal static string? AddBlocked(SlappyActor? giver, SlappyActor? receiver, int spot, IReadOnlyList<SlappyPair> pairs)
    {
        if (giver is not { } from || receiver is not { } to)
            return PickBoth;
        if (from.Index == to.Index && !IsHand(spot))
            return "Only a hand can pair an actor with itself.";
        var added = new SlappyPair(from.Index, to.Index, spot);
        if (pairs.Count >= MaxPairs && !pairs.Any(pair => Replaces(added, pair)))
            return $"Slappy & Grabby takes up to {MaxPairs} pairs.";
        return null;
    }

    /// <summary>
    /// Whether Slappy drops <paramref name="existing"/> when it adds <paramref name="added"/> (its DpsPoseAdd): every pair of the same giver,
    /// except the giver's other-hand pair on the same receiver when the new spot is a hand.
    /// </summary>
    internal static bool Replaces(SlappyPair added, SlappyPair existing) =>
        existing.Giver == added.Giver &&
        !(IsHand(added.Spot) && IsHand(existing.Spot) && existing.Spot != added.Spot && existing.Receiver == added.Receiver);

    public static bool IsHand(int spot) => spot is 3 or 4;

    public static string SpotName(int spot) => spot >= 0 && spot < Spots.Length ? Spots[spot] : "Other spot";

    /// <summary>A pair's row: names from the offered actors, else the lists' name for the index, else <see cref="Unnamed"/>.</summary>
    internal static SlappyRow Row(SlappyPair pair, IReadOnlyList<SlappyActor> offered, Func<int, string?> objectName)
    {
        var giver = Name(pair.Giver, offered, objectName);
        var receiver = Name(pair.Receiver, offered, objectName);
        return new SlappyRow(pair, giver, $"{receiver}'s {SpotName(pair.Spot).ToLowerInvariant()}");
    }

    private static string Name(int index, IReadOnlyList<SlappyActor> offered, Func<int, string?> objectName)
    {
        foreach (var actor in offered)
            if (actor.Index == index)
                return actor.Name;
        return objectName(index) is { Length: > 0 } name ? name : Unnamed;
    }

    private static SlappyActor? Find(IReadOnlyList<SlappyActor> offered, ActorId? id)
    {
        foreach (var actor in offered)
            if (actor.Id == id)
                return actor;
        return null;
    }

    private SlappyView Empty(SlappyStage stage, string? greyed = null) => new(stage, greyed, false, [], null, null, spot, PickBoth, [], null);
}
