namespace InstantPose.Resize;

// A game depth texture as plain values: its ID3D11Texture2D pointer, allocated size and format.
internal readonly record struct DepthTextureInfo(ulong Resource, uint Width, uint Height, uint Format);

internal readonly record struct DepthSelection(ulong Resource, uint Width, uint Height,
    uint SceneWidth, uint SceneHeight, bool FellBack);

internal static class DepthTargetSelector
{
    // The hair-strand buffer (main depth plus the semi-transparent pass) sits in an
    // unnamed field, so it is used only while it still looks like a twin of the solid
    // depth. Otherwise a game patch that moved the field falls back to solid depth.
    public static DepthSelection? Select(DepthMode mode, DepthTextureInfo solid, DepthTextureInfo transparent,
        uint sceneWidth, uint sceneHeight)
    {
        if (mode == DepthMode.Off || solid.Resource == 0) return null;
        if (mode != DepthMode.WithHairStrands)
            return new(solid.Resource, solid.Width, solid.Height, sceneWidth, sceneHeight, false);
        bool recognised = transparent.Resource != 0 && transparent.Resource != solid.Resource &&
            transparent.Width == solid.Width && transparent.Height == solid.Height && transparent.Format == solid.Format;
        return recognised
            ? new(transparent.Resource, transparent.Width, transparent.Height, sceneWidth, sceneHeight, false)
            : new(solid.Resource, solid.Width, solid.Height, sceneWidth, sceneHeight, true);
    }
}
