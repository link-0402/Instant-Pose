using System.Buffers.Binary;
using System.Text;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The Animation window's rules: playback speed, the slot a timeline plays in, the redraw's release and replay, the refusals, the skeleton fit,
/// the body PAP paths and the game's load table, the PAP envelope, and the animation list. Ported from Instant Edit's
/// <c>Tests/AnimationRegression/AnimationPreviewFixture.cs</c>, <c>SkeletonRepairFixture.cs</c>, <c>AnimationMatchingFixture.cs</c>,
/// <c>PapLoadTableFixture.cs</c> and <c>TimelineToolsFixture.cs</c> (<c>Library</c>).
/// </summary>
internal static class AnimationScenarios
{
    public static void Run()
    {
        Scenarios.Run(Speeds);
        Scenarios.Run(Slots);
        Scenarios.Run(Redraws);
        Scenarios.Run(Refusals);
        Scenarios.Run(Tracks);
        Scenarios.Run(BodyPaths);
        Scenarios.Run(LoadTable);
        Scenarios.Run(Envelope);
        Scenarios.Run(Library);
    }

    static void Speeds()
    {
        Assertions.Check(AnimationRules.ClampSpeed(0.5f) == 0.5f && AnimationRules.ClampSpeed(-1) == 0 && AnimationRules.ClampSpeed(9) == 4 &&
                         AnimationRules.ClampSpeed(float.NaN) == 1,
            "playback speed stays between paused and four times");
        Assertions.Check(AnimationRules.MinSpeed == .1f && AnimationRules.MaxSpeed == 2f, "the Speed slider runs from 10 % to 200 %");
    }

    static void Slots()
    {
        Assertions.Check(AnimationRules.SlotOf([3, 6221, 0, 0], 6221) == 1 && AnimationRules.SlotOf([3, 0, 0, 639], 639) == 3 &&
                         AnimationRules.SlotOf([656, 0, 0, 0], 656) == 0 && AnimationRules.SlotOf([3, 0, 0, 0], 6221) == -1 &&
                         AnimationRules.SlotOf([0, 0, 0, 0], 0) == -1,
            "an upper body or additive timeline is told from a base one by the slot it played in");
    }

    static void Redraws()
    {
        Assertions.Check(AnimationRules.Redraw(bodyPlayed: true, released: false, bodyDrawn: false) == RedrawStep.Release,
            "a playback holding a body timeline lets go of it when the body goes");
        Assertions.Check(AnimationRules.Redraw(bodyPlayed: false, released: false, bodyDrawn: false) == RedrawStep.None,
            "a playback holding no body timeline has nothing to let go of");
        Assertions.Check(AnimationRules.Redraw(bodyPlayed: true, released: true, bodyDrawn: false) == RedrawStep.Wait &&
                         AnimationRules.Redraw(bodyPlayed: true, released: true, bodyDrawn: true) == RedrawStep.Resume,
            "a released timeline waits for the body and plays again once it is back");
        Assertions.Check(AnimationRules.Redraw(bodyPlayed: true, released: false, bodyDrawn: true) == RedrawStep.None,
            "a drawn body playing on needs nothing");
        Assertions.Check(AnimationRules.Redraw(bodyPlayed: true, released: false, bodyDrawn: true, bodyChanged: true) == RedrawStep.Release &&
                         AnimationRules.Redraw(bodyPlayed: true, released: true, bodyDrawn: true, bodyChanged: true) == RedrawStep.Resume,
            "a body of another size swapped in between ticks releases the hold, and the next tick replays through the check");
        Assertions.Check(AnimationRules.BodyChanged((120, 8), (98, 8)) && AnimationRules.BodyChanged((120, 8), (120, 6)) &&
                         !AnimationRules.BodyChanged((120, 8), (120, 8)) && !AnimationRules.BodyChanged(null, (120, 8)) &&
                         !AnimationRules.BodyChanged((120, 8), null),
            "the body counts as changed only when both sizes were read and the bones or float slots differ");
        Assertions.Check(AnimationRules.ReplayOrder("body", "over").SequenceEqual(["body", "over"]) &&
                         AnimationRules.ReplayOrder("body", null).SequenceEqual(["body"]) &&
                         AnimationRules.ReplayOrder(null, "over").SequenceEqual(["over"]) &&
                         AnimationRules.ReplayOrder<string>(null, null).Count == 0,
            "a replay plays the body clip first, then the clip over it, since a body clip ends the overlay");
        Assertions.Check(AnimationRules.BodyPlayProblem(skeletonRead: true, tooBig: false) == null &&
                         AnimationRules.BodyPlayProblem(skeletonRead: true, tooBig: true) == AnimationRules.SkeletonTooSmall &&
                         AnimationRules.BodyPlayProblem(skeletonRead: false, tooBig: true) == AnimationRules.NotDrawn,
            "a body clip is refused while the skeleton can't be read, and when it moves bones the skeleton lacks");
    }

    static void Refusals()
    {
        Assertions.Check(AnimationRules.PlayProblem(false, true, 201, false, true) == AnimationRules.NotInGPose, "outside GPose nothing plays");
        Assertions.Check(AnimationRules.PlayProblem(true, false, 201, false, true) == AnimationRules.Gone, "an actor that went can't play");
        Assertions.Check(AnimationRules.PlayProblem(true, true, 12, false, true) == AnimationRules.WorldActor &&
                         AnimationRules.PlayProblem(true, true, 199, false, true) == AnimationRules.WorldActor &&
                         AnimationRules.PlayProblem(true, true, 200, false, true) == null,
            "a character of the world, below the GPose actors, is never played on");
        Assertions.Check(AnimationRules.PlayProblem(true, true, 201, true, true) == AnimationRules.Mounted, "a mounted actor is refused");
        Assertions.Check(AnimationRules.PlayProblem(true, true, 201, false, false) == AnimationRules.NotDrawn, "an actor not drawn is refused");
        Assertions.Check(AnimationRules.PlayProblem(true, true, 201, false, true) == null, "a drawn GPose actor plays");
        Assertions.Check(AnimationRules.PlayProblem(true, true, 201, false, true, human: false) == AnimationRules.NotHuman &&
                         AnimationRules.PlayProblem(true, true, 201, false, false, human: false) == AnimationRules.NotDrawn,
            "a drawn actor that isn't human is refused; one not drawn yet is told to wait, whatever it is");
    }

    static void Tracks()
    {
        Assertions.Check(AnimationRules.TracksFit([], 3, 3) && !AnimationRules.TracksFit([], 4, 3),
            "an implicit track map fits when there are no more tracks than bones");
        Assertions.Check(AnimationRules.TracksFit([0, 2, 1], 3, 3) && !AnimationRules.TracksFit([0, 3], 2, 3),
            "an explicit track map fits only when every bone it names exists");
    }

    static void BodyPaths()
    {
        const string idlePath = "chara/human/c0801/animation/a0001/bt_common/emote/pose05_loop.pap";
        Assertions.Check(AnimationRules.BodyPapPaths("emote/pose05_loop", 2, "c0801", null).SequenceEqual([idlePath]),
            "a body timeline loads its own bt_common file for the actor's race");
        Assertions.Check(AnimationRules.BodyPapPaths("normal/idle", 2, "c0801", null)
                .SequenceEqual(["chara/human/c0801/animation/a0001/bt_common/resident/idle.pap"]),
            "the standing idle loads the resident idle file");
        Assertions.Check(AnimationRules.BodyPapPaths("normal/walk", 2, "c0801", null).SequenceEqual([
                "chara/human/c0801/animation/a0001/bt_common/resident/move_a.pap", "chara/human/c0801/animation/a0001/bt_common/resident/move_b.pap"]),
            "a movement timeline loads both shared movement files");
        Assertions.Check(AnimationRules.BodyPapPaths("emote/add_clap", 0, "c0801", null).Length == 1,
            "a body timeline of load type 0 reads bt_common too");
        Assertions.Check(AnimationRules.BodyPapPaths("../escape", 2, "c0801", null).IsEmpty &&
                         AnimationRules.BodyPapPaths("emote/[dynamic]", 2, "c0801", null).IsEmpty,
            "unresolved or unsafe timeline keys give no path");
        Assertions.Check(AnimationRules.BodyPapPaths("emote/pose05_loop", 1, "c0801", null).IsEmpty,
            "job-specific timelines don't assume the common folder");
        Assertions.Check(AnimationRules.BodyPapPaths("facial/pose/smile", 0, "c0801", null).IsEmpty,
            "an expression has no body file");
        Assertions.Check(AnimationRules.BodyPapPaths("emote/pose05_loop", 2, "x0801", null).IsEmpty &&
                         AnimationRules.BodyPapPaths("emote/pose05_loop", 2, "c08a1", null).IsEmpty,
            "a race code that isn't one gives no path");
        var table = new PapLoadTable(Sample());
        Assertions.Check(AnimationRules.BodyPapPaths("emote/dance12_loop", 2, "c0801", table).SequenceEqual([Path(101, "emote/dance12_loop")]) &&
                         AnimationRules.BodyPapPaths("emote/dance12_loop", 2, "c0801", null).SequenceEqual([Path(801, "emote/dance12_loop")]),
            "the check reads the copy the game loads, and the race's own path without a table");
        Assertions.Check(AnimationRules.SafeGamePath("chara/human/c0801/a.pap") && !AnimationRules.SafeGamePath("C:/x.pap") &&
                         !AnimationRules.SafeGamePath("a\\b") && !AnimationRules.SafeGamePath("a//b") && !AnimationRules.SafeGamePath(""),
            "only plain relative game paths are safe");
    }

    // ---- The PAP load table (Instant Edit's PapLoadTableFixture) ----

    private sealed record Record(uint Owner, ushort Set, ushort First, int[] Groups);

    private sealed record Remap(uint Owner, ushort Set, int Folder);

    private static string Path(int race, string name, int set = 1) => $"chara/human/c{race:D4}/animation/a{set:D4}/bt_common/{name}.pap";

    /// <summary>A table in the game's layout. Each record's set group bits take four remaps, from First on.</summary>
    private static byte[] Table(string[] folders, (int Folder, string Name)[] entries, Record[] records, Remap[] remaps)
    {
        static (byte[] Bytes, int[] Offsets) Strings(IEnumerable<string> values)
        {
            var bytes = new List<byte>();
            var offsets = new List<int>();
            foreach (var value in values)
            {
                offsets.Add(bytes.Count);
                bytes.AddRange(Encoding.ASCII.GetBytes(value));
                bytes.Add(0);
            }
            return (bytes.ToArray(), offsets.ToArray());
        }
        var folderText = Strings(folders);
        var nameText = Strings(entries.Select(e => e.Name));
        var recordStart = 16 + entries.Length * 12;
        var remapStart = recordStart + records.Length * 0xA8;
        var folderStart = remapStart + remaps.Length * 8;
        var nameStart = folderStart + folderText.Bytes.Length;
        var file = new byte[nameStart + nameText.Bytes.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(file, (ushort)entries.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2), (ushort)records.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)remaps.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8), (uint)folderStart);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)nameStart);
        for (var i = 0; i < entries.Length; i++)
        {
            var at = 16 + i * 12;
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 4), (uint)folderText.Offsets[entries[i].Folder]);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 8), (uint)nameText.Offsets[i]);
        }
        for (var i = 0; i < records.Length; i++)
        {
            var at = recordStart + i * 0xA8;
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), records[i].Owner);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at + 4), records[i].Set);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at + 6), records[i].First);
            foreach (var group in records[i].Groups)
                file[at + 8 + group / 8] |= (byte)(1 << (group % 8));
        }
        for (var i = 0; i < remaps.Length; i++)
        {
            var at = remapStart + i * 8;
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), remaps[i].Owner);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at + 4), remaps[i].Set);
            BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at + 6), (ushort)folderText.Offsets[remaps[i].Folder]);
        }
        folderText.Bytes.CopyTo(file, folderStart);
        nameText.Bytes.CopyTo(file, nameStart);
        return file;
    }

    /// <summary>
    /// c0801 borrows c0101's dance and pose loops (group 0, entry 2 its own startup), and c1101's far loop (entry 300: group 75, past the
    /// first 64-bit word); c0201 borrows c0801's pose startup.
    /// </summary>
    private static byte[] Sample(uint borrowedOwner = 101)
    {
        var entries = new List<(int, string)> { (0, "resident/idle"), (0, "emote/dance12_loop"), (0, "emote/dance12_start"), (0, "emote/pose01_loop"), (0, "emote/pose01_start") };
        while (entries.Count < 300)
            entries.Add((0, $"filler/f{entries.Count}"));
        entries.Add((0, "emote/far_loop"));
        Remap Own(uint owner) => new(owner, 1, 0);
        Remap[] remaps =
        [
            Own(801), new(borrowedOwner, 1, 0), Own(801), new(101, 1, 0),   // c0801 group 0: entries 0-3
            Own(801), Own(801), Own(801), Own(801),                          // c0801 group 70
            new(1101, 1, 0), Own(801), Own(801), Own(801),                   // c0801 group 75: entry 300 first
            new(801, 1, 0), Own(201), Own(201), Own(201),                    // c0201 group 1: entry 4 first
        ];
        return Table(["bt_common"], entries.ToArray(),
            [new(801, 1, 0, [0, 70, 75]), new(201, 1, 3, [1]), new(101, 1, 4, [])], remaps);
    }

    static void LoadTable()
    {
        var table = new PapLoadTable(Sample());
        Assertions.Check(table.Resolve(Path(801, "emote/dance12_loop")) == Path(101, "emote/dance12_loop") &&
                         table.Resolve(Path(801, "emote/pose01_loop")) == Path(101, "emote/pose01_loop") &&
                         table.Resolve(Path(801, "emote/far_loop")) == Path(1101, "emote/far_loop"),
            "a race without its own copy loads the race the table names, counting set bits across words");
        Assertions.Check(table.Resolve(Path(801, "resident/idle")) == Path(801, "resident/idle") &&
                         table.Resolve(Path(801, "emote/pose01_start")) == Path(801, "emote/pose01_start") &&
                         table.Resolve(Path(101, "emote/dance12_loop")) == Path(101, "emote/dance12_loop"),
            "a race keeps its own copy when the table sends it to itself or leaves its group unset");
        Assertions.Check(table.Resolve(Path(201, "emote/pose01_start")) == Path(801, "emote/pose01_start"),
            "a race can borrow from a race below it in the model chart");
        Assertions.Check(table.Resolve(Path(301, "emote/dance12_loop")) == Path(301, "emote/dance12_loop") &&
                         table.Resolve(Path(801, "emote/dance12_loop", 2)) == Path(801, "emote/dance12_loop", 2) &&
                         table.Resolve(Path(801, "emote/unknown")) == Path(801, "emote/unknown") &&
                         table.Resolve("chara/human/c0801/animation/f0002/nonresident/smile.pap") == "chara/human/c0801/animation/f0002/nonresident/smile.pap" &&
                         table.Resolve("chara/monster/m0001/animation/a0001/bt_common/emote/dance12_loop.pap") == "chara/monster/m0001/animation/a0001/bt_common/emote/dance12_loop.pap" &&
                         table.Resolve("chara/human/c0801/animation/a0001/emote.pap") == "chara/human/c0801/animation/a0001/emote.pap",
            "paths without a record, an entry or the human layout stay as they are");
        Assertions.Check(new PapLoadTable(Sample(borrowedOwner: 0x10000 | 101)).Resolve(Path(801, "emote/dance12_loop")) == Path(801, "emote/dance12_loop"),
            "a remap to another kind of model is not turned into a human path");

        var sample = Sample();
        Assertions.Reject(() => _ = new PapLoadTable(sample[..15]), "a truncated table is refused");
        var overrun = sample.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(overrun.AsSpan(16 + 301 * 12 + 0xA8 + 6), 4);
        Assertions.Reject(() => _ = new PapLoadTable(overrun), "a record whose groups run past the remaps is refused");
        var remapStart = 16 + 301 * 12 + 3 * 0xA8;
        var folder = sample.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(folder.AsSpan(remapStart + 6), 0x7FFF);
        Assertions.Reject(() => _ = new PapLoadTable(folder), "a remap naming a folder past the folder list is refused");
        // Entry 300 is the last: its group's other three slots are padding, as at the end of the game's table.
        var padded = sample.ToArray();
        for (var slot = 9; slot < 12; slot++)
            BinaryPrimitives.WriteUInt16LittleEndian(padded.AsSpan(remapStart + slot * 8 + 6), 0xFFFF);
        Assertions.Check(new PapLoadTable(padded).Resolve(Path(801, "emote/far_loop")) == Path(1101, "emote/far_loop"),
            "padding slots past the last entry name no folder, as in the game's table, and are accepted");
    }

    /// <summary>A PAP envelope around <paramref name="havok"/> with one entry, as the game writes one.</summary>
    private static byte[] Pap(byte[] havok, int version = 0x00020001)
    {
        const int info = 26, entry = 40;
        var havokAt = info + entry;
        var timelineAt = havokAt + havok.Length;
        var file = new byte[timelineAt + 12];
        "pap "u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), version);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(8), 1);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(14), info);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(18), havokAt);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(22), timelineAt);
        havok.CopyTo(file, havokAt);
        return file;
    }

    static void Envelope()
    {
        byte[] havok = [1, 2, 3, 4, 5, 6, 7, 8];
        Assertions.Check(AnimationRules.PapHavok(Pap(havok)).SequenceEqual(havok), "the Havok part is the bytes between its offset and the timelines'");
        Assertions.Reject(() => AnimationRules.PapHavok([.. "pap "u8]), "a truncated PAP is refused");
        Assertions.Reject(() => AnimationRules.PapHavok(Pap(havok, 0x00010001)), "another PAP version is refused");
        var wrong = Pap(havok);
        "pa  "u8.CopyTo(wrong);
        Assertions.Reject(() => AnimationRules.PapHavok(wrong), "a file without the PAP magic is refused");
        var past = Pap(havok);
        BinaryPrimitives.WriteInt32LittleEndian(past.AsSpan(22), past.Length + 1);
        Assertions.Reject(() => AnimationRules.PapHavok(past), "offsets past the end are refused");
    }

    // ---- The animation list (Instant Edit's TimelineToolsFixture.Library, without its expressions) ----

    static void Library()
    {
        AnimationLibrary.TimelineRow[] timelines =
        [
            new(3, "normal/idle", 2), new(783, "normal/idle", 2),
            new(3124, "emote/pose01_loop", 2), new(3123, "emote/pose01_start", 2), new(3126, "emote/pose02_loop", 2),
            new(643, "emote/sit", 2), new(642, "event_base/event_base_chair_start", 2), new(3132, "emote/s_pose01_loop", 2),
            new(654, "emote/jmn", 2), new(653, "event_base/event_base_ground_start", 2), new(3136, "emote/j_pose01_loop", 2),
            new(3771, "emote/j_pose03_loop", 2), new(3770, "emote/j_pose03_start", 2),
            new(585, "emote/bed_liedown_loop", 2), new(584, "emote/bed_liedown_start", 2), new(3142, "emote/l_pose01_loop", 2),
            new(13, "normal/walk", 2), new(22, "normal/run", 2),
            new(703, "emote/doze", 2), new(657, "emote/j_doze", 2), new(646, "emote/s_doze", 2), new(679, "emote/u_doze", 2),
            new(605, "facial/pose/smile", 0), new(606, "facial/pose/frown", 0), new(919, "event_base/event_base_idle_celeb", 2), new(5, "", 2),
            new(164, "normal/telepo", 2), new(163, "normal/dejon", 2),
        ];
        static AnimationLibrary.EmoteRow Emote(uint id, string name, string command, string category, params ushort[] lines) =>
            new(id, name, command, category, [.. lines.Concat(Enumerable.Repeat((ushort)0, 7 - lines.Length))]);
        AnimationLibrary.EmoteRow[] emotes =
        [
            Emote(13, "Doze", "/doze", "General", 703, 0, 657, 646, 679),
            Emote(50, "Sit", "/lounge", "Special", 643, 642, 0, 643),
            Emote(52, "Sit on Ground", "/groundsit", "Special", 654, 653, 654),
            Emote(88, "Sleep", "", "Special", 585, 584, 0, 0, 0, 585),
            Emote(69, "Smile", "/smile", "Expressions", 605),
            Emote(91, "", "", "", 3124, 3123), Emote(92, "", "", "", 3126, 3125), Emote(95, "", "", "", 3132, 3132, 0, 3132),
            Emote(97, "", "", "", 3136), Emote(117, "", "", "", 3771, 3770, 3771), Emote(100, "", "", "", 3142),
        ];
        var items = AnimationLibrary.Build(timelines, emotes);
        string[] Names(AnimationLibraryGroup group) => [.. items.Where(i => i.Group == group).Select(i => i.Name)];
        Assertions.Check(Names(AnimationLibraryGroup.Idles).SequenceEqual(["Idle", "Idle pose 1", "Idle pose 1 start", "Idle pose 2"]) &&
                         items.First(i => i.Group == AnimationLibraryGroup.Idles).Timeline == 3,
            "idles: the standing idle (the first of its rows), then every /changepose idle numbered as its file is, each start after its loop");
        Assertions.Check(Names(AnimationLibraryGroup.ChairSits).SequenceEqual(["Chair sit", "Chair sit start", "Chair sit pose 1"]) &&
                         Names(AnimationLibraryGroup.GroundSits).SequenceEqual(["Ground sit", "Ground sit start", "Ground sit pose 1", "Ground sit pose 3",
                             "Ground sit pose 3 start"]) &&
                         Names(AnimationLibraryGroup.Lying).SequenceEqual(["Lying in bed", "Lying in bed start", "Lying pose 1"]),
            "chair, ground and bed poses: the emote's own pose and its start, then the numbered ones with theirs, gaps kept");
        Assertions.Check(items.Single(i => i.Name == "Idle pose 1 start") is { Timeline: 3123, Detail: "emote/pose01_start", LoadType: 2 } &&
                         items.Single(i => i.Name == "Chair sit start") is { Timeline: 642, Detail: "event_base/event_base_chair_start" },
            "a start row plays its own timeline, shows its key and carries its load type");
        Assertions.Check(items.Single(i => i.Name == "Idle pose 1 start").StartOf == 3124 && items.Single(i => i.Name == "Sit (start)").StartOf == 643 &&
                         items.Where(i => i.StartOf != 0).All(i => items[items.IndexOf(i) - 1].Timeline == i.StartOf) &&
                         items.Single(i => i.Name == "Doze (on the ground)").StartOf == 0,
            "a start names the animation it plays before, listed right above it");
        Assertions.Check(Names(AnimationLibraryGroup.Emotes).SequenceEqual(["Doze", "Doze (on the ground)", "Doze (in a chair)", "Doze (upper body)",
                             "Sit", "Sit (start)", "Sit on Ground", "Sit on Ground (start)"]),
            "emotes by name, with their start, sitting and upper body versions");
        Assertions.Check(items.All(i => i.Timeline is not (605 or 606) && !i.Key.StartsWith("facial/pose/", StringComparison.Ordinal)),
            "expressions are left out, as an emote and under Other");
        Assertions.Check(Names(AnimationLibraryGroup.Movement).SequenceEqual(["Walk", "Run"]), "movement lists every track by its name");
        var other = items.Where(i => i.Group == AnimationLibraryGroup.Other).ToArray();
        Assertions.Check(other.Any(i => i.Timeline == 783) && other.Any(i => i.Timeline == 919 && i.Name == "Idle celeb") &&
                         other.All(i => i.Timeline is not (3 or 703 or 5 or 3123 or 642 or 3770)),
            "every other timeline is listed once by a name from its key, rows without a key are not");
        Assertions.Check(other.Take(2).Select(i => ((int)i.Timeline, i.Name)).SequenceEqual([(163, "Return"), (164, "Teleport")]) &&
                         AnimationLibrary.Matches(other[0], "dejon") && AnimationLibrary.Matches(other[1], "teleport"),
            "Teleport and Return come first in Other by their names, still found by their keys");
        var withLoops = AnimationLibrary.Build([.. timelines, new(3188, "emote/dance01_loop", 2, true), new(3187, "emote/dance01_start", 2)],
            [.. emotes, Emote(102, "Bomb Dance", "/bombdance", "General", 3188, 3187)]);
        Assertions.Check(withLoops.Single(i => i.Name == "Bomb Dance") is { Loop: true, Group: AnimationLibraryGroup.Dances } &&
                         !withLoops.Single(i => i.Name == "Bomb Dance (start)").Loop && !withLoops.Single(i => i.Name == "Doze").Loop,
            "a looping timeline is marked; its start and a one-shot emote are not; a dance lists under Dances");
        Assertions.Check(AnimationLibrary.IsDance("emote_sp/sp10_loop") && AnimationLibrary.IsDance("emote/loop_emot19_loop") &&
                         AnimationLibrary.IsDance("emote/act_emot42") && !AnimationLibrary.IsDance("emote/cheer") &&
                         !AnimationLibrary.IsDance("emote/loop_emot14_loop"),
            "the cheer series and the emotes that move to a rhythm (Hum, Twirl) list under Dances; plain /cheer and Box don't");
        var withEmpty = AnimationLibrary.Build([.. timelines, new(3188, "emote/dance01_loop", 2), new(3187, "emote/dance01_start", 2)],
            [.. emotes, Emote(102, "Bomb Dance", "/bombdance", "General", 3188, 3187)], new HashSet<ushort> { 3187, 3123, 584 });
        Assertions.Check(withEmpty.Any(i => i.Name == "Bomb Dance") && withEmpty.All(i => i.Timeline is not (3187 or 3123 or 584)),
            "a version whose timeline holds nothing is left out, also from Other");
        Assertions.Check(AnimationLibrary.KeyName("event_base/event_base_chair_talk") == "Chair talk" && AnimationLibrary.KeyName("emote/dance") == "Dance" &&
                         AnimationLibrary.KeyName("x") == "X",
            "a key's name drops its folder and the folder's prefix");
        Assertions.Check(AnimationLibrary.Matches(items.First(i => i.Name == "Doze (in a chair)"), "doze chair") &&
                         AnimationLibrary.Matches(items.First(i => i.Name == "Doze"), "/doze") &&
                         !AnimationLibrary.Matches(items.First(i => i.Name == "Doze"), "doze chair"),
            "a search matches every word in the name, the command or the key");
    }
}
