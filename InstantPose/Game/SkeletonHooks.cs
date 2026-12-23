using Dalamud.Hooking;
using Dalamud.Plugin.Services;

namespace InstantPose.Game;

/// <summary>
/// The point in the game's frame where Brio's <c>SkeletonService</c> writes poses, after the bone physics update: the detour runs the game's
/// function first, then records the call (count, thread, time) and runs the pose writer (<see cref="Posing.PoseWriter"/>). Measured once per
/// frame on the framework thread (2026-12-01). The argument is never read.
/// </summary>
internal sealed class SkeletonHooks : IDisposable
{
    // Brio SkeletonService.cs:58.
    private const string UpdateBonePhysicsSignature = "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 54 41 56 48 83 EC ?? 48 8B 59 ?? 45 33 E4";

    private delegate nint UpdateBonePhysicsDelegate(nint a1);

    private readonly IPluginLog log;
    private readonly Action afterBonePhysics;
    private readonly Hook<UpdateBonePhysicsDelegate>? updateBonePhysicsHook;

    /// <param name="afterBonePhysics">Runs after the game's bone physics update each frame; its exceptions are caught and counted.</param>
    public SkeletonHooks(HookFactory hooks, IPluginLog log, Action afterBonePhysics)
    {
        this.log = log;
        this.afterBonePhysics = afterBonePhysics;
        updateBonePhysicsHook = hooks.FromSignature<UpdateBonePhysicsDelegate>(UpdateBonePhysics, UpdateBonePhysicsSignature, UpdateBonePhysicsDetour);
        hooks.Enable(UpdateBonePhysics, updateBonePhysicsHook);
    }

    public HookStatus UpdateBonePhysics { get; } = new("UpdateBonePhysics", "signature (Brio)");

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

    public void Dispose()
    {
        updateBonePhysicsHook?.Dispose();
        UpdateBonePhysics.MarkDisposed();
    }
}
