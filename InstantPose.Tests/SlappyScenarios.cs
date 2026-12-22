using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The Animation window's Slappy &amp; Grabby form: hidden, greyed, outside GPose, Slappy off, DPS off, the prefill, the Add rules and the pair
/// rows. Ported from Instant Edit's <c>Tests/ExportContextRegression/UiViewModelScenarios.cs</c> (<c>FakeSlappy</c>, <c>RunSlappyPairs</c>),
/// without its You actor.
/// </summary>
internal static class SlappyScenarios
{
    public static void Run()
    {
        Scenarios.Run(Pairs);
        Scenarios.Run(OnlyAdults);
        Scenarios.Run(PairsWithAChildGo);
    }

    /// <summary>A pair goes the tick its giver or receiver may no longer be in one, whatever Slappy's switches say; the others stay.</summary>
    static void PairsWithAChildGo()
    {
        var slappy = new FakeSlappy();
        var barred = new HashSet<int>();
        var guard = new SlappyGuard(slappy, barred.Contains);
        SlappyPair first = new(201, 202, 0), second = new(203, 204, 2), third = new(205, 201, 3);
        slappy.Current.AddRange([first, second, third]);

        guard.Step(true);
        Assertions.Require(slappy.Current.Count == 3 && !guard.Removed, "slappy: pairs of adults stay");
        barred.Add(204);
        guard.Step(true);
        Assertions.Require(slappy.Current.SequenceEqual([first, third]) && guard.Removed, "slappy: a receiver that becomes a child takes its pair out");
        guard.Forget();
        guard.Step(true);
        Assertions.Require(!guard.Removed, "slappy: the note goes and doesn't come back by itself");

        slappy.Enabled = false;
        slappy.DpsOn = false;
        barred.Add(201);
        guard.Step(true);
        Assertions.Require(slappy.Current.Count == 0 && guard.Removed, "slappy: a child takes every pair it is in out, as giver or receiver, with Slappy off too");

        // Made again in Slappy's own window: out again.
        slappy.Current.Add(first);
        guard.Step(true);
        Assertions.Require(slappy.Current.Count == 0, "slappy: a pair made again with a child goes again");
        guard.Step(false);
        Assertions.Require(!guard.Removed, "slappy: the note goes with GPose");

        slappy.Current.Add(first);
        slappy.Availability = SlappyAvailability.NoIpc;
        guard.Step(true);
        Assertions.Require(slappy.Current.Count == 1 && !guard.Removed, "slappy: nothing is asked of a Slappy without the pair calls");
    }

    /// <summary>Only adult bodies are offered: every race and body type tried, and unknown values refused.</summary>
    static void OnlyAdults()
    {
        // Model id, race: every playable race but Lalafell, both sexes, and the Highlanders' own models.
        (int Model, byte Race)[] adults =
        [
            (101, 1), (201, 1), (301, 1), (401, 1), (501, 2), (601, 2), (701, 4), (801, 4), (901, 5), (1001, 5),
            (1301, 6), (1401, 6), (1501, 7), (1601, 7), (1701, 8), (1801, 8),
        ];
        foreach (var (model, race) in adults)
        {
            Assertions.Require(SlappyPairs.Adult((ushort)model, race, 1) && SlappyPairs.Adult((ushort)model, race, 3), $"slappy: an adult c{model:D4} is offered, old too");
            Assertions.Require(!SlappyPairs.Adult((ushort)(model + 3), race, 4), $"slappy: a child c{model + 3:D4} isn't offered");
            // Either sign of a child is enough.
            Assertions.Require(!SlappyPairs.Adult((ushort)(model + 3), race, 1) && !SlappyPairs.Adult((ushort)model, race, 4),
                $"slappy: c{model:D4} with a child's model or body type isn't offered");
            Assertions.Require(!SlappyPairs.Adult((ushort)model, 3, 1), $"slappy: c{model:D4} with the Lalafell race isn't offered");
            foreach (var type in new byte[] { 0, 2, 5, 255 })
                Assertions.Require(!SlappyPairs.Adult((ushort)model, race, type), $"slappy: the unknown body type {type} isn't offered");
        }
        Assertions.Require(!SlappyPairs.Adult(1101, 3, 1) && !SlappyPairs.Adult(1201, 3, 1) && !SlappyPairs.Adult(1101, 1, 1) && !SlappyPairs.Adult(1201, 1, 1),
            "slappy: a Lalafell model isn't offered, whatever race it says");
        Assertions.Require(!SlappyPairs.Adult(0, 0, 0) && !SlappyPairs.Adult(1, 1, 1) && !SlappyPairs.Adult(1901, 8, 1) && !SlappyPairs.Adult(9101, 1, 1) &&
                           !SlappyPairs.Adult(101, 0, 1) && !SlappyPairs.Adult(101, 9, 1), "slappy: an unknown model or race isn't offered");
    }

    /// <summary>The actor at an object index, at one address unless told another (a later actor at the same index).</summary>
    private static ActorId Id(int index, nint address = 0x1000) => new(index, address);

    /// <summary>Slappy &amp; Grabby as the form sees it: its availability, DPS, its pairs and what it took.</summary>
    private sealed class FakeSlappy : ISlappy
    {
        public SlappyAvailability Availability { get; set; } = SlappyAvailability.Ready;
        public bool Enabled { get; set; } = true;
        public bool DpsOn { get; set; } = true;
        public List<SlappyPair> Current { get; } = [];
        public bool Refuse { get; set; }
        public int TurnedOn { get; private set; }

        public void TurnOn()
        {
            TurnedOn++;
            DpsOn = true;
        }

        public IReadOnlyList<SlappyPair> Pairs() => [.. Current];

        public bool Add(SlappyPair pair)
        {
            if (Refuse)
                return false;
            Current.RemoveAll(each => each.Giver == pair.Giver);
            Current.Add(pair);
            return true;
        }

        public bool Remove(SlappyPair pair) => Current.Remove(pair);

        public void Clear() => Current.Clear();
    }

    static void Pairs()
    {
        var slappy = new FakeSlappy();
        var gpose = true;
        IReadOnlyList<SlappyActor> offered = [new SlappyActor(Id(201), "Your character"), new SlappyActor(Id(202), "Partner One")];
        var pairs = new SlappyPairs(slappy, () => gpose, () => offered, index => index == 240 ? "Brio Actor" : null);

        // Not installed: no section; installed without the pair calls: greyed with why.
        slappy.Availability = SlappyAvailability.NotInstalled;
        Assertions.Require(pairs.View().Stage == SlappyStage.Hidden, "slappy: not installed shows nothing");
        slappy.Availability = SlappyAvailability.NoIpc;
        var greyed = pairs.View();
        Assertions.Require(greyed.Stage == SlappyStage.Greyed && greyed.Greyed is { Length: > 0 }, "slappy: without the pair calls the section is greyed with why");
        slappy.Availability = SlappyAvailability.Ready;

        // Outside GPose: only the note; Slappy's pairs aren't read.
        gpose = false;
        slappy.Current.Add(new SlappyPair(202, 201, 2));
        var outside = pairs.View();
        Assertions.Require(outside.Stage == SlappyStage.OutsideGPose && outside.Rows.Count == 0 && outside.Actors.Count == 0,
            "slappy: outside GPose the section shows only its note");
        gpose = true;

        // Slappy's own switch off: only the off note, with neither Turn on nor the form.
        slappy.Enabled = false;
        slappy.DpsOn = false;
        var disabled = pairs.View();
        Assertions.Require(disabled.Stage == SlappyStage.Off && disabled.Rows.Count == 0 && disabled.Actors.Count == 0 && !disabled.DpsOff,
            "slappy: with Slappy off the section shows only its note");
        slappy.Enabled = true;
        slappy.DpsOn = true;
        slappy.Current.Clear();

        // DPS off: flagged with Turn on; the form stays.
        slappy.DpsOn = false;
        var off = pairs.View();
        Assertions.Require(off.Stage == SlappyStage.Form && off.DpsOff && off.Actors.Count == 2, "slappy: DPS off is flagged above the form");
        pairs.TurnOn();
        Assertions.Require(slappy.TurnedOn == 1 && !pairs.View().DpsOff, "slappy: Turn on turns DPS on");

        // The prefill: the first two ticked actors on offer, only while nothing is picked.
        pairs.Prefill([Id(250), Id(202), Id(201)], offered);
        var prefilled = pairs.View();
        Assertions.Require(prefilled.Giver?.Index == 202 && prefilled.Receiver?.Index == 201,
            "slappy: the giver and the receiver start as the first two ticked actors on offer");
        pairs.Prefill([Id(201), Id(202)], offered);
        Assertions.Require(pairs.View().Giver?.Index == 202, "slappy: the prefill doesn't replace picks");
        var fresh = new SlappyPairs(slappy, () => gpose, () => offered, _ => null);
        fresh.Prefill([Id(202)], offered);
        Assertions.Require(fresh.View() is { Giver.Index: 202, Receiver: null }, "slappy: one ticked actor prefills the giver only");

        // Add needs both picked; an actor pairs with itself only by a hand.
        var none = new SlappyPairs(slappy, () => gpose, () => offered, _ => null);
        Assertions.Require(none.View() is { Giver: null, Receiver: null, AddBlocked: SlappyPairs.PickBoth }, "slappy: Add waits for a giver and a receiver");
        none.PickGiver(Id(202));
        Assertions.Require(none.View().AddBlocked != null, "slappy: Add waits for the receiver too");
        pairs.PickGiver(Id(202));
        pairs.PickReceiver(Id(202));
        pairs.PickSpot(2);
        Assertions.Require(pairs.View().AddBlocked != null, "slappy: the same actor can't pair by its mouth");
        pairs.PickSpot(3);
        Assertions.Require(pairs.View().AddBlocked == null, "slappy: the same actor pairs by its left hand");
        pairs.PickSpot(4);
        Assertions.Require(pairs.View().AddBlocked == null, "slappy: the same actor pairs by its right hand");
        pairs.PickReceiver(Id(201));
        pairs.PickSpot(0);
        var ready = pairs.View();
        Assertions.Require(ready.AddBlocked == null && ready.Giver?.Index == 202 && ready.Receiver?.Index == 201, "slappy: two actors pair by any spot");
        pairs.Add(ready);
        Assertions.Require(slappy.Current.SequenceEqual([new SlappyPair(202, 201, 0)]), "slappy: Add hands Slappy the picked pair");

        // A pick that leaves the offered actors drops.
        offered = [new SlappyActor(Id(201), "Your character")];
        var dropped = pairs.View();
        Assertions.Require(dropped.Giver == null && dropped.AddBlocked != null, "slappy: a despawned giver is no longer picked");
        offered = [new SlappyActor(Id(201), "Your character"), new SlappyActor(Id(202), "Partner Two")];
        Assertions.Require(pairs.View().Giver == null, "slappy: another actor in the dropped giver's slot isn't picked");
        offered = [new SlappyActor(Id(201), "Your character"), new SlappyActor(Id(202), "Partner One")];
        pairs.PickGiver(Id(202));
        // A respawn at the picked index, at another address, with no tick between: the pick doesn't carry over to it.
        offered = [new SlappyActor(Id(201), "Your character"), new SlappyActor(Id(202, 0x2000), "Partner One")];
        Assertions.Require(pairs.View().Giver == null, "slappy: a later actor at the picked actor's index isn't picked");
        offered = [new SlappyActor(Id(201), "Your character"), new SlappyActor(Id(202), "Partner One")];
        pairs.PickGiver(Id(202));

        // A refusal shows; the next pick forgets it.
        slappy.Refuse = true;
        pairs.Add(pairs.View());
        Assertions.Require(pairs.View().Refused != null, "slappy: a pair Slappy refused is noted");
        pairs.PickSpot(1);
        Assertions.Require(pairs.View().Refused == null, "slappy: a new pick forgets the refusal");
        slappy.Refuse = false;

        // Sixteen pairs: only an add that replaces one of the giver's pairs fits (Slappy's DpsPoseAdd).
        var you = new SlappyActor(Id(201), "Your character");
        var full = Enumerable.Range(0, SlappyPairs.MaxPairs).Select(i => new SlappyPair(210 + i, 201, 0)).ToList();
        Assertions.Require(SlappyPairs.AddBlocked(new SlappyActor(Id(202), "Partner One"), you, 0, full) != null, "slappy: a seventeenth giver is refused");
        Assertions.Require(SlappyPairs.AddBlocked(new SlappyActor(Id(210), "Partner Two"), you, 0, full) == null &&
                           SlappyPairs.AddBlocked(new SlappyActor(Id(210), "Partner Two"), you, 3, full) == null,
            "slappy: a giver with a pair moves it when Slappy is full");
        var leftHand = Enumerable.Range(1, SlappyPairs.MaxPairs - 1).Select(i => new SlappyPair(210 + i, 201, 0))
            .Append(new SlappyPair(210, 201, 3)).ToList();
        var two = new SlappyActor(Id(210), "Partner Two");
        Assertions.Require(SlappyPairs.AddBlocked(two, you, 4, leftHand) != null,
            "slappy: the other hand on the same receiver keeps the left hand's pair, so it doesn't fit when Slappy is full");
        Assertions.Require(SlappyPairs.AddBlocked(two, you, 3, leftHand) == null, "slappy: the same hand again replaces its pair when Slappy is full");
        Assertions.Require(SlappyPairs.AddBlocked(two, new SlappyActor(Id(202), "Partner One"), 4, leftHand) == null &&
                           SlappyPairs.AddBlocked(two, you, 2, leftHand) == null,
            "slappy: a hand on another receiver or a non-hand spot replaces the giver's hand pair when Slappy is full");

        // Rows: names from the offered actors, else the lists' name, else an unnamed actor; never an index.
        slappy.Current.Clear();
        slappy.Current.AddRange([new SlappyPair(202, 201, 2), new SlappyPair(201, 202, 3), new SlappyPair(240, 240, 4), new SlappyPair(250, 202, 9)]);
        var rows = pairs.View().Rows;
        Assertions.Require(rows.Count == 4, "slappy: one row per Slappy pair");
        Assertions.Require(rows[0].Giver == "Partner One" && rows[0].Target == "Your character's mouth", "slappy: a row names the giver and the receiver's spot");
        Assertions.Require(rows[1].Giver == "Your character" && rows[1].Target == "Partner One's left hand", "slappy: the other way round too");
        Assertions.Require(rows[2].Giver == "Brio Actor" && rows[2].Target.StartsWith("Brio Actor", StringComparison.Ordinal),
            "slappy: an actor not on offer takes the lists' name");
        Assertions.Require(rows[3].Giver == SlappyPairs.Unnamed && !rows[3].Giver.Contains("250", StringComparison.Ordinal) && rows[3].Target.Length > 0,
            "slappy: an actor with no name shows as unnamed, not by index, and an unknown spot doesn't throw");

        // The row's remove and Clear all go to Slappy.
        pairs.Remove(rows[0].Pair);
        Assertions.Require(slappy.Current.Count == 3 && !slappy.Current.Contains(rows[0].Pair), "slappy: a row's remove takes that pair out");
        pairs.Clear();
        Assertions.Require(slappy.Current.Count == 0 && pairs.View().Rows.Count == 0, "slappy: Clear all empties Slappy's pairs");
    }
}
