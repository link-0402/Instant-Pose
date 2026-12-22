// The solvers and the contact code are LinkIk's (the LinkIk/ submodule); their types keep the names they had here. One alias a type, never the
// whole namespace: LinkIk has types of its own called HandShape, CapsuleBody, Bone and BoneTransform.
global using ArmChain = LinkIk.Posing.ArmChain;
global using ArmReachSolver = LinkIk.Posing.ArmReachSolver;
global using ArmStage = LinkIk.Posing.ArmStage;
global using HandChain = LinkIk.Posing.HandChain;
global using HandFinger = LinkIk.Posing.HandFinger;
global using HandRig = LinkIk.Posing.HandRig;
global using HandShape = LinkIk.Posing.FingerPose;
global using HandShapes = LinkIk.Posing.HandShapes;
global using HeadSolver = LinkIk.Posing.HeadSolver;
global using HipAnchor = LinkIk.Posing.HipAnchor;
global using HipSolver = LinkIk.Posing.HipSolver;
global using IArmObstacle = LinkIk.Posing.IArmObstacle;
global using JointLimit = LinkIk.Posing.JointLimit;
global using JointLimits = LinkIk.Posing.JointLimits;
global using JointRange = LinkIk.Posing.JointRange;
global using LimbClear = LinkIk.Posing.LimbClear;
global using LimbKind = LinkIk.Posing.LimbKind;
global using LimbRest = LinkIk.Posing.LimbRest;
global using LimbSwing = LinkIk.Posing.LimbSwing;
global using MotionMath = LinkIk.Posing.MotionMath;
global using MotionMirror = LinkIk.Posing.MotionMirror;
global using MotionSide = LinkIk.Posing.MotionSide;
global using MotionTransform = LinkIk.Posing.MotionTransform;
global using PinChain = LinkIk.Posing.PinChain;
global using PinChains = LinkIk.Posing.PinChains;
global using PinChainShape = LinkIk.Posing.PinChainShape;
global using PinSolver = LinkIk.Posing.PinSolver;
global using PinSpec = LinkIk.Posing.PinSpec;
global using PoseRig = LinkIk.Posing.PoseRig;
global using ReachWay = LinkIk.Posing.ReachWay;
global using RigBone = LinkIk.Posing.RigBone;
global using TurnIkState = LinkIk.Posing.TurnIkState;
global using TurnSolver = LinkIk.Posing.TurnSolver;
// Contact with bodies.
global using BodySurface = LinkIk.Posing.BodySurface;
global using ContactBody = LinkIk.Posing.ContactBody;
global using ContactFit = LinkIk.Posing.ContactFit;
global using ContactFits = LinkIk.Posing.ContactFits;
global using ContactSkin = LinkIk.Posing.ContactSkin;
global using ContactSpot = LinkIk.Posing.ContactSpot;
global using ContactSurface = LinkIk.Posing.ContactSurface;
global using HandContactDrag = LinkIk.Posing.HandContactDrag;
global using HandContactResult = LinkIk.Posing.HandContactResult;
global using HandDepth = LinkIk.Posing.HandDepth;
global using IContactArm = LinkIk.Posing.IContactArm;
global using LimbBones = LinkIk.Posing.LimbBones;
global using PalmRig = LinkIk.Posing.PalmRig;
global using PosedSurface = LinkIk.Posing.PosedSurface;
global using SkinMath = LinkIk.Posing.SkinMath;
global using SurfaceBodyStats = LinkIk.Posing.SurfaceBodyStats;
global using SurfaceBuilder = LinkIk.Posing.SurfaceBuilder;
global using SurfaceBuildStats = LinkIk.Posing.SurfaceBuildStats;
global using SurfacePoint = LinkIk.Posing.SurfacePoint;

using System.Runtime.CompilerServices;
using LinkIk.Posing;

namespace InstantPose.Posing;

/// <summary>The solvers' refusals in this plugin's words, with its readable bone names. No game access: the offline tests compile this file.</summary>
internal static class PosingWords
{
    // Before anything here runs, in the plugin and in the tests alike: one place for both, and no use of the solvers can come first.
#pragma warning disable CA2255 // Meant for applications, as a library's would run in somebody else's; the plugin is its own.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Set()
    {
        PosingText.MissingBone = bone => $"This skeleton has no bone {BoneNames.Readable(bone)}.";
        PosingText.WrongTop = (name, bone, top) =>
            $"{name} lets {BoneNames.Readable(bone)} bend up to {BoneNames.Readable(top)}, which isn't above it below the body.";
    }
}
