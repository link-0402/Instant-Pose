using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// One frame's camera, depth buffer and picture size as the effects' constants need them, worked out once a tick. Every value is
/// safe to divide by; without a camera, or where its matrices are no use, it looks down -Z with a 60 degree field of view.
/// </summary>
internal readonly struct EffectView
{
    public EffectView(
        uint width,
        uint height,
        float nearPlane,
        float farPlane,
        Vector2 depthScale,
        bool hasDepth,
        bool reversedZ,
        bool isOrtho,
        (Matrix4x4 View, Matrix4x4 Projection)? camera)
    {
        Width = Math.Max(1u, width);
        Height = Math.Max(1u, height);
        Size = new Vector2(Width, Height);
        InvSize = new Vector2(1f / Width, 1f / Height);
        Aspect = (float)Width / Height;
        Near = float.IsFinite(nearPlane) && nearPlane > 1e-4f ? nearPlane : 0.1f;
        Far = float.IsFinite(farPlane) && farPlane > Near ? farPlane : 1000f;
        DepthScale = ClampScale(depthScale);
        HasDepth = hasDepth;
        ReversedZ = reversedZ;
        IsOrtho = isOrtho;
        Camera = camera;

        CamRight = Vector3.UnitX;
        CamUp = Vector3.UnitY;
        CamForward = -Vector3.UnitZ;
        ProjM11 = 1.732f;
        ProjM22 = 1.732f * Aspect;
        if (camera is { View: var view, Projection: var proj })
        {
            if (Matrix4x4.Invert(view, out var inv))
            {
                CamPos = inv.Translation;
                CamRight = SafeNorm(new Vector3(inv.M11, inv.M12, inv.M13), Vector3.UnitX);
                CamUp = SafeNorm(new Vector3(inv.M21, inv.M22, inv.M23), Vector3.UnitY);
                CamForward = SafeNorm(new Vector3(-inv.M31, -inv.M32, -inv.M33), -Vector3.UnitZ);
            }
            if (float.IsFinite(proj.M11) && MathF.Abs(proj.M11) > 1e-4f)
                ProjM11 = proj.M11;
            if (float.IsFinite(proj.M22) && MathF.Abs(proj.M22) > 1e-4f)
                ProjM22 = proj.M22;
        }
        InvProjX = 1f / ProjM11;
        InvProjY = 1f / ProjM22;
    }

    public uint Width { get; }
    public uint Height { get; }
    public Vector2 Size { get; }
    public Vector2 InvSize { get; }
    public float Aspect { get; }
    public float Near { get; }
    public float Far { get; }
    public Vector2 DepthScale { get; }
    public bool HasDepth { get; }
    public bool ReversedZ { get; }
    public bool IsOrtho { get; }
    public (Matrix4x4 View, Matrix4x4 Projection)? Camera { get; }
    public Vector3 CamPos { get; }
    public Vector3 CamRight { get; }
    public Vector3 CamUp { get; }
    public Vector3 CamForward { get; }
    public float ProjM11 { get; }
    public float ProjM22 { get; }
    public float InvProjX { get; }
    public float InvProjY { get; }

    public static Vector2 ClampScale(Vector2 s) => new(
        float.IsFinite(s.X) && s.X > 0.01f ? Math.Clamp(s.X, 0.05f, 1f) : 1f,
        float.IsFinite(s.Y) && s.Y > 0.01f ? Math.Clamp(s.Y, 0.05f, 1f) : 1f);

    public static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        var len = v.Length();
        return float.IsFinite(len) && len > 1e-5f ? v / len : fallback;
    }

    public static Vector3 SrgbToLin(Vector3 c) => new(
        MathF.Pow(Math.Clamp(c.X, 0f, 1f), 2.2f),
        MathF.Pow(Math.Clamp(c.Y, 0f, 1f), 2.2f),
        MathF.Pow(Math.Clamp(c.Z, 0f, 1f), 2.2f));
}
