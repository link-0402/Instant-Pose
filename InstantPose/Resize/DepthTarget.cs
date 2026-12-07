using System.Reflection;
using System.Runtime.InteropServices;
using Dalamud;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;

namespace InstantPose.Resize;

// Reads the game's depth textures from typed FFXIVClientStructs fields. It only copies
// pointers and sizes; it never calls into a texture or COM object. Taking a field's address
// (&texture->Field) computes it from the declared layout without reading the texture.
internal sealed unsafe class DepthTarget
{
    // FFXIVClientStructs declares the hair-strand buffer (UnkE8) as internal. Use the
    // offset and type it declares, so a ClientStructs update that moves the field is
    // followed and one that removes it falls back to solid depth.
    private static readonly int TransparentOffset = FindTransparentOffset();
    private DepthSelection? _last;

    public DepthSelection? Read(DepthMode mode)
    {
        var device = Device.Instance();
        if (device == null || mode == DepthMode.Off) return _last = null;
        // The game recreates its render targets during a resize: keep the last pin until it settles.
        if (device->RequestResolutionChange != 0) return _last;
        var manager = RenderTargetManager.Instance();
        if (manager == null) return _last = null;
        var transparent = TransparentOffset >= 0 ? *(Texture**)((byte*)manager + TransparentOffset) : null;
        return _last = DepthTargetSelector.Select(mode, Info(manager->DepthStencil), SafeInfo(transparent),
            manager->Resolution_Width, manager->Resolution_Height);
    }

    // The depth size is the D3D allocation (AllocatedWidth/Height). Under DLSS ActualWidth/Height
    // is the render size, the same as Resolution_Width/Height, which would make the rescale 1:1.
    private static DepthTextureInfo Info(Texture* texture) => texture == null ? default
        : new((ulong)texture->D3D11Texture2D, texture->AllocatedWidth, texture->AllocatedHeight, (uint)texture->TextureFormat);

    // The unnamed slot may hold anything once its declaration goes stale after a game patch,
    // so the texture behind it is read through ReadProcessMemory. Any failed read gives an
    // empty record, and the selector then falls back to solid depth.
    private static DepthTextureInfo SafeInfo(Texture* texture)
        => texture != null &&
            SafeMemory.Read<nint>((nint)(&texture->D3D11Texture2D), out var resource) &&
            SafeMemory.Read<uint>((nint)(&texture->AllocatedWidth), out var width) &&
            SafeMemory.Read<uint>((nint)(&texture->AllocatedHeight), out var height) &&
            SafeMemory.Read<uint>((nint)(&texture->TextureFormat), out var format)
            ? new((ulong)resource, width, height, format) : default;

    private static int FindTransparentOffset()
    {
        var field = typeof(RenderTargetManager).GetField("UnkE8", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return field != null && field.FieldType == typeof(Texture*) && field.GetCustomAttribute<FieldOffsetAttribute>() is { } offset
            ? offset.Value : -1;
    }
}
