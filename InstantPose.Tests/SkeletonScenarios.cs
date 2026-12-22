using System.Numerics;
using InstantPose.Camera;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>The skeleton model: bone trees, partials hung on the body, type flags, and the camera projection.</summary>
internal static class SkeletonScenarios
{
    public static void Run()
    {
        Scenarios.Run(BoneTree);
        Scenarios.Run(BadParents);
        Scenarios.Run(SingleRootLink);
        Scenarios.Run(MultiRootLink);
        Scenarios.Run(Relink);
        Scenarios.Run(SkippedLinks);
        Scenarios.Run(Truncate);
        Scenarios.Run(RestPoses);
        Scenarios.Run(Flags);
        Scenarios.Run(FlagsIgnoreHiddenBones);
        Scenarios.Run(Projection);
    }

    // A small body: n_root > j_kosi > j_sebo_a > j_kubi > j_kao, and j_kosi > n_sippo_a.
    static PartialSkeleton Body(uint id = 1) => PartialSkeleton.Build(0, new PartialIdentity(id, 0x100, 6), "body.sklb",
        ["n_root", "j_kosi", "j_sebo_a", "j_kubi", "j_kao", "n_sippo_a"], [-1, 0, 1, 2, 3, 1], -1, -1);

    // A face partial with one root, j_kao, hung on body bone 4 (j_kao).
    static PartialSkeleton Face(uint id = 2) => PartialSkeleton.Build(1, new PartialIdentity(id, 0x200, 3), "face.sklb",
        ["j_kao", "j_f_face", "j_f_bero_01"], [-1, 0, 1], 4, 0);

    /// <summary>The rest pose's fingerprint: the same for the same bones in the same places, another for anything moved, renamed or hung elsewhere.</summary>
    static void RestPoses()
    {
        string[] names = ["j_kao", "j_ex_met_a", "j_ex_met_b"];
        static MotionTransform At(float x, float y = 0) => new(new Vector3(x, y, 0), Quaternion.Identity, Vector3.One);
        PartialSkeleton Hat(uint id, string[] bones, short[] parents, params MotionTransform[] rest) => PartialSkeleton.Build(3, new PartialIdentity(id, 0x300, 3), "met.sklb", bones, parents, 4, 0, rest);
        string Hash(PartialSkeleton partial) => partial.Description!.RestHash();
        var hat = Hash(Hat(1, names, [-1, 0, 1], At(0), At(1), At(2)));
        Assertions.Check(hat.Length == 16 && hat == Hash(Hat(9, names, [-1, 0, 1], At(0), At(1), At(2))), $"the same bones resting in the same places, loaded again, read the same ({hat})");
        string[] others =
        [
            Hash(Hat(1, names, [-1, 0, 1], At(0), At(1), At(2, 0.0001f))), Hash(Hat(1, names, [-1, 0, 0], At(0), At(1), At(2))), Hash(Hat(1, ["j_kao", "j_ex_met_a", "j_ex_met_c"], [-1, 0, 1], At(0), At(1), At(2))),
        ];
        Assertions.Check(others.Append(hat).Distinct().Count() == 4, "a bone moved, hung elsewhere or named otherwise reads as another");
        var skeleton = new Skeleton();
        skeleton.Set(Body());
        skeleton.Set(Hat(1, names, [-1, 0, 1], At(0), At(1), At(2)));
        Assertions.Check(skeleton.Rests() is { Count: 1 } rests && rests[3] == hat, "a skeleton names each partial's by its index, one without a rest pose left out");
    }

    static void BoneTree()
    {
        var body = Body();
        Assertions.Check(body.Bones.Length == 6 && body.RootBones.Count == 1 && body.RootBones[0].Name == "n_root", "one root");
        Assertions.Check(body.Bones[4].Parent?.Name == "j_kubi" && body.Bones[1].Children.Count == 2, "parents and children");
        Assertions.Check(body.Bones[0].IsSkeletonRoot && !Face().Bones[0].IsSkeletonRoot && Face().Bones[0].IsPartialRoot, "only the body's root is the skeleton root");
        Assertions.Check(body.PosePresent && body.IdText == "0x00000001" && body.BoneCountText == "6", "display text");
        var empty = PartialSkeleton.Empty(3, new PartialIdentity(5, 0, 0), "hair.sklb");
        Assertions.Check(empty.Bones.Length == 0 && !empty.PosePresent && empty.Index == 3, "an empty partial");
    }

    static void BadParents()
    {
        var partial = PartialSkeleton.Build(0, default, "", ["a", "b", "c"], [-1, 7, 2], -1, -1);
        Assertions.Check(partial.Bones[1].IsPartialRoot && partial.Bones[2].IsPartialRoot && partial.RootBones.Count == 3,
            "a parent outside the skeleton or the bone itself makes a root");
        var shorter = PartialSkeleton.Build(0, default, "", ["a", "b", "c"], [-1, 0], -1, -1);
        Assertions.Check(shorter.Bones.Length == 2, "only bones with both a name and a parent are built");
    }

    static void SingleRootLink()
    {
        var skeleton = new Skeleton();
        skeleton.Set(Body());
        skeleton.Set(Face());
        skeleton.Link();
        var faceRoot = skeleton.Partial(1)!.Bones[0];
        Assertions.Check(faceRoot.Parent?.Name == "j_kao" && faceRoot.Parent.PartialIndex == 0, "the face root hangs on the body's j_kao");
        Assertions.Check(skeleton.Partial(0)!.Bones[4].Children.Contains(faceRoot), "and is its child");
        Assertions.Check(skeleton.BoneCount == 9, "bone count over partials");
    }

    static void MultiRootLink()
    {
        var skeleton = new Skeleton();
        skeleton.Set(Body());
        skeleton.Set(PartialSkeleton.Build(2, default, "gear.sklb", ["j_kosi", "j_sebo_a", "x_extra"], [-1, -1, 1], 0, 0));
        skeleton.Link();
        var gear = skeleton.Partial(2)!;
        Assertions.Check(gear.Bones[0].Parent?.Name == "j_kosi" && gear.Bones[1].Parent?.Name == "j_sebo_a", "several roots hang on body bones of the same name");
        Assertions.Check(gear.Bones[2].Parent == gear.Bones[1], "their own children stay");
    }

    static void Relink()
    {
        var skeleton = new Skeleton();
        skeleton.Set(Body());
        skeleton.Set(Face());
        skeleton.Link();
        skeleton.Set(Face(id: 3));
        skeleton.Link();
        var bodyKao = skeleton.Partial(0)!.Bones[4];
        Assertions.Check(bodyKao.Children.Count == 1 && bodyKao.Children[0] == skeleton.Partial(1)!.Bones[0], "a rebuilt partial replaces the old link");
        skeleton.Set(Body(id: 4));
        skeleton.Link();
        Assertions.Check(skeleton.Partial(1)!.Bones[0].Parent == skeleton.Partial(0)!.Bones[4], "a rebuilt body takes the partials again");
    }

    static void SkippedLinks()
    {
        var skeleton = new Skeleton();
        skeleton.Set(Body());
        skeleton.Set(PartialSkeleton.Build(1, default, "", ["j_kao", "x"], [-1, 0], 4, 1));
        skeleton.Set(PartialSkeleton.Build(2, default, "", ["j_kao"], [-1], 99, 0));
        skeleton.Link();
        var notRoot = skeleton.Partial(1)!.Bones[1];
        Assertions.Check(notRoot.Parent == skeleton.Partial(1)!.Bones[0] && skeleton.Partial(1)!.Bones[0].Parent == null,
            "a connected bone that is not a root keeps its own parent");
        Assertions.Check(skeleton.Partial(2)!.Bones[0].Parent == null, "a connected index outside the body links nothing");
        var lone = new Skeleton();
        lone.Set(Face());
        lone.Link();
        Assertions.Check(lone.Partial(1)!.Bones[0].Parent == null && lone.Partial(0) == null, "without a body nothing is linked");
    }

    static void Truncate()
    {
        var skeleton = new Skeleton();
        skeleton.Set(Body());
        skeleton.Set(Face());
        Assertions.Check(!skeleton.Truncate(2) && skeleton.Partials.Count == 2, "truncating to the same count changes nothing");
        Assertions.Check(skeleton.Truncate(1) && skeleton.Partials.Count == 1 && skeleton.Partial(1) == null, "fewer partials drops the rest");
    }

    static void Flags()
    {
        Assertions.Check(SkeletonMarkers.Detect(["n_root", "j_kosi"]) == SkeletonFlags.None, "plain body: no flags");
        Assertions.Check(SkeletonMarkers.Detect(["n_sippo_a", "iv_ko_c_l", "j_f_bero_01", "j_f_face"])
            == (SkeletonFlags.Tail | SkeletonFlags.Ivcs | SkeletonFlags.DawntrailFaceBrio | SkeletonFlags.DawntrailFaceKtisis), "every marker");
        Assertions.Check(SkeletonMarkers.Detect(["j_f_face"]) == SkeletonFlags.DawntrailFaceKtisis, "the two Dawntrail checks are separate");
        Assertions.Check(SkeletonMarkers.Detect(["n_sippo_b", "iv_ko_c_r"]) == SkeletonFlags.None, "near names don't count");
        var text = SkeletonMarkers.Describe(SkeletonFlags.Tail | SkeletonFlags.DawntrailFaceBrio);
        Assertions.Check(text == "tail yes, IVCS no, Dawntrail face by j_f_bero_01 yes, by j_f_face no", "describe names both Dawntrail checks");
    }

    static void FlagsIgnoreHiddenBones()
    {
        var skeleton = new Skeleton();
        skeleton.Set(Body());
        skeleton.Set(Face());
        skeleton.Link();
        Assertions.Check(SkeletonMarkers.Detect(skeleton.VisibleBoneNames()) == (SkeletonFlags.Tail | SkeletonFlags.DawntrailFaceBrio | SkeletonFlags.DawntrailFaceKtisis),
            "flags from a body and a face");
        var rootOnly = new Skeleton();
        rootOnly.Set(PartialSkeleton.Build(0, default, "", ["n_sippo_a"], [-1], -1, -1));
        Assertions.Check(SkeletonMarkers.Detect(rootOnly.VisibleBoneNames()) == SkeletonFlags.None, "a marker that is a partial root is hidden, as Brio's visible-bone lookup skips it");
        Assertions.Check(skeleton.FirstVisible("j_kao")?.PartialIndex == 0, "the visible j_kao is the body's, not the face's root copy");
    }

    static void Projection()
    {
        var toClip = Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, 0.1f, 100f);
        var ahead = PoseGizmo.Project(new Vector3(0, 0, -5), toClip, new Vector2(10, 20), new Vector2(200, 100), out var screen);
        Assertions.Check(ahead && Vector2.Distance(screen, new Vector2(110, 70)) < 1e-3f, "a point straight ahead lands in the middle of the screen");
        Assertions.Check(!PoseGizmo.Project(new Vector3(0, 0, 5), toClip, Vector2.Zero, Vector2.One, out _), "a point behind the camera has no place");
        var world = PoseGizmo.World(new Vector3(1, 2, 3), Quaternion.Identity, new Vector3(2));
        Assertions.Check(Vector3.Distance(Vector3.Transform(new Vector3(1, 0, 0), world), new Vector3(3, 2, 3)) < 1e-5f, "model space is scaled, then moved");
    }
}
