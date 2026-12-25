// The solvers and the contact code are APE's (the Ape/ submodule); their types keep the names they had here. One alias a type, never the
// whole namespace: APE has types of its own called HandShape, CapsuleBody, Bone and BoneTransform.
global using ArmBones = Ape.Posing.ArmBones;
global using ArmChain = Ape.Posing.ArmChain;
global using ArmReachSolver = Ape.Posing.ArmReachSolver;
global using ArmStage = Ape.Posing.ArmStage;
global using ElbowDragState = Ape.Posing.ElbowDragState;
global using ElbowSolver = Ape.Posing.ElbowSolver;
global using HandChain = Ape.Posing.HandChain;
global using HandFinger = Ape.Posing.HandFinger;
global using HandRig = Ape.Posing.HandRig;
global using HandShape = Ape.Posing.FingerPose;
global using HandShapes = Ape.Posing.HandShapes;
global using HeadSolver = Ape.Posing.HeadSolver;
global using HipAnchor = Ape.Posing.HipAnchor;
global using HipSolver = Ape.Posing.HipSolver;
global using IArmObstacle = Ape.Posing.IArmObstacle;
global using JointLimit = Ape.Posing.JointLimit;
global using JointLimits = Ape.Posing.JointLimits;
global using JointRange = Ape.Posing.JointRange;
global using LimbClear = Ape.Posing.LimbClear;
global using LimbKind = Ape.Posing.LimbKind;
global using LimbRest = Ape.Posing.LimbRest;
global using LimbSwing = Ape.Posing.LimbSwing;
global using MotionMath = Ape.Posing.MotionMath;
global using MotionMirror = Ape.Posing.MotionMirror;
global using MotionSide = Ape.Posing.MotionSide;
global using MotionTransform = Ape.Posing.MotionTransform;
global using PinChain = Ape.Posing.PinChain;
global using PinChains = Ape.Posing.PinChains;
global using PinChainShape = Ape.Posing.PinChainShape;
global using PinSolver = Ape.Posing.PinSolver;
global using PinSpec = Ape.Posing.PinSpec;
global using PoseRig = Ape.Posing.PoseRig;
global using ReachWay = Ape.Posing.ReachWay;
global using RigBone = Ape.Posing.RigBone;
global using TurnIkState = Ape.Posing.TurnIkState;
global using TurnSolver = Ape.Posing.TurnSolver;
// Contact with bodies.
global using BodySurface = Ape.Posing.BodySurface;
global using ContactBody = Ape.Posing.ContactBody;
global using ContactFit = Ape.Posing.ContactFit;
global using ContactFits = Ape.Posing.ContactFits;
global using ContactSkin = Ape.Posing.ContactSkin;
global using ContactSpot = Ape.Posing.ContactSpot;
global using ContactSurface = Ape.Posing.ContactSurface;
global using HandContactDrag = Ape.Posing.HandContactDrag;
global using HandContactResult = Ape.Posing.HandContactResult;
global using HandDepth = Ape.Posing.HandDepth;
global using IContactArm = Ape.Posing.IContactArm;
global using LimbBones = Ape.Posing.LimbBones;
global using PalmRig = Ape.Posing.PalmRig;
global using PosedSurface = Ape.Posing.PosedSurface;
global using SkinMath = Ape.Posing.SkinMath;
global using SurfaceBodyStats = Ape.Posing.SurfaceBodyStats;
global using SurfaceBuilder = Ape.Posing.SurfaceBuilder;
global using SurfaceBuildStats = Ape.Posing.SurfaceBuildStats;
global using SurfacePoint = Ape.Posing.SurfacePoint;

using System.Runtime.CompilerServices;
using Ape.Posing;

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
