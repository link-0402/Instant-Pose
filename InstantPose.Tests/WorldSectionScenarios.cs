using System.Numerics;
using System.Runtime.InteropServices;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The environment editors (P6.3) on a fake game whose frame copies the game's fresh values into its state and runs the state copy detour's
/// work: the texture paths by id (the snow case, Brio's signed dust id, three digits at least), the picker's existing ids and staggered
/// reveal, and a sky's whole-day picture (channels, slices across, rows down, the middle column, one slice, too few bytes); the field table, each field writing only its own bytes, inside its own section; a switch that takes the section's values as found
/// and gets them written over the game's copy every frame; a set while on that never reads the game or touches again; a set while off
/// refused; the release of one section out of the plan before its values go back, the others staying on; the zone change and logout that
/// drop the sections unwritten; GPose's end and Release all world that write them back; and the refusals.
/// </summary>
internal static class WorldSectionScenarios
{
    public static void Run()
    {
        Scenarios.Run(TexturePaths);
        Scenarios.Run(TexturePicker);
        Scenarios.Run(SkyDayPicture);
        Scenarios.Run(FieldTable);
        Scenarios.Run(FieldsWriteOwnBytes);
        Scenarios.Run(FieldRefusals);
        Scenarios.Run(SwitchOnTakesFound);
        Scenarios.Run(DetourHoldsPlan);
        Scenarios.Run(SetWhileOnNoTouch);
        Scenarios.Run(SetWhileOffRefused);
        Scenarios.Run(ReleaseOneLeavesOthers);
        Scenarios.Run(ReleasePlanFirst);
        Scenarios.Run(PlaceGoneDrops);
        Scenarios.Run(GPoseEndWritesBack);
        Scenarios.Run(Refusals);
    }

    private const uint Gridania = 132;
    private const nint EnvState = 0x7000_0058;

    /// <summary>The game's environment: what it would copy each frame (<see cref="Source"/>), its state, the zone; every write in order.</summary>
    private sealed class FakeGame : IWorldGame
    {
        public readonly List<string> Log;
        public EnvLayout Source = Layout(10);
        public EnvLayout State = Layout(10);
        public bool Readable = true;
        public int Reads;

        public FakeGame(List<string> log) => Log = log;

        public uint Territory { get; set; } = Gridania;

        public WorldTime? ReadTime() => new WorldTime(0, false);

        public void WriteTime(WorldTime time) => Log.Add($"time {time.Override} {time.Overridden}");

        public long? ReadShownTime() => 0;

        public WorldWeather? ReadWeather() => new WorldWeather(2, 0.5f);

        public byte? ReadCurrentWeather() => 2;

        public void WriteActiveWeather(byte id) => Log.Add($"weather {id}");

        public byte[] ReadZoneWeathers() => [2, 3];

        public WorldHousing? ReadHousing() => null;

        public void WriteBrightness(float target) => Log.Add($"brightness {target}");

        public void WriteSsao(bool on) => Log.Add($"ssao {on}");

        public WorldFestival[]? ReadFestivals() => null;

        public uint? ReadFestivalStatus() => null;

        public void SetFestivals(WorldFestival[] slots) => Log.Add("festivals");

        public void QueueFestivals(WorldFestival[] slots) => Log.Add("festivals queued");

        public WorldWeatherPick? ReadWeatherPick() => null;

        public void WriteWeatherPick(WorldWeatherPick pick) => Log.Add("pick");

        public EnvLayout? ReadSections()
        {
            Reads++;
            return Readable ? State : null;
        }

        public void WriteSections(in EnvLayout values, WorldParts sections)
        {
            Log.Add($"sections {sections}");
            EnvSections.Copy(ref State, values, sections);
        }
    }

    /// <summary>The game, the plan the hooks would follow, the baseline (its let go clears the plan, as WorldHooks.Apply(None) does), the locks and the section switches.</summary>
    private sealed class Fixture
    {
        public readonly List<string> Log = [];
        public readonly List<string> Warnings = [];
        public readonly FakeGame Game;
        public readonly WorldBaseline Baseline;
        public readonly WorldLocks Locks;
        public readonly WorldSectionEdits Edits;
        public WorldPlan Plan = WorldPlan.None;
        public bool GPosing = true;

        public Fixture()
        {
            Game = new FakeGame(Log);
            Baseline = new WorldBaseline(Game, () => Apply(WorldPlan.None), () => GPosing, Warnings.Add);
            Locks = new WorldLocks(Game, Baseline, () => Plan, Apply, () => GPosing, _ => true);
            Edits = new WorldSectionEdits(Baseline, () => Plan, Apply, () => GPosing);
        }

        private void Apply(WorldPlan next)
        {
            Log.Add($"plan {next.Sections}");
            Plan = next;
        }

        /// <summary>One frame: the game copies its fresh values into its state, then the detour's work runs on it.</summary>
        public WorldParts Frame()
        {
            Game.State = Game.Source;
            return EnvSections.After(EnvState, EnvState, Plan, ref Game.State, Baseline);
        }

        /// <summary>The game's writes only, without the plan's.</summary>
        public string[] Writes => [.. Log.Where(line => !line.StartsWith("plan ", StringComparison.Ordinal))];
    }

    private static readonly WorldParts[] EachSection =
        [WorldParts.Sky, WorldParts.Lighting, WorldParts.Stars, WorldParts.Fog, WorldParts.Clouds, WorldParts.Rain, WorldParts.Dust, WorldParts.Wind];

    /// <summary>Each section's byte range in <see cref="EnvLayout"/>.</summary>
    private static (int Start, int End) Range(WorldParts section) => section switch
    {
        WorldParts.Sky => (0x8, 0xC),
        WorldParts.Lighting => (0x20, 0x60),
        WorldParts.Stars => (0x98, 0xC0),
        WorldParts.Fog => (0xC0, 0xE8),
        WorldParts.Clouds => (0x148, 0x170),
        WorldParts.Rain => (0x170, 0x1A4),
        WorldParts.Dust => (0x1A4, 0x1D8),
        WorldParts.Wind => (0x1D8, 0x1E4),
        _ => throw new ArgumentException($"not a section: {section}"),
    };

    /// <summary>A state whose every 4-byte word, unknown fields and gaps included, holds a number from <paramref name="k"/>: 1 + k + the word's index / 1000, and whole numbers for the texture ids.</summary>
    private static EnvLayout Layout(float k)
    {
        var state = new EnvLayout();
        var words = MemoryMarshal.Cast<EnvLayout, float>(MemoryMarshal.CreateSpan(ref state, 1));
        for (var i = 0; i < words.Length; i++)
            words[i] = 1 + k + i / 1000f;
        state.SkyId = (uint)k + 1;
        state.Clouds.CloudTexture = (uint)k + 2;
        state.Clouds.CloudSideTexture = (uint)k + 3;
        state.Dust.TextureId = (uint)k + 4;
        return state;
    }

    private static byte[] Bytes(EnvLayout state) => MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref state, 1)).ToArray();

    /// <summary>Whether <paramref name="state"/>'s bytes of each section named in <paramref name="from"/> are <paramref name="a"/>'s and of every other section <paramref name="b"/>'s.</summary>
    private static bool Sections(EnvLayout state, WorldParts from, EnvLayout a, EnvLayout b)
    {
        var bytes = Bytes(state);
        var fromA = Bytes(a);
        var fromB = Bytes(b);
        foreach (var section in EachSection)
        {
            var (start, end) = Range(section);
            var expected = (from & section) != 0 ? fromA : fromB;
            if (!bytes.AsSpan(start, end - start).SequenceEqual(expected.AsSpan(start, end - start)))
                return false;
        }
        return true;
    }

    static void TexturePaths()
    {
        Assertions.Check(EnvTextures.Path(EnvTexture.Sky, 7) == "bgcommon/nature/sky/texture/sky_007.tex" && EnvTextures.Path(EnvTexture.Sky, 0) == "bgcommon/nature/sky/texture/sky_000.tex"
            && EnvTextures.Path(EnvTexture.Sky, 450) == "bgcommon/nature/sky/texture/sky_450.tex" && EnvTextures.Path(EnvTexture.Sky, 1000) == "bgcommon/nature/sky/texture/sky_1000.tex",
            "paths: the sky by id, three digits at least");
        Assertions.Check(EnvTextures.Path(EnvTexture.Cloud, 12) == "bgcommon/nature/cloud/texture/cloud_012.tex"
            && EnvTextures.Path(EnvTexture.CloudSide, 3) == "bgcommon/nature/cloud/texture/cloudside_003.tex", "paths: the clouds' top and side");
        Assertions.Check(EnvTextures.Path(EnvTexture.Dust, 1) == "bgcommon/nature/snow/texture/snow.tex", "paths: dust 1 is Ktisis's snow");
        Assertions.Check(EnvTextures.Path(EnvTexture.Dust, 2) == "bgcommon/nature/dust/texture/dust_000.tex" && EnvTextures.Path(EnvTexture.Dust, 3) == "bgcommon/nature/dust/texture/dust_001.tex"
            && EnvTextures.Path(EnvTexture.Dust, 22) == "bgcommon/nature/dust/texture/dust_020.tex", "paths: dust from 2 is the dust texture two below");
        Assertions.Check(EnvTextures.Path(EnvTexture.Dust, 0) == "bgcommon/nature/dust/texture/dust_000.tex", "paths: dust 0 doesn't wrap (Ktisis's uint maths would)");
    }

    static void TexturePicker()
    {
        Assertions.Check(EnvTextures.MaxId(EnvTexture.Sky) == 450 && EnvTextures.MaxId(EnvTexture.Cloud) == 75 && EnvTextures.MaxId(EnvTexture.CloudSide) == 75
            && EnvTextures.MaxId(EnvTexture.Dust) == 20, "picker: Brio's highest ids");
        var asked = new List<string>();
        var files = new HashSet<string> { EnvTextures.Path(EnvTexture.Dust, 1), EnvTextures.Path(EnvTexture.Dust, 5), EnvTextures.Path(EnvTexture.Dust, 20), "bgcommon/nature/dust/texture/dust_030.tex" };
        var found = EnvTextures.Existing(EnvTexture.Dust, path => { asked.Add(path); return files.Contains(path); });
        Assertions.Check(found.SequenceEqual(new uint[] { 1, 5, 20 }) && asked.Count == 21, "picker: only the ids whose texture exists, 0 to the highest, in order");
        var skies = EnvTextures.Existing(EnvTexture.Sky, _ => true);
        Assertions.Check(!skies.Contains(81u) && !skies.Contains(400u) && !skies.Contains(410u) && !skies.Contains(450u) && !skies.Contains(387u)
            && skies.Contains(110u) && skies.Contains(111u) && skies.Contains(114u) && skies.Contains(409u) && skies.Length == 451 - 56,
            "picker: the placeholder skies are left out, the flat studio skies kept");
        var clouds = EnvTextures.Existing(EnvTexture.Cloud, _ => true);
        Assertions.Check(!clouds.Contains(10u) && !clouds.Contains(17u) && !clouds.Contains(30u) && clouds.Contains(16u) && clouds.Contains(31u) && clouds.Length == 76 - 17
            && !EnvTextures.Existing(EnvTexture.CloudSide, _ => true).Contains(70u), "picker: the placeholder clouds and cloud side are left out");
        Assertions.Check(EnvTextures.Revealed(23, 0) == 5 && EnvTextures.Revealed(23, 1) == 10 && EnvTextures.Revealed(23, 3) == 20 && EnvTextures.Revealed(23, 4) == 23
            && EnvTextures.Revealed(23, 100) == 23, "picker: five more each frame, never more than there are");
        Assertions.Check(EnvTextures.Revealed(0, 0) == 0 && EnvTextures.Revealed(3, 0) == 3 && EnvTextures.Revealed(23, -2) == 5, "picker: none, a few, and a frame before the first");
    }

    static void SkyDayPicture()
    {
        // 4 wide, 3 high, 5 slices, B G R A per texel: each byte tells its slice, row and column apart, alpha never 255.
        const int width = 4, height = 3, depth = 5;
        var bgra = new byte[width * height * depth * 4];
        for (var slice = 0; slice < depth; slice++)
        for (var row = 0; row < height; row++)
        for (var column = 0; column < width; column++)
        {
            var at = ((slice * height + row) * width + column) * 4;
            bgra[at] = (byte)(10 + slice);
            bgra[at + 1] = (byte)(100 + row);
            bgra[at + 2] = (byte)(200 + column);
            bgra[at + 3] = 7;
        }
        var image = EnvTextures.SkyDay(bgra, width, height, depth);
        Assertions.Check(image?.Length == depth * height * 4, "sky day: slices wide, rows high, four bytes a pixel");
        var ok = true;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < depth; x++)
        {
            var at = (y * depth + x) * 4;
            ok &= image![at] == 200 + width / 2 && image[at + 1] == 100 + y && image[at + 2] == 10 + x && image[at + 3] == 255;
        }
        Assertions.Check(ok, "sky day: pixel (x, y) is slice x, row y, the middle column; B G R A turned to R G B with alpha 255");
        var one = EnvTextures.SkyDay(bgra.AsSpan(0, width * height * 4), width, height, 1);
        Assertions.Check(one is { Length: height * 4 } && one[4] == 200 + width / 2 && one[5] == 101 && one[6] == 10 && one[7] == 255,
            "sky day: one slice is one column");
        Assertions.Check(EnvTextures.SkyDay(bgra.AsSpan(1), width, height, depth) == null && EnvTextures.SkyDay(bgra, width, height, 0) == null
            && EnvTextures.SkyDay(bgra, 0, height, depth) == null && EnvTextures.SkyDay([], 1, 1, 1) == null, "sky day: too few bytes or no size refused");
    }

    static void FieldTable()
    {
        Assertions.Check(EnvFields.Sections.Distinct().Count() == 8 && EachSection.All(section => EnvFields.Sections.Contains(section) && EnvFields.Of(section).Any()),
            "fields: eight sections, each with fields");
        Assertions.Check(EnvFields.All.All(field => (field.Section & WorldParts.Sections) == field.Section && EnvFields.Sections.Contains(field.Section)),
            "fields: each in one section");
        Assertions.Check(EachSection.All(section => EnvFields.Of(section).Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == EnvFields.Of(section).Count()),
            "fields: names unique in their section");
        Assertions.Check(EnvFields.All.All(field => field.Min < field.Max) && EnvFields.All.Count(field => field.Kind == EnvFieldKind.Texture) == 4,
            "fields: every range runs up; four textures (sky, cloud top and side, dust)");
        Assertions.Check(EnvFields.Find(WorldParts.Fog, "OPACITY")?.Name == "opacity" && EnvFields.Find(WorldParts.Rain, "opacity") == null && EnvFields.Find(WorldParts.Fog, "unknown18") == null,
            "fields: found by name in their section only, case ignored; no unnamed field");
        Assertions.Check(EnvFields.Parse("Dust") == WorldParts.Dust && EnvFields.Parse("all") == null && EnvFields.Parse("time") == null && EnvFields.Name(WorldParts.Clouds) == "clouds",
            "fields: section names");
        Assertions.Check(EnvFields.Titles(WorldParts.Dust | WorldParts.Fog | WorldParts.Time) == "Time, Fog, Particles" &&
                         EnvFields.Titles(WorldParts.Housing) == "Brightness, Ambient occlusion" && EnvFields.Titles(WorldParts.None) == string.Empty,
            "fields: parts named as the World editor shows them, one by one in order, never the enum's names or groups");
        Assertions.Check(EnvFields.Find(WorldParts.Fog, "skyVisibility") != null && !EnvFields.Of(WorldParts.Sky).Any(field => field.Name == "skyVisibility"),
            "fields: the sun's visibility is the fog's, the sky is its id alone");
        Assertions.Check(EnvFields.Find(WorldParts.Fog, "opacity")!.Max == 10 && EnvFields.Find(WorldParts.Fog, "thickness")!.Max == 50 && EnvFields.Find(WorldParts.Wind, "speed")!.Max == 150,
            "fields: Brio's ranges where they differ, the wind speed widened to 150 (Ktisis's 1.5 barely showed)");
        // Measured in game 2026-12-05: the wind's direction and angle are radians (the game's own direction is -pi); the slider shows degrees.
        var direction = EnvFields.Find(WorldParts.Wind, "direction")!;
        var angle = EnvFields.Find(WorldParts.Wind, "angle")!;
        Assertions.Check(EnvFields.All.Where(field => field.Kind == EnvFieldKind.Angle).Select(field => field.Name).SequenceEqual(["direction", "angle"])
                         && direction is { Min: -180, Max: 180 } && angle is { Min: 0, Max: 180 },
            "fields: the wind's angles range in degrees, the direction's taking the game's own -pi (-180)");
    }

    static void FieldsWriteOwnBytes()
    {
        var ok = true;
        var failed = new List<string>();
        foreach (var field in EnvFields.All)
        {
            var before = Layout(100);
            var after = before;
            var marker = field.Kind == EnvFieldKind.Texture ? new float[] { 777 } : Enumerable.Range(0, field.Width).Select(i => -5.25f - i).ToArray();
            field.Write(ref after, marker);
            var read = field.Read(after);
            var a = Bytes(before);
            var b = Bytes(after);
            var changed = Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]).ToArray();
            var (start, end) = Range(field.Section);
            var good = read.SequenceEqual(marker) && changed.Length > 0 && changed.All(i => i >= start && i < end)
                       && changed.Max() - changed.Min() < field.Width * 4 && field.Read(before).Length == field.Width;
            if (!good)
                failed.Add($"{EnvFields.Name(field.Section)}.{field.Name}");
            ok &= good;
        }
        Assertions.Check(ok, $"fields: each writes only its own bytes, inside its section, and reads them back{(failed.Count > 0 ? $" (not: {string.Join(", ", failed)})" : string.Empty)}");
        // Distinct fields of a section land on distinct bytes.
        var overlap = EachSection.Any(section =>
        {
            var seen = new HashSet<int>();
            foreach (var field in EnvFields.Of(section))
            {
                var before = Layout(100);
                var after = before;
                field.Write(ref after, Enumerable.Repeat(-9f, field.Width).ToArray());
                var a = Bytes(before);
                var b = Bytes(after);
                foreach (var i in Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]))
                    if (!seen.Add(i))
                        return true;
            }
            return false;
        });
        Assertions.Check(!overlap, "fields: no two fields of a section share a byte");
    }

    static void FieldRefusals()
    {
        var color = EnvFields.Find(WorldParts.Fog, "color")!;
        var speed = EnvFields.Find(WorldParts.Wind, "speed")!;
        var sky = EnvFields.Find(WorldParts.Sky, "skyId")!;
        Assertions.Check(color.Refusal([1, 2, 3, 4]) == null && color.Refusal([1, 2, 3]) != null && speed.Refusal([1, 2]) != null, "refusal: the count of numbers");
        Assertions.Check(speed.Refusal([float.NaN]) != null && color.Refusal([1, float.PositiveInfinity, 0, 0]) != null, "refusal: numbers that aren't finite");
        Assertions.Check(speed.Refusal([600]) == null && speed.Refusal([-30]) == null, "refusal: any finite number past the slider's range (open check 5)");
        Assertions.Check(sky.Refusal([12]) == null && sky.Refusal([0]) == null && sky.Refusal([999]) == null && sky.Refusal([1.5f]) != null && sky.Refusal([-1]) != null
            && sky.Refusal([1000]) != null, "refusal: a texture id is a whole number from 0 to 999");
    }

    static void SwitchOnTakesFound()
    {
        var f = new Fixture();
        Assertions.Check(f.Edits.SwitchOn(WorldParts.Fog) == null && f.Edits.IsOn(WorldParts.Fog) && f.Edits.On == WorldParts.Fog, "on: the fog switched on");
        Assertions.Check(f.Baseline.Touched == WorldParts.Fog && Sections(f.Baseline.Sections, WorldParts.Fog, Layout(10), default), "on: touched, its values as found kept");
        Assertions.Check(f.Plan.Sections == WorldParts.Fog && f.Plan.NeedsCopy && Bytes(f.Plan.Values).AsSpan(0xC0, 0x28).SequenceEqual(Bytes(Layout(10)).AsSpan(0xC0, 0x28)),
            "on: the plan holds the whole section as found, unknown fields too, and needs the state copy");
        Assertions.Check(f.Writes.Length == 0, "on: nothing written to the game");
        // The game moves on (the time of day), the fog is changed in the plan; a second switch keeps the plan's values.
        f.Edits.Set(WorldParts.Fog, "distance", [123]);
        f.Game.State = Layout(20);
        Assertions.Check(f.Edits.SwitchOn(WorldParts.Fog) == null && f.Plan.Values.Fog.Distance == 123 && Sections(f.Baseline.Sections, WorldParts.Fog, Layout(10), default),
            "on: on already, the values held and found stay");
        Assertions.Check(f.Edits.SwitchOn(WorldParts.Fog | WorldParts.Wind) == null && f.Edits.On == (WorldParts.Fog | WorldParts.Wind)
            && f.Plan.Values.Wind.Speed == Layout(20).Wind.Speed && f.Plan.Values.Fog.Distance == 123, "on: a second section takes the game's values then, the first keeps its own");
    }

    static void DetourHoldsPlan()
    {
        var f = new Fixture();
        f.Edits.SwitchOn(WorldParts.Clouds | WorldParts.Dust);
        f.Edits.Set(WorldParts.Clouds, "cloudColor", [0.25f, 0.5f, 0.75f]);
        f.Edits.Set(WorldParts.Dust, "textureId", [1]);
        f.Game.Source = Layout(30);
        Assertions.Check(f.Frame() == (WorldParts.Clouds | WorldParts.Dust), "detour: the two sections written over the game's copy");
        Assertions.Check(f.Game.State.Clouds.CloudColor == new Vector3(0.25f, 0.5f, 0.75f) && f.Game.State.Dust.TextureId == 1, "detour: the values set hold");
        Assertions.Check(Sections(f.Game.State, WorldParts.Clouds | WorldParts.Dust, f.Plan.Values, Layout(30)), "detour: the other sections keep the game's fresh copy");
        Assertions.Check(Sections(f.Baseline.Sections, WorldParts.Clouds | WorldParts.Dust, Layout(30), default), "detour: the game's fresh values kept for the restore");
    }

    static void SetWhileOnNoTouch()
    {
        var f = new Fixture();
        f.Edits.SwitchOn(WorldParts.Lighting);
        var reads = f.Game.Reads;
        var found = f.Baseline.Sections;
        f.Game.State = Layout(40);
        Assertions.Check(f.Edits.Set(WorldParts.Lighting, "temperature", [-1.75f]) == null && f.Edits.Set(WorldParts.Lighting, "ambient", [2, 0, 0.5f]) == null,
            "set: two fields taken");
        Assertions.Check(f.Game.Reads == reads && f.Baseline.Touched == WorldParts.Lighting && Bytes(f.Baseline.Sections).SequenceEqual(Bytes(found)),
            "set: the game not read again, nothing touched again, the found values kept");
        Assertions.Check(f.Plan.Values.Lighting.Temperature == -1.75f && f.Plan.Values.Lighting.Ambient == new Vector3(2, 0, 0.5f)
            && f.Plan.Values.Lighting.SunLightColor == Layout(10).Lighting.SunLightColor && f.Plan.Values.Lighting.Unknown38 == Layout(10).Lighting.Unknown38,
            "set: the fields set, the rest of the section as found");
        Assertions.Check(f.Writes.Length == 0 && f.Plan.Sections == WorldParts.Lighting, "set: nothing written to the game, the plan's sections the same");
    }

    static void SetWhileOffRefused()
    {
        var f = new Fixture();
        Assertions.Check(f.Edits.Set(WorldParts.Stars, "stars", [5]) is { } why && why.Contains("on first"), "off: a set refused");
        Assertions.Check(f.Plan == WorldPlan.None && f.Baseline.Touched == WorldParts.None && f.Log.Count == 0 && f.Game.Reads == 0, "off: nothing touched, read or planned");
        f.Edits.SwitchOn(WorldParts.Stars);
        f.Edits.Release(WorldParts.Stars, "test");
        Assertions.Check(f.Edits.Set(WorldParts.Stars, "stars", [5]) != null && f.Plan.Values.Stars.Stars == Layout(10).Stars.Stars, "off: after a release, refused again");
    }

    static void ReleaseOneLeavesOthers()
    {
        var f = new Fixture();
        f.Edits.SwitchOn(WorldParts.Fog | WorldParts.Wind | WorldParts.Sky);
        f.Edits.Set(WorldParts.Fog, "distance", [5]);
        f.Edits.Set(WorldParts.Wind, "speed", [1.25f]);
        f.Edits.Set(WorldParts.Sky, "skyId", [42]);
        f.Game.Source = Layout(50);
        f.Frame();
        var result = f.Edits.Release(WorldParts.Fog, "test");
        Assertions.Check(f.Writes.SequenceEqual([$"sections {WorldParts.Fog}"]) && result == new WorldRestore(WorldParts.Fog, WorldParts.None, WorldParts.None),
            "release: only the fog written back");
        Assertions.Check(Sections(f.Game.State, WorldParts.Fog, Layout(50), f.Game.State) && f.Game.State.Fog.Distance == Layout(50).Fog.Distance,
            "release: the fog as the game last copied it");
        Assertions.Check(f.Edits.On == (WorldParts.Wind | WorldParts.Sky) && f.Plan.Sections == (WorldParts.Wind | WorldParts.Sky) && f.Baseline.Touched == (WorldParts.Wind | WorldParts.Sky),
            "release: wind and sky stay on");
        f.Game.Source = Layout(60);
        Assertions.Check(f.Frame() == (WorldParts.Wind | WorldParts.Sky) && f.Game.State.Wind.Speed == 1.25f && f.Game.State.SkyId == 42
            && f.Game.State.Fog.Distance == Layout(60).Fog.Distance, "release: the next frame holds wind and sky, the fog is the game's");
        Assertions.Check(f.Edits.Release(WorldParts.Fog, "again") == default && f.Writes.Length == 1, "release: a second release writes nothing");
        f.Edits.Release(WorldParts.Wind | WorldParts.Sky, "test");
        Assertions.Check(f.Plan.Sections == WorldParts.None && !f.Plan.NeedsCopy && f.Edits.On == WorldParts.None, "release: the last one off, the state copy no longer needed");
    }

    static void ReleasePlanFirst()
    {
        var f = new Fixture();
        f.Edits.SwitchOn(WorldParts.Rain | WorldParts.Stars);
        f.Log.Clear();
        f.Edits.Release(WorldParts.Rain, "test");
        Assertions.Check(f.Log.SequenceEqual([$"plan {WorldParts.Stars}", $"sections {WorldParts.Rain}"]), "order: the rain out of the plan, then written back");
    }

    static void PlaceGoneDrops()
    {
        foreach (var exit in new[] { WorldExit.ZoneChanged, WorldExit.Logout })
        {
            var f = new Fixture();
            f.Edits.SwitchOn(WorldParts.Dust | WorldParts.Lighting);
            f.Edits.Set(WorldParts.Dust, "intensity", [0.9f]);
            f.GPosing = false;
            var result = f.Baseline.Restore(exit, exit.ToString());
            Assertions.Check(f.Writes.Length == 0 && result.Dropped == (WorldParts.Dust | WorldParts.Lighting) && result.Written == WorldParts.None,
                $"place gone: on {exit} the sections dropped unwritten");
            Assertions.Check(f.Plan == WorldPlan.None && f.Edits.On == WorldParts.None && f.Baseline.Touched == WorldParts.None, $"place gone: on {exit} every section off, the plan let go");
        }
        var g = new Fixture();
        g.Edits.SwitchOn(WorldParts.Wind);
        g.Game.Territory = 133;
        Assertions.Check(g.Edits.Release(WorldParts.Wind, "test").Dropped == WorldParts.Wind && g.Writes.Length == 0 && g.Warnings.Count == 1 && g.Edits.On == WorldParts.None,
            "place gone: a release in another zone writes nothing, with a warning");
    }

    static void GPoseEndWritesBack()
    {
        var f = new Fixture();
        f.Edits.SwitchOn(WorldParts.Clouds);
        f.Edits.Set(WorldParts.Clouds, "gradient", [1.5f]);
        f.Game.Source = Layout(70);
        f.Frame();
        f.GPosing = false;
        var result = f.Baseline.Restore(WorldExit.GPoseEnded, "GPose ended");
        Assertions.Check(f.Writes.SequenceEqual([$"sections {WorldParts.Clouds}"]) && result.Written == WorldParts.Clouds && Sections(f.Game.State, WorldParts.Clouds, Layout(70), Layout(70)),
            "GPose end: the clouds written back as the game last copied them");
        Assertions.Check(f.Edits.On == WorldParts.None && f.Plan == WorldPlan.None, "GPose end: off, the plan let go");

        var g = new Fixture();
        g.Locks.SetWeather(3);
        g.Edits.SwitchOn(WorldParts.Sky | WorldParts.Fog);
        var all = g.Locks.ReleaseAll("test");
        Assertions.Check(all.Written == (WorldParts.Sky | WorldParts.Fog | WorldParts.Weather) && all.LetGo == WorldParts.None && g.Edits.On == WorldParts.None
            && g.Plan == WorldPlan.None && g.Writes.Contains("weather 2"), "release all world: the sections written back and off, the zone's weather written back");
    }

    static void Refusals()
    {
        var f = new Fixture { GPosing = false };
        Assertions.Check(f.Edits.SwitchOn(WorldParts.Fog) == WorldSectionEdits.NotGPosing && f.Log.Count == 0 && f.Baseline.Touched == WorldParts.None, "refused: outside GPose");
        var g = new Fixture();
        g.Game.Readable = false;
        Assertions.Check(g.Edits.SwitchOn(WorldParts.Fog) != null && g.Plan == WorldPlan.None && g.Baseline.Touched == WorldParts.None, "refused: an unreadable state, nothing on");
        g.Game.Readable = true;
        Assertions.Check(g.Edits.SwitchOn(WorldParts.Time | WorldParts.Water) != null && g.Edits.SwitchOn(WorldParts.None) != null && g.Plan == WorldPlan.None,
            "refused: no section named (time and water aren't sections)");
        g.Edits.SwitchOn(WorldParts.Fog);
        var before = g.Plan;
        Assertions.Check(g.Edits.Set(WorldParts.Fog, "nope", [1]) != null && g.Edits.Set(WorldParts.Fog, "color", [1]) != null && g.Edits.Set(WorldParts.Fog, "distance", [float.NaN]) != null
            && g.Edits.Set(WorldParts.Fog | WorldParts.Wind, "distance", [1]) != null && g.Plan == before, "refused: an unknown field, a wrong count, a NaN, two sections at once; the plan unchanged");
        Assertions.Check(g.Edits.Release(WorldParts.Time, "test") == default && g.Edits.On == WorldParts.Fog, "refused: releasing a part that isn't a section does nothing");
    }
}
