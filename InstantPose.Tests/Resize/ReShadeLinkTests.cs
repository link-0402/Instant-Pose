using InstantPose.Resize;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace InstantPose.Tests.Resize;

public class ReShadeLinkTests
{
    private static int Offset<T>(string field) => Marshal.OffsetOf<T>(field).ToInt32();

    [Fact]
    public void WireLayoutMatchesNative()
    {
        Assert.Equal(64, Marshal.SizeOf<WrpState>());
        Assert.Equal(64, Marshal.SizeOf<WrpStatus>());
        // The link passes raw pointers without marshalling: native writes 64 bytes into these.
        Assert.Equal(64, Unsafe.SizeOf<WrpState>());
        Assert.Equal(64, Unsafe.SizeOf<WrpStatus>());
        Assert.Equal(8, Offset<WrpState>(nameof(WrpState.DepthResource)));
        Assert.Equal(24, Offset<WrpState>(nameof(WrpState.SceneWidth)));
        Assert.Equal(40, Offset<WrpState>(nameof(WrpState.VisibleX)));
        Assert.Equal(56, Offset<WrpState>(nameof(WrpState.Sequence)));
        Assert.Equal(8, Offset<WrpStatus>(nameof(WrpStatus.Tick)));
        Assert.Equal(16, Offset<WrpStatus>(nameof(WrpStatus.Sequence)));
        Assert.Equal(24, Offset<WrpStatus>(nameof(WrpStatus.Width)));
        Assert.Equal(32, Offset<WrpStatus>(nameof(WrpStatus.PreviewX)));
    }

    [Fact]
    public void MissingModuleIsNotFound()
    {
        using var link = new ReShadeLink("wrp_missing.dll", () => 0);
        link.Update(new WrpState { Size = 64, Flags = WrpFlags.Preview });
        Assert.Equal(LinkState.NotFound, link.State);
        Assert.False(link.Connected);
    }

    [Fact]
    public void DescribeTexts()
    {
        static WrpStatus Flags(uint flags) => new() { Size = 64, Flags = flags };
        const uint Ready = WrpFlags.ShaderReady;
        Assert.Equal("ReShade add-on not loaded",
            ReShadeLink.Describe(LinkState.NotFound, default, DepthMode.WithHairStrands, false));
        Assert.Equal("The ReShade add-on is from another Instant Pose version. Update it in the setup.",
            ReShadeLink.Describe(LinkState.VersionMismatch, Flags(Ready), DepthMode.WithHairStrands, false));
        Assert.Equal("Add-on connected. Depth: pinned and rescaled.", ReShadeLink.Describe(LinkState.Connected,
            Flags(Ready | WrpFlags.DepthPinned | WrpFlags.DepthRescaled), DepthMode.WithHairStrands, false));
        Assert.Equal("Add-on connected. Depth: pinned.",
            ReShadeLink.Describe(LinkState.Connected, Flags(Ready | WrpFlags.DepthPinned), DepthMode.Solid, false));
        Assert.Equal("Add-on connected. Depth: waiting for ReShade.",
            ReShadeLink.Describe(LinkState.Connected, Flags(Ready), DepthMode.Solid, false));
        Assert.Equal("Add-on connected. Depth pin needs Generic Depth enabled.", ReShadeLink.Describe(LinkState.Connected,
            Flags(Ready | WrpFlags.GenericDepthMissing), DepthMode.WithHairStrands, false));
        Assert.Equal("Add-on connected. Depth pin needs ReShade 6.8.0.", ReShadeLink.Describe(LinkState.Connected,
            Flags(Ready | WrpFlags.PinUnsupported), DepthMode.WithHairStrands, false));
        Assert.Equal("Add-on connected. Depth: Generic Depth decides.", ReShadeLink.Describe(LinkState.Connected,
            Flags(Ready | WrpFlags.PinUnsupported | WrpFlags.GenericDepthMissing), DepthMode.Off, false));
        Assert.Equal("Add-on connected. Depth: pinned and rescaled. Using solid depth: hair-strand buffer not recognised.",
            ReShadeLink.Describe(LinkState.Connected, Flags(Ready | WrpFlags.DepthPinned | WrpFlags.DepthRescaled),
                DepthMode.WithHairStrands, true));
        Assert.Equal("Add-on connected. Depth: pinned. Preview shader not loaded.",
            ReShadeLink.Describe(LinkState.Connected, Flags(WrpFlags.DepthPinned), DepthMode.Solid, false));
        Assert.Equal("Add-on connected. Depth: pinned. Remove the old WindowResize+ shader.", ReShadeLink.Describe(
            LinkState.Connected, Flags(Ready | WrpFlags.DepthPinned | WrpFlags.OldShader), DepthMode.Solid, false));
    }

    [Fact]
    public unsafe void NativeConnectsAfterRetryDelayAndRoundTrips()
    {
        // The link without ReShade registration, built by scripts/build-reshade-addon.ps1.
        var path = Environment.GetEnvironmentVariable("WRP_LINK_TEST_DLL");
        if (string.IsNullOrEmpty(path))
            path = RepoFile("ReShadeAddon/build/wrp_link_test.dll");
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            Assert.Skip("Build ReShadeAddon with scripts/build-reshade-addon.ps1, or set WRP_LINK_TEST_DLL.");
        long now = 0;
        using var link = new ReShadeLink("wrp_link_test.dll", () => now);
        var state = new WrpState
        {
            Size = 64, Flags = WrpFlags.Preview | WrpFlags.Rotated | WrpFlags.Depth, DepthResource = 0x2098AF4E0E0,
            DepthWidth = 3441, DepthHeight = 1442, SceneWidth = 2290, SceneHeight = 959,
            RenderWidth = 3840, RenderHeight = 2160, VisibleX = 200.5f, VisibleY = 360.25f,
            VisibleWidth = 3439.75f, VisibleHeight = 1439.5f, Sequence = 0x0102030405060708,
        };
        link.Update(state);
        Assert.Equal(LinkState.NotFound, link.State);

        var module = NativeLibrary.Load(path!);
        now = 4999;
        link.Update(state);
        Assert.Equal(LinkState.NotFound, link.State); // retries are throttled
        now = 5000;
        link.Update(state);
        Assert.Equal(LinkState.Connected, link.State);

        var getState = (delegate* unmanaged<WrpState*, void>)NativeLibrary.GetExport(module, "WRP_Test_GetState");
        WrpState published = default;
        getState(&published);
        Assert.Equal(state.Size, published.Size);
        Assert.Equal(state.Flags, published.Flags);
        Assert.Equal(state.DepthResource, published.DepthResource);
        Assert.Equal(state.DepthWidth, published.DepthWidth);
        Assert.Equal(state.DepthHeight, published.DepthHeight);
        Assert.Equal(state.SceneWidth, published.SceneWidth);
        Assert.Equal(state.SceneHeight, published.SceneHeight);
        Assert.Equal(state.RenderWidth, published.RenderWidth);
        Assert.Equal(state.RenderHeight, published.RenderHeight);
        Assert.Equal(state.VisibleX, published.VisibleX);
        Assert.Equal(state.VisibleY, published.VisibleY);
        Assert.Equal(state.VisibleWidth, published.VisibleWidth);
        Assert.Equal(state.VisibleHeight, published.VisibleHeight);
        Assert.Equal(state.Sequence, published.Sequence);

        var setStatus = (delegate* unmanaged<WrpStatus*, void>)NativeLibrary.GetExport(module, "WRP_Test_SetStatus");
        var status = new WrpStatus
        {
            Size = 64, Flags = 0x1FF, Tick = 123456789, Sequence = 0x1122334455667788, Width = 3840, Height = 2160,
            PreviewX = 640.5f, PreviewY = 360.25f, PreviewWidth = 2559.5f, PreviewHeight = 1439.75f,
        };
        setStatus(&status);
        link.Update(state);
        var received = link.LastStatus;
        Assert.Equal(status.Size, received.Size);
        Assert.Equal(status.Flags, received.Flags);
        Assert.Equal(status.Tick, received.Tick);
        Assert.Equal(status.Sequence, received.Sequence);
        Assert.Equal(status.Width, received.Width);
        Assert.Equal(status.Height, received.Height);
        Assert.Equal(status.PreviewX, received.PreviewX);
        Assert.Equal(status.PreviewY, received.PreviewY);
        Assert.Equal(status.PreviewWidth, received.PreviewWidth);
        Assert.Equal(status.PreviewHeight, received.PreviewHeight);

        Assert.True(link.HdrAddonSupported);
        var hdrState = new WrpHdrState
        {
            Size = 64,
            Flags = WrpHdrFlags.Active,
            UiPaperWhiteNits = 185.5f,
            Sequence = 42,
        };
        link.UpdateHdr(hdrState);
        var getHdrState = (delegate* unmanaged<WrpHdrState*, void>)NativeLibrary.GetExport(module, "WRP_Test_GetHdrState");
        WrpHdrState publishedHdr = default;
        getHdrState(&publishedHdr);
        Assert.Equal(64u, publishedHdr.Size);
        Assert.Equal(WrpHdrFlags.Active, publishedHdr.Flags);
        Assert.True(MathF.Abs(publishedHdr.UiPaperWhiteNits - 185.5f) < 0.01f);
        Assert.Equal(42ul, publishedHdr.Sequence);

        var setHdrStatus = (delegate* unmanaged<WrpHdrStatus*, void>)NativeLibrary.GetExport(module, "WRP_Test_SetHdrStatus");
        var expectedHdr = new WrpHdrStatus
        {
            Size = 64,
            Flags = WrpHdrFlags.SwapchainScRgb | WrpHdrFlags.DisplayHdr | WrpHdrFlags.DecodeRan,
            Tick = 987654,
            DisplayMinNits = 0.0f,
            DisplayMaxNits = 410.0f,
            DisplayMaxFullFrameNits = 350.0f,
            ActiveUiPaperWhiteNits = 185.5f,
            Width = 3440,
            Height = 1440,
        };
        setHdrStatus(&expectedHdr);
        link.RefreshHdrStatus();
        var receivedHdr = link.LastHdrStatus;
        Assert.Equal(expectedHdr.Flags, receivedHdr.Flags);
        Assert.Equal(expectedHdr.Tick, receivedHdr.Tick);
        Assert.True(MathF.Abs(receivedHdr.DisplayMaxNits - 410.0f) < 0.01f);
        Assert.True(MathF.Abs(receivedHdr.DisplayMaxFullFrameNits - 350.0f) < 0.01f);
        Assert.True(MathF.Abs(receivedHdr.ActiveUiPaperWhiteNits - 185.5f) < 0.01f);
        Assert.Equal(3440u, receivedHdr.Width);
        Assert.Equal(1440u, receivedHdr.Height);

        link.Dispose();
        getState(&published);
        Assert.Equal(64u, published.Size);
        Assert.Equal(0u, published.Flags);
        getHdrState(&publishedHdr);
        Assert.Equal(64u, publishedHdr.Size);
        Assert.Equal(0u, publishedHdr.Flags);
    }

    /// <summary>A file under the repository root (the folder holding InstantPose.slnx, above the tests' output or the working folder), or null.</summary>
    private static string? RepoFile(string relative)
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "InstantPose.slnx")))
                    return Path.Combine(dir.FullName, relative);
        return null;
    }
}
