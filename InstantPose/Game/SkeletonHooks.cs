using Dalamud.Hooking;
using Dalamud.Plugin.Services;

namespace InstantPose.Game;

/// <summary>
/// The two points in the game's frame where Brio's <c>SkeletonService</c> writes and reads back poses:
/// after the bone physics update, and after the skeletons are finalized for rendering. Observe only for now:
/// each detour runs the game's function first, then records the call (count, thread, time). After the bone physics
/// update the detour also runs the pose writer (<see cref="Posing.PoseWriter"/>). Both functions were measured once per
/// frame on the framework thread (2026-12-01). The argument is never read.
/// </summary>
internal sealed class SkeletonHooks : IDisposable
{
    // Brio SkeletonService.cs:58.
    private const string UpdateBonePhysicsSignature = "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 54 41 56 48 83 EC ?? 48 8B 59 ?? 45 33 E4";

    // Brio SkeletonService.cs:62, "JMP in Framework.TaskRenderGraphicsRender".
    private const string FinalizeSkeletonsSignature = "40 53 57 41 54 41 55 48 83 EC ?? ?? 48 ?? ?? ?? ?? ?? ?? ?? 4C";

    private delegate nint UpdateBonePhysicsDelegate(nint a1);
    private delegate void FinalizeSkeletonsDelegate(nint a1);

    private readonly IPluginLog log;
    private readonly Action afterBonePhysics;
    private readonly Hook<UpdateBonePhysicsDelegate>? updateBonePhysicsHook;
    private readonly Hook<FinalizeSkeletonsDelegate>? finalizeSkeletonsHook;

    /// <param name="afterBonePhysics">Runs after the game's bone physics update each frame; its exceptions are caught and counted.</param>
    public SkeletonHooks(HookFactory hooks, IPluginLog log, Action afterBonePhysics)
    {
        this.log = log;
        this.afterBonePhysics = afterBonePhysics;
        updateBonePhysicsHook = hooks.FromSignature<UpdateBonePhysicsDelegate>(UpdateBonePhysics, UpdateBonePhysicsSignature, UpdateBonePhysicsDetour);
        finalizeSkeletonsHook = hooks.FromSignature<FinalizeSkeletonsDelegate>(FinalizeSkeletons, FinalizeSkeletonsSignature, FinalizeSkeletonsDetour);
        hooks.Enable(UpdateBonePhysics, updateBonePhysicsHook);
        hooks.Enable(FinalizeSkeletons, finalizeSkeletonsHook);
    }

    public HookStatus UpdateBonePhysics { get; } = new("UpdateBonePhysics", "signature (Brio)");

    public HookStatus FinalizeSkeletons { get; } = new("FinalizeSkeletons", "signature (Brio)");

    private nint UpdateBonePhysicsDetour(nint a1)
    {
        var result = updateBonePhysicsHook!.OriginalDisposeSafe(a1);
        try
        {
            UpdateBonePhysics.Record();
            afterBonePhysics();
        }
        catch (Exception error)
        {
            UpdateBonePhysics.Fail(error, log);
        }
        return result;
    }

    private void FinalizeSkeletonsDetour(nint a1)
    {
        finalizeSkeletonsHook!.OriginalDisposeSafe(a1);
        try
        {
            FinalizeSkeletons.Record();
        }
        catch (Exception error)
        {
            FinalizeSkeletons.Fail(error, log);
        }
    }

    public void Dispose()
    {
        updateBonePhysicsHook?.Dispose();
        finalizeSkeletonsHook?.Dispose();
        UpdateBonePhysics.MarkDisposed();
        FinalizeSkeletons.MarkDisposed();
    }
}
