using InstantPose.Resize;

namespace InstantPose.Tests.Resize;

public class DepthTargetTests
{
    private static readonly DepthTextureInfo Solid = new(0x100, 3440, 1440, 44);
    private static readonly DepthTextureInfo Transparent = new(0x200, 3440, 1440, 44);

    private static DepthSelection? Select(DepthMode mode, DepthTextureInfo solid, DepthTextureInfo transparent)
        => DepthTargetSelector.Select(mode, solid, transparent, 2290, 959);

    [Fact]
    public void OffSelectsNothing() => Assert.Null(Select(DepthMode.Off, Solid, Transparent));

    [Fact]
    public void SolidUsesDepthStencil()
    {
        var selection = Select(DepthMode.Solid, Solid, Transparent)!.Value;
        Assert.Equal(0x100ul, selection.Resource);
        Assert.False(selection.FellBack);
    }

    [Fact]
    public void HairStrandsUseTheTransparentPassBuffer()
    {
        var selection = Select(DepthMode.WithHairStrands, Solid, Transparent)!.Value;
        Assert.Equal(new DepthSelection(0x200, 3440, 1440, 2290, 959, false), selection);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("same")]
    [InlineData("width")]
    [InlineData("height")]
    [InlineData("format")]
    public void UnrecognisedHairStrandBufferFallsBackToSolid(string change)
    {
        var transparent = change switch
        {
            "null" => default,
            "same" => Transparent with { Resource = Solid.Resource },
            "width" => Transparent with { Width = 3439 },
            "height" => Transparent with { Height = 1441 },
            _ => Transparent with { Format = 45 },
        };
        var selection = Select(DepthMode.WithHairStrands, Solid, transparent)!.Value;
        Assert.Equal(new DepthSelection(0x100, 3440, 1440, 2290, 959, true), selection);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void MissingSolidBufferSelectsNothing(int mode)
        => Assert.Null(Select((DepthMode)mode, Solid with { Resource = 0 }, Transparent));

    [Fact]
    public void SceneSizePassesThrough()
    {
        var selection = DepthTargetSelector.Select(DepthMode.Solid, Solid, Transparent, 2290, 959)!.Value;
        Assert.Equal(2290u, selection.SceneWidth);
        Assert.Equal(959u, selection.SceneHeight);
        Assert.Equal(3440u, selection.Width);
        Assert.Equal(1440u, selection.Height);
    }
}
