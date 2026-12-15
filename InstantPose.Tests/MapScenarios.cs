using System.Numerics;
using System.Text;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>The bone map, the Select menu's groups, Brio's categories with the NSFW switch, the presets, the hidden jaw and the locks.</summary>
internal static class MapScenarios
{
    public static void Run()
    {
        Scenarios.Run(CategoriesParse);
        Scenarios.Run(CategoryMatching);
        Scenarios.Run(DefaultFilter);
        Scenarios.Run(NsfwGate);
        Scenarios.Run(GroupsOfCategories);
        Scenarios.Run(PresetRoundTrip);
        Scenarios.Run(FacePerRace);
        Scenarios.Run(VieraEars);
        Scenarios.Run(MapPlacesTwins);
        Scenarios.Run(GroupAvailability);
        Scenarios.Run(HiddenJaw);
        Scenarios.Run(LockRules);
    }

    static BoneFilter Filter(bool nsfw = false) => new(BoneCategories.Load(), nsfw);

    static void CategoriesParse()
    {
        var categories = BoneCategories.Load();
        Assertions.Check(categories.Length > 20 && categories[0].Id == "headCategory" && categories[0].IsGroup, "Brio's file parses, trailing commas and all, in its order");
        Assertions.Check(categories.All(category => category.Id is not ("prop" or "ornament")), "the prop and ornament filters, for other slots, are left out");
        Assertions.Check(categories.Any(category => category.Id == BoneCategories.Other && !category.IsGroup), "the other filter stays though it names no bones");
        Assertions.Check(categories.Where(category => category.IsNsfw).Select(category => category.Id).Order().SequenceEqual(["ivcsButt", "ivcsPenis", "ivcsVagina"]),
            "the IVCS penis, vagina and butt filters are the NSFW ones");
        Assertions.Check(categories.First(category => category.Id == "handsLeft").Name == "Right arm", "the names are Brio's");
        var trailing = "{ \"Categories\": { \"g\": { \"Type\": \"Category\", \"Bones\": [\"f\",], }, \"f\": { \"Type\": \"Filter\", \"Bones\": [\"x_\",] }, } }";
        var parsed = BoneCategories.Parse(new MemoryStream(Encoding.UTF8.GetBytes(trailing)));
        Assertions.Check(parsed.Length == 2 && parsed[1].Entries.SequenceEqual(["x_"]), "a small file with trailing commas parses");
    }

    static void CategoryMatching()
    {
        var filter = Filter();
        filter.All(true);
        Assertions.Check(filter.CategoriesOf("j_kami_a").SequenceEqual(["hair"]) && filter.CategoriesOf("j_f_eye_l").SequenceEqual(["eyes"]),
            "a bone's category is the filter whose prefix starts its name");
        Assertions.Check(filter.CategoriesOf("j_f_hige_l").Length == 0, "a bone no prefix starts is other");
        Assertions.Check(!filter.Shows("n_throw") && !filter.Shows("n_throw_a"), "n_throw never shows");
        filter.Set("hair", false);
        Assertions.Check(!filter.Shows("j_kami_a") && filter.Shows("j_kao"), "a filter turned off hides its bones and no others");
        filter.Set("other", false);
        Assertions.Check(!filter.Shows("j_f_hige_l"), "an unmatched bone hides with other off");
        filter.Set("other", true);
        Assertions.Check(filter.Shows("j_f_hige_l"), "and shows with other on");
        var version = filter.Version;
        filter.Only("eyes");
        Assertions.Check(filter.Enabled.SequenceEqual(["eyes"]) && filter.Shows("j_f_eye_r") && !filter.Shows("j_kao") && filter.Version > version,
            "Only leaves one filter on, and the version goes up");
    }

    static void DefaultFilter()
    {
        var filter = Filter();
        foreach (var off in BoneCategories.OffByDefault)
            Assertions.Check(!filter.IsEnabled(off), $"{off} starts off, as Brio's overlay");
        Assertions.Check(filter.IsEnabled("body") && filter.IsEnabled("hair") && filter.IsEnabled("ivcsAbdomen"), "the rest start on");
        Assertions.Check(filter.Shows("j_kao") && filter.Shows("j_te_l") && filter.Shows("n_sippo_a"), "body, arm and tail bones show");
        Assertions.Check(!filter.Shows("j_sk_f_a_l") && !filter.Shows("j_buki_sebo_l") && !filter.Shows("j_f_dmab_l") && !filter.Shows("j_f_hige_l"),
            "clothes, weapons, legacy and other bones start hidden");
        filter.All(false);
        filter.Reset();
        Assertions.Check(filter.Enabled.SequenceEqual(Filter().Enabled), "Reset goes back to the start");
    }

    static void NsfwGate()
    {
        var filter = Filter();
        Assertions.Check(filter.IsEnabled("ivcsPenis") && !filter.Shows("iv_ochinko_a") && !filter.Shows("iv_omanko") && !filter.Shows("iv_shiri_l"),
            "with the switch off an NSFW bone hides though its filter is on");
        Assertions.Check(filter.Gated("iv_kougan_l") && !filter.Gated("iv_c_mune_l") && filter.Shows("iv_c_mune_l"), "only the NSFW filters' bones are gated");
        var penis = filter.Categories.First(category => category.Id == "ivcsPenis");
        var ivcs = filter.Categories.First(category => category.Id == "ivcsCategory");
        Assertions.Check(!filter.Offered(penis) && filter.Offered(ivcs) && filter.Members(ivcs).All(member => !member.IsNsfw), "the editor leaves the NSFW filters out");
        var version = filter.Version;
        filter.ShowNsfw = true;
        Assertions.Check(filter.Shows("iv_ochinko_a") && filter.Offered(penis) && filter.Version > version, "the switch on shows them");
        filter.Set("ivcsPenis", false);
        Assertions.Check(!filter.Shows("iv_ochinko_a") && filter.Shows("iv_omanko"), "then their own filters decide");
    }

    static void GroupsOfCategories()
    {
        var filter = Filter();
        var body = filter.Categories.First(category => category.Id == "bodyCategory");
        Assertions.Check(filter.GroupState(body) == true, "a group with every filter on is ticked");
        filter.Set("legs", false);
        Assertions.Check(filter.GroupState(body) == null, "with some off it is mixed");
        filter.Set("bodyCategory", false);
        Assertions.Check(filter.GroupState(body) == false && !filter.Shows("j_kosi") && !filter.Shows("j_te_l"), "unticking it turns its filters off");
        var ivcs = filter.Categories.First(category => category.Id == "ivcsCategory");
        filter.Set("ivcsCategory", false);
        Assertions.Check(filter.IsEnabled("ivcsPenis") && !filter.IsEnabled("ivcsAbdomen") && filter.GroupState(ivcs) == false,
            "a group's tick leaves the hidden NSFW filters alone");
        filter.Set("ivcsCategory", true);
        Assertions.Check(filter.GroupState(ivcs) == true, "and ticks again over the offered ones");
    }

    static void PresetRoundTrip()
    {
        var presets = new Dictionary<string, List<string>>();
        var filter = Filter();
        filter.Only("hair");
        filter.Set("eyes", true);
        Assertions.Check(CategoryPresets.Save(presets, "  Hair and eyes ", filter) == "Hair and eyes" && presets["Hair and eyes"].SequenceEqual(["hair", "eyes"]),
            "save keeps the enabled filters under the trimmed name");
        filter.All(true);
        Assertions.Check(CategoryPresets.Apply(presets, "Hair and eyes", filter) && filter.Enabled.SequenceEqual(["hair", "eyes"]), "apply brings back exactly those");
        Assertions.Check(!CategoryPresets.Apply(presets, "missing", filter) && filter.Enabled.Length == 2, "an unknown preset changes nothing");
        presets["Old"] = ["hair", "gone"];
        CategoryPresets.Apply(presets, "Old", filter);
        Assertions.Check(filter.Enabled.SequenceEqual(["hair"]), "ids the categories lack are skipped");
        presets["Rude"] = ["ivcsPenis"];
        CategoryPresets.Apply(presets, "Rude", filter);
        Assertions.Check(filter.IsEnabled("ivcsPenis") && !filter.Shows("iv_ochinko_a"), "a preset can't get past the NSFW switch");
        Assertions.Check(CategoryPresets.Names(presets).SequenceEqual(["Hair and eyes", "Old", "Rude"]), "the names list sorted");
        Assertions.Check(CategoryPresets.Delete(presets, "Old") && !presets.ContainsKey("Old") && !CategoryPresets.Delete(presets, "Old"), "delete removes it once");
        Assertions.Check(CategoryPresets.Problem(" ") != null && CategoryPresets.Problem("x") == null, "a blank name is refused");
        Assertions.Reject(() => CategoryPresets.Save(presets, "", filter), "saving under a blank name throws");
    }

    static void FacePerRace()
    {
        static string Path(string race) => $"chara/human/{race}/skeleton/base/b0001/skl_{race}b0001.sklb";
        Assertions.Check(PoseMap.Race(Path("c0801")) == "c0801" && PoseMap.Race("|default_1|" + Path("c1801")) == "c1801", "the race comes from the body skeleton's name");
        Assertions.Check(PoseMap.Race("c1801", Path("c0801")) == "c1801" && PoseMap.Race("", Path("c0801")) == "c0801", "the game's race first, the path's as a fallback");
        Assertions.Check(PoseMap.Race(null) == "" && PoseMap.Race("chara/monster/m0001/skeleton/base/b0001/skl_m0001b0001.sklb") == "", "a path with no race gives none");
        static string Face(string race) => PoseMap.FaceSection(PoseMap.Race(Path(race)), _ => false).Key;
        Assertions.Check(Face("c0701") == "miqote-head" && Face("c0801") == "miqote-head", "a Miqo'te gets the Miqo'te face");
        Assertions.Check(Face("c1501") == "hrothgar-head" && Face("c1601") == "hrothgar-head", "a Hrothgar gets the Hrothgar face");
        Assertions.Check(Face("c1701") == "viera-head" && Face("c1801") == "viera-head", "a Viera gets the Viera face");
        Assertions.Check(Face("c0101") == "human-head" && Face("c1401") == "human-head" && PoseMap.FaceSection("", _ => true) == PoseMap.HumanHead,
            "every other race, and none, gets the human face");
    }

    static void VieraEars()
    {
        var bones = new HashSet<string> { "j_zerb_a_l", "j_zerb_b_l", "j_zerc_a_l" };
        Assertions.Check(PoseMap.VieraEars(bones.Contains) == 'b', "the ear type with both bones is the one");
        var face = PoseMap.FaceSection("c1801", bones.Contains);
        var placed = PoseMap.Place(face, false).Select(spot => spot.Bone).ToHashSet();
        Assertions.Check(placed.IsSupersetOf(["j_zerb_a_l", "j_zerb_b_l", "j_zerb_a_r", "j_zerb_b_r"]) && !placed.Contains("j_zerc_a_l"),
            "the Viera face shows that pair on both sides, and no half pair");
        Assertions.Check(PoseMap.FaceSection("c1801", _ => false) == PoseMap.VieraHead && PoseMap.VieraEars(_ => false) == '\0', "no pair: no ear dots");
        Assertions.Check(!PoseMap.Place(PoseMap.FaceSection("c0101", bones.Contains), false).Any(spot => spot.Bone.StartsWith("j_zer", StringComparison.Ordinal)),
            "a human face never shows Viera ears");
    }

    static void MapPlacesTwins()
    {
        var spots = PoseMap.Place(PoseMap.Body, false).ToList();
        var left = spots.First(spot => spot.Bone == "j_te_l");
        var right = spots.First(spot => spot.Bone == "j_te_r");
        Assertions.Check(right.Position.X == PoseMap.Body.Size.X - left.Position.X && right.Position.Y == left.Position.Y, "a twin sits mirrored across the picture");
        Assertions.Check(spots.Count(spot => spot.Bone == "j_kosi") == 1, "a bone in the middle has one dot");
        var front = PoseMap.Place(PoseMap.Body, true).ToList();
        Assertions.Check(front.First(spot => spot.Bone == "j_te_l").Position == right.Position && front.First(spot => spot.Bone == "j_te_r").Position == left.Position &&
                         front.First(spot => spot.Bone == "j_kosi").Position == spots.First(spot => spot.Bone == "j_kosi").Position,
            "the front view swaps the sides and keeps the middle");
        Assertions.Check(front.First(spot => spot.Bone == "j_te_l").Position.X > PoseMap.Body.Size.X / 2, "from the front, the left hand is on the picture's right");
        var extras = PoseMap.Extras(bone => bone is "n_sippo_a" or "j_asi_e_l");
        Assertions.Check(extras == (false, false, false, true), "the tail's picture comes with a tail; the toes need IVCS toes, not the foot");
        var layout = PoseMap.Layout(new Vector2(600, 800), 8, false, false, false, true);
        Assertions.Check(layout.Select(placement => placement.Section.Key).SequenceEqual(["body", "hands", "tail"]), "the body, then the hands with the tail below");
        Assertions.Check(PoseMap.Resource(PoseMap.Body) == "InstantPose.Pose.PoseBody.png", "pictures are embedded as InstantPose.Pose.*");
    }

    static void GroupAvailability()
    {
        string[] body = ["j_kosi", "j_sebo_a", "j_te_l", "j_hito_a_l", "j_asi_a_r", "j_kami_a", "j_f_bero_01", "j_f_eye_l"];
        var groups = PoseMap.Available(PoseMap.Groups.Concat(PoseMap.FaceGroups), body);
        var names = groups.Select(group => group.Group.Name).ToArray();
        Assertions.Check(names.SequenceEqual(["Spine", "Left arm", "Left fingers", "Right leg", "Hair", "Eyes and lids", "Tongue"]),
            $"only the groups with a bone in the skeleton are offered ({string.Join(", ", names)})");
        Assertions.Check(groups.First(group => group.Group.Name == "Spine").Members.SequenceEqual(["j_kosi", "j_sebo_a"]), "a group lists its bones in the skeleton's order");
        Assertions.Check(!names.Contains("Tail") && PoseMap.Available(PoseMap.Groups, ["n_sippo_a"]).Single().Group.Name == "Tail", "the tail's group needs a tail");
        Assertions.Check(PoseMap.Available(PoseMap.Groups, ["iv_koumon_r"]).Single().Group.Name == "Groin", "the groin's group takes the mirrored bones too");
    }

    static void HiddenJaw()
    {
        string[] names = ["n_root", "j_kao", "j_ago"];
        short[] parents = [-1, 0, 1];
        // The model type tells a human, not the file, which a mod's redirect puts anywhere.
        var human = PartialSkeleton.Build(0, new PartialIdentity(1, 1, 3), "G:/Mods/Skeleton/common/11/skl_c0801b0001.sklb", names, parents, -1, -1, human: true);
        Assertions.Check(human.Find("j_ago")!.IsHidden && !human.Find("j_kao")!.IsHidden, "a human body's j_ago is hidden, as Brio hides it");
        var face = PartialSkeleton.Build(1, new PartialIdentity(2, 2, 3), "chara/human/c0101/skeleton/face/f0001/skl_c0101f0001.sklb", names, parents, -1, -1, human: true);
        Assertions.Check(!face.Find("j_ago")!.IsHidden, "only in the body partial");
        var monster = PartialSkeleton.Build(0, new PartialIdentity(3, 3, 3), "chara/monster/m0001/skeleton/base/b0001/skl_m0001b0001.sklb", names, parents, -1, -1);
        Assertions.Check(!monster.Find("j_ago")!.IsHidden, "and only on a human");
        var skeleton = new Skeleton();
        skeleton.Set(human);
        Assertions.Check(skeleton.FirstVisible("j_ago") == null && BoneTree.VisibleRoots(skeleton).Single().Name == "j_kao" &&
                         BoneTree.Descendants(human.Find("j_kao")!).Count == 0, "the tree leaves it out");
    }

    static void LockRules()
    {
        var locks = new BoneLocks();
        var elbow = new BoneKey(201, SkeletonSlot.Body, 0, "j_ude_b_l");
        var other = elbow with { ObjectIndex = 202 };
        Assertions.Check(locks.Set(elbow, true) && !locks.Set(elbow, true) && locks.Version == 1, "a lock counts once");
        Assertions.Check(locks.IsLocked(elbow) && !locks.IsLocked(other) && !locks.IsLocked(elbow with { Partial = 1 }), "a lock is one bone of one actor and partial");
        Assertions.Check(BoneLocks.Free([1, 2, 3, 4], b => b is 2 or 4).SequenceEqual([1, 3]) && BoneLocks.FirstLocked([1, 2, 3], b => b == 3) == 3 &&
                         BoneLocks.FirstLocked([1], _ => false) == -1, "an edit of several bones leaves the locked ones out");
        var reset = locks.Except(_ => true);
        Assertions.Check(!reset(elbow) && reset(other), "a reset keeps the locked bones' edits");
        locks.Set(other, true);
        Assertions.Check(locks.Actor(201).SequenceEqual([elbow]), "an actor's locks are its own");
        locks.Clear();
        Assertions.Check(locks.Count == 0 && !locks.IsLocked(elbow), "clearing drops them all");
    }
}
