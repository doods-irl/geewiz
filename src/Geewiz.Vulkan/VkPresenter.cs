using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using VkImage = Silk.NET.Vulkan.Image;
using VkBuffer = Silk.NET.Vulkan.Buffer;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Geewiz.Vulkan;

/// <summary>
/// What the editor's window shows, drawn by Vulkan: each frame a command buffer opens on the next image of the window's swapchain, in a pass cleared to the
/// editor's background, for the interface to draw into; closing it submits and presents. Offscreen (a hidden window: captures, benchmarks, tests) it draws into
/// an image of its own instead and presents nothing, so a compositor that never shows the window can't hold it up. <see cref="Frames"/> frames in flight (the scene renderer has its own two).
/// A frame can be read back (<see cref="End"/>) for <c>--capture</c>.
/// </summary>
public sealed unsafe class VkPresenter : IDisposable
{
    /// <summary>Frames of the window in flight: the interface keeps its per-frame memory for each.</summary>
    public const int Frames = 3;
    readonly VkGpu _gpu;
    readonly bool _offscreen, _vsync;
    readonly CommandBuffer[] _commands = new CommandBuffer[Frames];
    readonly Fence[] _fences = new Fence[Frames];
    readonly Semaphore[] _acquired = new Semaphore[Frames];
    Semaphore[] _presentable = [];
    SwapchainKHR _swapchain;
    VkImage[] _images = [];
    ImageView[] _views = [];
    Framebuffer[] _framebuffers = [];
    DeviceMemory _offscreenMemory;
    int _slot;
    uint _image;
    bool _open;

    public RenderPass Pass { get; private set; }
    public Format Format { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>The command buffer of the frame being drawn (valid between <see cref="Begin"/> and <see cref="End"/>).</summary>
    public CommandBuffer Commands => _commands[_slot];

    /// <summary>Which of the frames in flight this is (0 to <see cref="Frames"/> − 1): what the interface's per-frame memory is kept by.</summary>
    public int Slot => _slot;

    public VkPresenter(VkGpu gpu, int width, int height, bool vsync, bool offscreen)
    {
        (_gpu, _vsync, _offscreen) = (gpu, vsync, offscreen || gpu.Swapchains is null);
        var vk = gpu.Vk;
        for (var i = 0; i < Frames; i++)
        {
            var alloc = new CommandBufferAllocateInfo { SType = StructureType.CommandBufferAllocateInfo, CommandPool = gpu.Pool, Level = CommandBufferLevel.Primary, CommandBufferCount = 1 };
            CommandBuffer commands;
            VkGpu.Check(vk.AllocateCommandBuffers(gpu.Device, &alloc, &commands), "allocating the window's command buffer");
            _commands[i] = commands;
            var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };
            Fence fence;
            VkGpu.Check(vk.CreateFence(gpu.Device, &fenceInfo, null, &fence), "creating the window's fence");
            _fences[i] = fence;
            _acquired[i] = gpu.Semaphore();
        }
        Build(width, height);
    }

    SurfaceFormatKHR _surfaceFormat = new(Format.B8G8R8A8Unorm, ColorSpaceKHR.SpaceSrgbNonlinearKhr);

    /// <summary>
    /// The window's pixel format and colour space, as one of the pairs the surface reports (Vulkan takes them only together). The one in use is kept while the
    /// surface still offers it; otherwise plain 8-bit values shown as sRGB (the interface's colours are already as shown), then any 8-bit pair shown as sRGB,
    /// then any pair shown as sRGB, then the first offered. A lone UNDEFINED entry means the surface takes any format.
    /// </summary>
    public static SurfaceFormatKHR PickSurfaceFormat(IReadOnlyList<SurfaceFormatKHR> offered, SurfaceFormatKHR? current = null)
    {
        var srgb = ColorSpaceKHR.SpaceSrgbNonlinearKhr;
        var plain = new SurfaceFormatKHR(Format.B8G8R8A8Unorm, srgb);
        if (offered.Count == 0) return plain;
        if (offered.Count == 1 && offered[0].Format == Format.Undefined) return current ?? new SurfaceFormatKHR(Format.B8G8R8A8Unorm, offered[0].ColorSpace);
        bool Offered(SurfaceFormatKHR f) => offered.Any(o => o.Format == f.Format && o.ColorSpace == f.ColorSpace);
        if (current is { } kept && Offered(kept)) return kept;
        foreach (var wanted in new[] { plain, new SurfaceFormatKHR(Format.R8G8B8A8Unorm, srgb) })
            if (Offered(wanted)) return wanted;
        foreach (var o in offered) if (o.ColorSpace == srgb && o.Format is Format.B8G8R8A8Unorm or Format.R8G8B8A8Unorm or Format.A8B8G8R8UnormPack32) return o;
        foreach (var o in offered) if (o.ColorSpace == srgb) return o;
        return offered[0];
    }

    /// <summary>How the window's alpha meets what is behind it: opaque where the surface allows it, else the first it does (the picture's alpha is 1 anyway).</summary>
    public static CompositeAlphaFlagsKHR PickCompositeAlpha(CompositeAlphaFlagsKHR supported)
    {
        foreach (var mode in new[] { CompositeAlphaFlagsKHR.OpaqueBitKhr, CompositeAlphaFlagsKHR.PreMultipliedBitKhr, CompositeAlphaFlagsKHR.PostMultipliedBitKhr, CompositeAlphaFlagsKHR.InheritBitKhr })
            if ((supported & mode) != 0) return mode;
        return CompositeAlphaFlagsKHR.OpaqueBitKhr;
    }

    SurfaceFormatKHR ChooseFormat()
    {
        if (_offscreen) return new SurfaceFormatKHR(Format.B8G8R8A8Unorm, ColorSpaceKHR.SpaceSrgbNonlinearKhr);
        uint count = 0;
        _gpu._surfaceExtension!.GetPhysicalDeviceSurfaceFormats(_gpu.Physical, _gpu.Surface, &count, null);
        var formats = new SurfaceFormatKHR[count];
        fixed (SurfaceFormatKHR* f = formats) _gpu._surfaceExtension.GetPhysicalDeviceSurfaceFormats(_gpu.Physical, _gpu.Surface, &count, f);
        return PickSurfaceFormat(formats, Pass.Handle != 0 ? _surfaceFormat : null);
    }

    /// <summary>Counts each time <see cref="Pass"/> is made again (the surface stopped offering its format): whatever was built for the old pass is rebuilt.</summary>
    public int PassVersion { get; private set; }

    void Build(int width, int height)
    {
        var vk = _gpu.Vk;
        var chosen = ChooseFormat();
        (Width, Height) = (Math.Max(1, width), Math.Max(1, height));
        // The pass is made for one format: a different one needs a new pass (the old one is retired with the old pictures).
        if (Pass.Handle != 0 && chosen.Format != Format)
        {
            var old = Pass;
            _gpu.Retire(() => _gpu.Vk.DestroyRenderPass(_gpu.Device, old, null), PresentationLag);
            Pass = default;
            PassVersion++;
        }
        (_surfaceFormat, Format) = (chosen, chosen.Format);
        if (Pass.Handle == 0) Pass = MakePass();

        if (_offscreen)
        {
            var (image, memory, view) = _gpu.Image(Width, Height, Format, ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit, ImageAspectFlags.ColorBit);
            (_images, _views, _offscreenMemory) = ([image], [view], memory);
        }
        else
        {
            var surfaces = _gpu._surfaceExtension!;
            SurfaceCapabilitiesKHR caps;
            surfaces.GetPhysicalDeviceSurfaceCapabilities(_gpu.Physical, _gpu.Surface, &caps);
            if (caps.CurrentExtent.Width != uint.MaxValue) (Width, Height) = ((int)caps.CurrentExtent.Width, (int)caps.CurrentExtent.Height);
            (Width, Height) = (Math.Clamp(Width, (int)caps.MinImageExtent.Width, (int)Math.Max(caps.MaxImageExtent.Width, 1)),
                Math.Clamp(Height, (int)caps.MinImageExtent.Height, (int)Math.Max(caps.MaxImageExtent.Height, 1)));
            uint modes = 0;
            surfaces.GetPhysicalDeviceSurfacePresentModes(_gpu.Physical, _gpu.Surface, &modes, null);
            var available = new PresentModeKHR[modes];
            fixed (PresentModeKHR* m = available) surfaces.GetPhysicalDeviceSurfacePresentModes(_gpu.Physical, _gpu.Surface, &modes, m);
            // With vsync, every frame waits its turn; without (benchmarks), the newest frame replaces the one waiting.
            var mode = _vsync ? PresentModeKHR.FifoKhr
                : available.Contains(PresentModeKHR.MailboxKhr) ? PresentModeKHR.MailboxKhr
                : available.Contains(PresentModeKHR.ImmediateKhr) ? PresentModeKHR.ImmediateKhr : PresentModeKHR.FifoKhr;
            var images = caps.MinImageCount + 1;
            if (caps.MaxImageCount > 0) images = Math.Min(images, caps.MaxImageCount);
            var usage = ImageUsageFlags.ColorAttachmentBit | ((caps.SupportedUsageFlags & ImageUsageFlags.TransferSrcBit) != 0 ? ImageUsageFlags.TransferSrcBit : 0);
            var info = new SwapchainCreateInfoKHR
            {
                SType = StructureType.SwapchainCreateInfoKhr, Surface = _gpu.Surface, MinImageCount = images, ImageFormat = _surfaceFormat.Format, ImageColorSpace = _surfaceFormat.ColorSpace,
                ImageExtent = new Extent2D((uint)Width, (uint)Height), ImageArrayLayers = 1, ImageUsage = usage, ImageSharingMode = SharingMode.Exclusive,
                PreTransform = caps.CurrentTransform, CompositeAlpha = PickCompositeAlpha(caps.SupportedCompositeAlpha), PresentMode = mode, Clipped = true, OldSwapchain = _swapchain,
            };
            SwapchainKHR swapchain;
            VkGpu.Check(_gpu.Swapchains!.CreateSwapchain(_gpu.Device, &info, null, &swapchain), "creating the window's swapchain");
            if (_swapchain.Handle != 0)
            {
                // Retired, not destroyed: pictures from it may still be on their way to the screen.
                var old = _swapchain;
                _gpu.Retire(() => _gpu.Swapchains!.DestroySwapchain(_gpu.Device, old, null), PresentationLag);
            }
            _swapchain = swapchain;
            uint count = 0;
            _gpu.Swapchains.GetSwapchainImages(_gpu.Device, _swapchain, &count, null);
            _images = new VkImage[count];
            fixed (VkImage* i = _images) _gpu.Swapchains.GetSwapchainImages(_gpu.Device, _swapchain, &count, i);
            _views = _images.Select(image =>
            {
                var viewInfo = new ImageViewCreateInfo
                {
                    SType = StructureType.ImageViewCreateInfo, Image = image, ViewType = ImageViewType.Type2D, Format = Format,
                    SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                };
                ImageView view;
                VkGpu.Check(vk.CreateImageView(_gpu.Device, &viewInfo, null, &view), "creating a swapchain view");
                return view;
            }).ToArray();
            _presentable = _images.Select(_ => _gpu.Semaphore()).ToArray();
        }
        _framebuffers = _views.Select(view =>
        {
            var info = new FramebufferCreateInfo
            {
                SType = StructureType.FramebufferCreateInfo, RenderPass = Pass, AttachmentCount = 1, PAttachments = &view, Width = (uint)Width, Height = (uint)Height, Layers = 1,
            };
            Framebuffer framebuffer;
            VkGpu.Check(vk.CreateFramebuffer(_gpu.Device, &info, null, &framebuffer), "creating the window's framebuffer");
            return framebuffer;
        }).ToArray();
    }

    RenderPass MakePass()
    {
        var attachment = new AttachmentDescription
        {
            Format = Format, Samples = SampleCountFlags.Count1Bit, LoadOp = AttachmentLoadOp.Clear, StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare, StencilStoreOp = AttachmentStoreOp.DontCare, InitialLayout = ImageLayout.Undefined,
            FinalLayout = _offscreen ? ImageLayout.TransferSrcOptimal : ImageLayout.PresentSrcKhr,
        };
        var colorRef = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
        var subpass = new SubpassDescription { PipelineBindPoint = PipelineBindPoint.Graphics, ColorAttachmentCount = 1, PColorAttachments = &colorRef };
        // Waits for the image to be free (acquired), and for everything drawn before (the views' pictures the interface shows) to be readable.
        var dependency = new SubpassDependency
        {
            SrcSubpass = Vk.SubpassExternal, DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.AllCommandsBit, DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.FragmentShaderBit,
            SrcAccessMask = AccessFlags.MemoryWriteBit, DstAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderReadBit,
        };
        var info = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo, AttachmentCount = 1, PAttachments = &attachment, SubpassCount = 1, PSubpasses = &subpass, DependencyCount = 1, PDependencies = &dependency,
        };
        RenderPass pass;
        VkGpu.Check(_gpu.Vk.CreateRenderPass(_gpu.Device, &info, null, &pass), "creating the window's pass");
        return pass;
    }

    /// <summary>Makes the pictures again for a new size (the window was resized, or the swapchain went out of date).</summary>
    public void Resize(int width, int height)
    {
        // The old pictures go once nothing can be using them: the frames in flight finished, and a few more frames for what the presentation engine may
        // still be showing (no fence covers that). Nothing waits here.
        var (framebuffers, views, presentable, images, memory) = (_framebuffers, _views, _presentable, _images, _offscreenMemory);
        (_framebuffers, _views, _presentable, _images, _offscreenMemory) = ([], [], [], [], default);
        var offscreen = _offscreen;
        _gpu.Retire(() =>
        {
            var vk = _gpu.Vk;
            foreach (var f in framebuffers) vk.DestroyFramebuffer(_gpu.Device, f, null);
            foreach (var v in views) vk.DestroyImageView(_gpu.Device, v, null);
            foreach (var semaphore in presentable) vk.DestroySemaphore(_gpu.Device, semaphore, null);
            if (!offscreen) return;
            foreach (var i in images) _gpu.FreeImage(i);
        }, PresentationLag);
        Build(width, height);
    }

    /// <summary>Submissions to wait, beyond the frames in flight, before destroying what was presented: the presentation engine holds a few pictures.</summary>
    const int PresentationLag = Frames + 2;

    void DestroyPictures(bool keepSwapchain)
    {
        var vk = _gpu.Vk;
        foreach (var f in _framebuffers) vk.DestroyFramebuffer(_gpu.Device, f, null);
        foreach (var v in _views) vk.DestroyImageView(_gpu.Device, v, null);
        foreach (var s in _presentable) vk.DestroySemaphore(_gpu.Device, s, null);
        if (_offscreen)
        {
            foreach (var i in _images) _gpu.FreeImage(i);
            _offscreenMemory = default;
        }
        else if (!keepSwapchain && _swapchain.Handle != 0)
        {
            _gpu.Swapchains!.DestroySwapchain(_gpu.Device, _swapchain, null);
            _swapchain = default;
        }
        (_framebuffers, _views, _presentable, _images) = ([], [], [], []);
    }

    /// <summary>
    /// Opens the next frame: waits for its slot, takes the next picture to draw, and begins the pass (cleared to <paramref name="clear"/>). False when there
    /// is nothing to draw on this time (the window is minimised, or its pictures had to be made again): skip the frame.
    /// </summary>
    public bool Begin(int width, int height, System.Numerics.Vector4 clear)
    {
        var vk = _gpu.Vk;
        if (width <= 0 || height <= 0) return false;
        if (width != Width || height != Height) Resize(width, height);
        _slot = (_slot + 1) % Frames;
        var fence = _fences[_slot];
        vk.WaitForFences(_gpu.Device, 1, &fence, true, ulong.MaxValue);
        _gpu.Collect();
        if (!_offscreen)
        {
            uint image;
            var result = _gpu.Swapchains!.AcquireNextImage(_gpu.Device, _swapchain, ulong.MaxValue, _acquired[_slot], default, &image);
            if (result is Result.ErrorOutOfDateKhr)
            {
                Resize(width, height);
                return false;
            }
            if (result is not (Result.Success or Result.SuboptimalKhr)) VkGpu.Check(result, "taking the window's next picture");
            _image = image;
        }
        else _image = 0;
        vk.ResetFences(_gpu.Device, 1, &fence);
        var commands = _commands[_slot];
        vk.ResetCommandBuffer(commands, 0);
        var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
        vk.BeginCommandBuffer(commands, &begin);
        var clearValue = new ClearValue(new ClearColorValue(clear.X, clear.Y, clear.Z, clear.W));
        var area = new Rect2D(new Offset2D(0, 0), new Extent2D((uint)Width, (uint)Height));
        var passBegin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo, RenderPass = Pass, Framebuffer = _framebuffers[_image], RenderArea = area, ClearValueCount = 1, PClearValues = &clearValue,
        };
        vk.CmdBeginRenderPass(commands, &passBegin, SubpassContents.Inline);
        var viewport = new Viewport(0, 0, Width, Height, 0, 1);
        vk.CmdSetViewport(commands, 0, 1, &viewport);
        vk.CmdSetScissor(commands, 0, 1, &area);
        _open = true;
        return true;
    }

    /// <summary>
    /// Closes the frame: ends the pass, submits, and presents it. With <paramref name="capture"/>, waits for it and returns its pixels: RGBA, 8 bits each,
    /// top row first (else null).
    /// </summary>
    public byte[]? End(bool capture = false)
    {
        if (!_open) return null;
        _open = false;
        var vk = _gpu.Vk;
        var commands = _commands[_slot];
        vk.CmdEndRenderPass(commands);
        (VkBuffer Buffer, DeviceMemory Memory)? readback = null;
        var picture = _images[_image];
        if (capture)
        {
            var size = (ulong)(Width * Height * 4);
            readback = _gpu.HostBuffer(size, BufferUsageFlags.TransferDstBit);
            var from = _offscreen ? ImageLayout.TransferSrcOptimal : ImageLayout.PresentSrcKhr;
            Transition(commands, picture, from, ImageLayout.TransferSrcOptimal);
            var region = new BufferImageCopy { ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1), ImageExtent = new Extent3D((uint)Width, (uint)Height, 1) };
            vk.CmdCopyImageToBuffer(commands, picture, ImageLayout.TransferSrcOptimal, readback.Value.Buffer, 1, &region);
            Transition(commands, picture, ImageLayout.TransferSrcOptimal, from);
        }
        vk.EndCommandBuffer(commands);
        var stage = PipelineStageFlags.ColorAttachmentOutputBit;
        var acquired = _acquired[_slot];
        var submit = new SubmitInfo { SType = StructureType.SubmitInfo, CommandBufferCount = 1, PCommandBuffers = &commands };
        Semaphore presentable = default;
        if (!_offscreen)
        {
            presentable = _presentable[_image];
            submit.WaitSemaphoreCount = 1;
            submit.PWaitSemaphores = &acquired;
            submit.PWaitDstStageMask = &stage;
            submit.SignalSemaphoreCount = 1;
            submit.PSignalSemaphores = &presentable;
        }
        VkGpu.Check(_gpu.Submit(&submit, _fences[_slot]), "submitting the window's frame");
        if (!_offscreen)
        {
            var swapchain = _swapchain;
            var image = _image;
            var present = new PresentInfoKHR
            {
                SType = StructureType.PresentInfoKhr, WaitSemaphoreCount = 1, PWaitSemaphores = &presentable, SwapchainCount = 1, PSwapchains = &swapchain, PImageIndices = &image,
            };
            var result = _gpu.Swapchains!.QueuePresent(_gpu.Queue, &present);
            if (result is Result.ErrorOutOfDateKhr or Result.SuboptimalKhr) Resize(Width, Height);
            else if (result != Result.Success) VkGpu.Check(result, "presenting");
        }
        if (readback is not { } r) return null;
        _gpu.WaitQueue();
        var pixels = new byte[Width * Height * 4];
        new Span<byte>((void*)_gpu.Map(r.Buffer), pixels.Length).CopyTo(pixels);
        _gpu.Free(r.Buffer, r.Memory);
        if (Format is Format.B8G8R8A8Unorm or Format.B8G8R8A8Srgb)
            for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        return pixels;
    }

    void Transition(CommandBuffer commands, VkImage image, ImageLayout from, ImageLayout to)
    {
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier, OldLayout = from, NewLayout = to, SrcAccessMask = AccessFlags.MemoryWriteBit | AccessFlags.MemoryReadBit,
            DstAccessMask = AccessFlags.MemoryWriteBit | AccessFlags.MemoryReadBit, Image = image, SrcQueueFamilyIndex = Vk.QueueFamilyIgnored, DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
        };
        _gpu.Vk.CmdPipelineBarrier(commands, PipelineStageFlags.AllCommandsBit, PipelineStageFlags.AllCommandsBit, 0, 0, null, 0, null, 1, &barrier);
    }

    public void Dispose()
    {
        var vk = _gpu.Vk;
        if (_gpu.Device.Handle == 0) return;
        vk.DeviceWaitIdle(_gpu.Device);
        DestroyPictures(keepSwapchain: false);
        foreach (var f in _fences) vk.DestroyFence(_gpu.Device, f, null);
        foreach (var s in _acquired) vk.DestroySemaphore(_gpu.Device, s, null);
        fixed (CommandBuffer* c = _commands) vk.FreeCommandBuffers(_gpu.Device, _gpu.Pool, Frames, c);
        if (Pass.Handle != 0) vk.DestroyRenderPass(_gpu.Device, Pass, null);
    }
}
