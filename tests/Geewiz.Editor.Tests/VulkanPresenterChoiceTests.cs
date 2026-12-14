using Geewiz.Vulkan;
using Silk.NET.Vulkan;

namespace Geewiz.Editor.Tests;

/// <summary>
/// The window's swapchain settings, chosen from what a surface reports (made-up reports here, so uncommon ones are covered without the hardware): the format and
/// colour space always as one of the pairs offered, the one in use kept while it is offered, and a composite alpha the surface supports.
/// </summary>
public class VulkanPresenterChoiceTests
{
    static SurfaceFormatKHR Pair(Format format, ColorSpaceKHR space = ColorSpaceKHR.SpaceSrgbNonlinearKhr) => new(format, space);

    static bool Offered(SurfaceFormatKHR[] offered, SurfaceFormatKHR chosen) => offered.Any(o => o.Format == chosen.Format && o.ColorSpace == chosen.ColorSpace);

    [Fact]
    public void PlainEightBit_ShownAsSrgb_IsPreferred()
    {
        var offered = new[] { Pair(Format.B8G8R8A8Srgb), Pair(Format.R8G8B8A8Unorm), Pair(Format.B8G8R8A8Unorm) };
        Assert.Equal(Format.B8G8R8A8Unorm, VkPresenter.PickSurfaceFormat(offered).Format);
    }

    [Fact]
    public void AFormatOfferedOnlyWithAnotherColourSpace_IsNotPairedWithSrgb()
    {
        // B8G8R8A8 only in an HDR space, a 10-bit format shown as sRGB: the pair taken must be one the surface offered.
        var offered = new[] { Pair(Format.B8G8R8A8Unorm, ColorSpaceKHR.SpaceExtendedSrgbLinearExt), Pair(Format.A2B10G10R10UnormPack32) };
        var chosen = VkPresenter.PickSurfaceFormat(offered);
        Assert.True(Offered(offered, chosen));
        Assert.Equal(ColorSpaceKHR.SpaceSrgbNonlinearKhr, chosen.ColorSpace);
    }

    [Fact]
    public void WithNothingShownAsSrgb_TheFirstPairOfferedIsTakenWhole()
    {
        var offered = new[] { Pair(Format.R16G16B16A16Sfloat, ColorSpaceKHR.SpaceExtendedSrgbLinearExt), Pair(Format.A2B10G10R10UnormPack32, ColorSpaceKHR.SpaceHdr10ST2084Ext) };
        Assert.Equal(offered[0], VkPresenter.PickSurfaceFormat(offered));
    }

    [Fact]
    public void ThePairInUse_IsKeptWhileOffered_AndReplacedWhenNot()
    {
        var current = Pair(Format.R8G8B8A8Unorm);
        Assert.Equal(current, VkPresenter.PickSurfaceFormat([Pair(Format.B8G8R8A8Unorm), current], current));
        Assert.Equal(Format.B8G8R8A8Unorm, VkPresenter.PickSurfaceFormat([Pair(Format.B8G8R8A8Unorm)], current).Format);
    }

    [Fact]
    public void ASurfaceThatTakesAnyFormat_GetsPlainEightBit()
    {
        var chosen = VkPresenter.PickSurfaceFormat([Pair(Format.Undefined)]);
        Assert.Equal(Pair(Format.B8G8R8A8Unorm), chosen);
    }

    [Theory]
    [InlineData(CompositeAlphaFlagsKHR.OpaqueBitKhr | CompositeAlphaFlagsKHR.PreMultipliedBitKhr, CompositeAlphaFlagsKHR.OpaqueBitKhr)]
    [InlineData(CompositeAlphaFlagsKHR.PreMultipliedBitKhr | CompositeAlphaFlagsKHR.InheritBitKhr, CompositeAlphaFlagsKHR.PreMultipliedBitKhr)]
    [InlineData(CompositeAlphaFlagsKHR.PostMultipliedBitKhr, CompositeAlphaFlagsKHR.PostMultipliedBitKhr)]
    [InlineData(CompositeAlphaFlagsKHR.InheritBitKhr, CompositeAlphaFlagsKHR.InheritBitKhr)]
    public void TheCompositeAlpha_IsOneTheSurfaceSupports(CompositeAlphaFlagsKHR supported, CompositeAlphaFlagsKHR expected) =>
        Assert.Equal(expected, VkPresenter.PickCompositeAlpha(supported));
}
