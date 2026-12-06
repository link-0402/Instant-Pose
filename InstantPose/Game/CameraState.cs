using System.Numerics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using ClientCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;

namespace InstantPose.Game;

/// <summary>
/// The four game camera fields ClientStructs doesn't name, at their offsets from the start of the camera, kept here only. The offsets and types
/// are Brio's (<c>Game/Camera/BrioCamera.cs</c>, GPL-3.0, which credits some of them to Lights, Camera, Action by NeNeppie) and Ktisis's
/// (<c>Structs/Camera/GameCameraEx.cs</c>, GPL-3.0), which agree. The camera properties write them (<c>CameraControl</c>); unmeasured on the
/// current patch (p5-map open check 4).
/// </summary>
[StructLayout(LayoutKind.Explicit)]
internal struct CameraLayout
{
    /// <summary>Added to the camera's FoV; Brio's "FoV" slider. Brio: -0.5 to 0.5, 0 by default.</summary>
    [FieldOffset(0x13C)] public float Zoom;

    /// <summary>Pan and tilt, two angles on top of <c>DirH</c> and <c>DirV</c>.</summary>
    [FieldOffset(0x160)] public Vector2 Pan;

    [FieldOffset(0x170)] public float Roll;

    /// <summary>The distances the collision check leaves the camera at; Brio and Ktisis write both when collision is off.</summary>
    [FieldOffset(0x218)] public Vector2 Collide;
}

/// <summary>One of the camera manager's cameras: its slot, address, virtual table and the table's <c>Update</c> (vf 3).</summary>
internal readonly record struct CameraSlot(int Index, nint Address, nint VirtualTable, nint Update);

/// <summary>The active game camera as the Bridge reports it, read on the framework thread.</summary>
internal readonly record struct CameraSnapshot(int ActiveIndex, int PreviousIndex, nint Address, CameraValues Values, float MinFoV, float MaxFoV,
    string ZoomMode, float? RenderFoV, float? RenderFoV2, nint VirtualTable, nint Update);

/// <summary>
/// Reads and writes the game camera's fields: ClientStructs' where it names them (distance, its limits and eased distance, FoV, <c>DirH</c>,
/// <c>DirV</c> and the pitch limits <c>DirVMin</c> and <c>DirVMax</c>; Ktisis's names for the last two are swapped) and <see cref="CameraLayout"/>
/// for the rest. The active camera is <c>CameraManager.GetActiveCamera()</c>, as Brio and Ktisis take it; the vault has the GPose camera at
/// index 0 (unchecked across patches, p5-map open check 2). Framework thread only.
/// </summary>
internal sealed unsafe class CameraState : ICameraGame
{
    public nint ActiveCamera => ActiveAddress();

    /// <summary>The active camera's address, or 0 without one.</summary>
    public static nint ActiveAddress() => (nint)Active();

    public CameraValues? Read(nint camera)
    {
        if (camera == 0)
            return null;
        var game = (ClientCamera*)camera;
        var layout = (CameraLayout*)camera;
        var render = game->CameraBase.SceneCamera.RenderCamera;
        return new CameraValues(game->Distance, game->InterpDistance, game->MinDistance, game->MaxDistance, game->FoV,
            game->DirH, game->DirV, game->DirVMin, game->DirVMax, layout->Zoom, layout->Pan, layout->Roll, layout->Collide,
            render != null && render->IsOrtho, render != null ? render->OrthoHeight : 0);
    }

    public void Write(nint camera, CameraValues values, CameraFields fields)
    {
        if (camera == 0)
            return;
        var game = (ClientCamera*)camera;
        var layout = (CameraLayout*)camera;
        if ((fields & CameraFields.Distance) != 0)
            game->Distance = values.Distance;
        if ((fields & CameraFields.InterpDistance) != 0)
            game->InterpDistance = values.InterpDistance;
        if ((fields & CameraFields.MinDistance) != 0)
            game->MinDistance = values.MinDistance;
        if ((fields & CameraFields.MaxDistance) != 0)
            game->MaxDistance = values.MaxDistance;
        if ((fields & CameraFields.FoV) != 0)
            game->FoV = values.FoV;
        if ((fields & CameraFields.DirH) != 0)
            game->DirH = values.DirH;
        if ((fields & CameraFields.DirV) != 0)
            game->DirV = values.DirV;
        if ((fields & CameraFields.DirVMin) != 0)
            game->DirVMin = values.DirVMin;
        if ((fields & CameraFields.DirVMax) != 0)
            game->DirVMax = values.DirVMax;
        if ((fields & CameraFields.Zoom) != 0)
            layout->Zoom = values.Zoom;
        if ((fields & CameraFields.Pan) != 0)
            layout->Pan = values.Pan;
        if ((fields & CameraFields.Roll) != 0)
            layout->Roll = values.Roll;
        if ((fields & CameraFields.Collide) != 0)
            layout->Collide = values.Collide;
        // The render camera's two fields (ClientStructs' IsOrtho +0x200 and OrthoHeight +0x1FC, as the vault measured them): the game builds an
        // orthographic projection from them on the next frame and never resets them.
        var render = game->CameraBase.SceneCamera.RenderCamera;
        if (render == null)
            return;
        if ((fields & CameraFields.IsOrtho) != 0)
            render->IsOrtho = values.IsOrtho;
        if ((fields & CameraFields.OrthoHeight) != 0)
            render->OrthoHeight = values.OrthoHeight;
    }

    public CameraScene? ReadScene(nint camera)
    {
        if (camera == 0)
            return null;
        ref var scene = ref ((ClientCamera*)camera)->CameraBase.SceneCamera;
        return new CameraScene(scene.Object.Position, scene.LookAtVector, scene.Vector_1);
    }

    /// <summary>The free camera's write (Instant Edit's <c>FreeCamera.SetView</c>): position, look-at and up, after the game's update.</summary>
    public void WriteScene(nint camera, CameraScene view)
    {
        if (camera == 0)
            return;
        ref var scene = ref ((ClientCamera*)camera)->CameraBase.SceneCamera;
        scene.Object.Position = view.Position;
        scene.LookAtVector = view.LookAt;
        scene.Vector_1 = view.Up;
    }

    public int ZoomMode(nint camera) => camera == 0 ? 0 : (int)((ClientCamera*)camera)->ZoomMode;

    public Vector3? Eye(nint camera)
    {
        if (camera == 0)
            return null;
        Matrix4x4 view = ((ClientCamera*)camera)->CameraBase.SceneCamera.ViewMatrix;
        // The game keeps something else in the last element (GameCamera.Read).
        view.M44 = 1;
        return Matrix4x4.Invert(view, out var inverse) ? inverse.Translation : null;
    }

    /// <summary>
    /// The camera's scene position and look-at (<c>SceneCamera.Object.Position</c> and <c>LookAtVector</c>, which Brio's and Ktisis's update
    /// detours move): with an offset or a fixed position, as the update hook left them. Null for no camera.
    /// </summary>
    public static (Vector3 Position, Vector3 LookAt)? Scene(nint camera)
    {
        if (camera == 0)
            return null;
        ref var scene = ref ((ClientCamera*)camera)->CameraBase.SceneCamera;
        return (scene.Object.Position, scene.LookAtVector);
    }

    /// <summary>The active camera with the manager's indices, its render camera's FoV and its virtual table; null without one.</summary>
    public CameraSnapshot? Snapshot()
    {
        var manager = CameraManager.Instance();
        var camera = Active();
        if (manager == null || camera == null || Read((nint)camera) is not { } values)
            return null;
        var render = camera->CameraBase.SceneCamera.RenderCamera;
        var table = camera->CameraBase.VirtualTable;
        return new CameraSnapshot(manager->ActiveCameraIndex, manager->PreviousCameraIndex, (nint)camera, values, camera->MinFoV, camera->MaxFoV,
            camera->ZoomMode.ToString(), render != null ? render->FoV : null, render != null ? render->FoV_2 : null,
            (nint)table, table != null ? (nint)table->Update : 0);
    }

    /// <summary>The camera manager's cameras (its five slots), empty ones left out.</summary>
    public static List<CameraSlot> Slots()
    {
        var slots = new List<CameraSlot>();
        var manager = CameraManager.Instance();
        if (manager == null)
            return slots;
        var cameras = manager->Cameras;
        for (var i = 0; i < cameras.Length; i++)
        {
            var camera = cameras[i].Value;
            if (camera == null)
                continue;
            var table = camera->CameraBase.VirtualTable;
            slots.Add(new CameraSlot(i, (nint)camera, (nint)table, table != null ? (nint)table->Update : 0));
        }
        return slots;
    }

    /// <summary>The active camera's <c>Update</c> (vf 3 of <c>CameraBase</c>'s table), or 0 without a camera.</summary>
    public static nint ActiveUpdate()
    {
        var camera = Active();
        var table = camera != null ? camera->CameraBase.VirtualTable : null;
        return table != null ? (nint)table->Update : 0;
    }

    /// <summary>
    /// The active camera's <c>GetCameraTargetObject</c>, or 0 without a camera: slot 18 (+0x90) of ClientStructs' <c>Camera.VirtualTable</c>
    /// (<c>Client.Game.Camera.CameraVirtualTable</c>). It is the same table pointer as <c>CameraBase.VirtualTable</c> at the camera's start,
    /// whose type stops at slot 9, so the game camera's own type is the one that reaches the slot. The slot Ktisis hooks
    /// (<c>CameraModule.InitVfHook</c>, its table found by a signature) and LookAtMe hooks by index.
    /// </summary>
    public static nint ActiveTargetObject()
    {
        var camera = Active();
        var table = camera != null ? camera->VirtualTable : null;
        return table != null ? (nint)table->GetCameraTargetObject : 0;
    }

    private static ClientCamera* Active()
    {
        var manager = CameraManager.Instance();
        return manager == null ? null : manager->GetActiveCamera();
    }
}
