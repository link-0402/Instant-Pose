using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>A reference image's picture: a texture Dalamud made for us, freed with it.</summary>
internal sealed class DalamudReferenceTexture(IDalamudTextureWrap wrap) : IReferenceTexture
{
    public IDalamudTextureWrap Wrap { get; } = wrap;

    public int Width => Wrap.Width;

    public int Height => Wrap.Height;

    public void Dispose() => Wrap.Dispose();
}

/// <summary>
/// The pictures through Dalamud's texture provider, as Brio's <c>Capabilities/ReferenceImage/ReferenceImageCapability.cs</c> (GPL-3.0) loads
/// them: the file's bytes read off the framework thread, then <c>CreateFromImageAsync</c>, whose error is the reason shown. The formats are the
/// provider's image decoders' extensions and .tex, which it reads too.
/// </summary>
internal sealed class DalamudReferenceTextures : IReferenceTextureSource
{
    private readonly ITextureProvider textures;

    public DalamudReferenceTextures(ITextureProvider textures, IPluginLog log)
    {
        this.textures = textures;
        var extensions = new HashSet<string>(StringComparer.Ordinal) { ".tex" };
        try
        {
            foreach (var codec in textures.GetSupportedImageDecoderInfos())
                foreach (var extension in codec.Extensions)
                    if (extension.Trim() is { Length: > 0 } trimmed)
                        extensions.Add((trimmed.StartsWith('.') ? trimmed : $".{trimmed}").ToLowerInvariant());
        }
        catch (Exception error)
        {
            log.Warning(error, "The texture provider's image decoders couldn't be read; reference images take .png and .jpg.");
            extensions.UnionWith([".png", ".jpg", ".jpeg"]);
        }
        Extensions = extensions;
    }

    public IReadOnlyCollection<string> Extensions { get; }

    public long? Length(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? file.Length : null;
    }

    public Task<IReferenceTexture> Load(string path, CancellationToken stop) =>
        Task.Run(async () =>
        {
            var bytes = await File.ReadAllBytesAsync(path, stop);
            if (ImageHeader.TooLarge(bytes))
                throw new InvalidDataException($"the image is over the limit of {ImageHeader.MaximumSide} pixels a side.");
            var wrap = await textures.CreateFromImageAsync(bytes, $"InstantPose reference {Path.GetFileName(path)}", stop);
            return (IReferenceTexture)new DalamudReferenceTexture(wrap);
        }, stop);
}

/// <summary>
/// The reference images' windows and the section that opens them (in the main window's header popup) (p7-map row P7.10), after Brio's
/// <c>Services/ReferenceImageService.cs</c> (<c>DrawEntityWindow</c>, <c>DrawOverlayToolbar</c>, <c>DrawZoomedImage</c>, GPL-3.0): a window
/// per image with no title bar, see-through until the mouse is over it, which then shows the toolbar (close, lock, the name, opacity, zoom,
/// turn and a reset, then Instant Pose's box around one person and pose from this picture); a drag moves the window (or draws the box, while
/// that is on), a right drag pans the picture, the wheel zooms. Here a locked window lets every click through
/// (Brio's only stops it moving), so it is unlocked from the section, which lists the images with their lock and close. The view maths and the
/// lifetime are <see cref="ReferenceView"/> and <see cref="ReferenceImages"/>; nothing is saved.
/// </summary>
internal sealed class ReferenceImageWindows(ReferenceImages images) : IDisposable
{
    private const ImGuiWindowFlags Base = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
                                          ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove |
                                          ImGuiWindowFlags.NoFocusOnAppearing;

    public ReferenceImages Images => images;

    /// <summary>Pose from picture, whose button the toolbar shows; null without it.</summary>
    public ImagePose.ImagePoseService? ImagePose { get; set; }

    /// <summary>Takes finished loads, every framework tick.</summary>
    public void Tick(IFramework _) => images.Poll();

    /// <summary>Every open image's window.</summary>
    public void Draw()
    {
        // A copy: a window's close removes its image.
        var order = 0;
        foreach (var image in images.Images.ToArray())
            DrawImage(image, order++);
    }

    /// <summary>The header popup's section: open, close all, the last problem, and each image with its lock toggle and close.</summary>
    public void DrawSection(FileDialogManager dialogs)
    {
        var open = images.Images;
        Ui.SectionHeader("Reference images", open.Count == 0 ? "None open" : $"{open.Count} open");
        if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, "Open", open.Count < ReferenceImages.MaxOpen
                    ? $"Show images over the game, each in its own window. Up to {ReferenceImages.MaxBytes / (1024 * 1024)} MB each."
                    : $"{ReferenceImages.MaxOpen} images are open, the most at once. Close one first.",
                enabled: open.Count < ReferenceImages.MaxOpen))
            dialogs.OpenFileDialog("Open reference images", images.Filter, (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    images.OpenAll(paths);
            }, ReferenceImages.MaxOpen - open.Count, null, false);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Times, "Close all", enabled: open.Count > 0))
            images.CloseAll();
        Ui.HelpTip("Drag to move, right-drag to pan, scroll to zoom. Hover an image for its toolbar.\nImages close when you leave GPose and aren't saved.");
        if (images.Problem != null)
            Ui.Banner("reference-problem", Severity.Warning, images.Problem);
        if (open.Count == 0)
            Ui.Hint("No reference images open.");
        foreach (var image in open.ToArray())
        {
            ImGui.PushID($"reference-{image.Id}");
            var locked = image.Locked;
            if (UiHelpers.IconToggle("lock", FontAwesomeIcon.Lock, ref locked,
                    image.Locked ? "Clicks pass through to the game. Unlock to move or resize it." : "Lock the image so clicks pass through to the game."))
                image.Locked = locked;
            ImGui.SameLine();
            if (Ui.IconButton("close", FontAwesomeIcon.Times, "Close this image."))
                images.Close(image.Id);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(image.Texture is { } texture ? $"{image.Name} ({texture.Width} x {texture.Height})" : $"{image.Name} (loading…)");
            Ui.Tooltip(image.Path);
            ImGui.PopID();
        }
    }

    private void DrawImage(ReferenceImage image, int order)
    {
        var scale = Theme.Current.Metrics.Scale;
        var flags = Base;
        if (image.Locked)
            flags |= ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoResize;
        if (!image.Placed)
        {
            // Placed once, near the screen's centre, each a step down and right of the one before.
            var viewport = ImGui.GetMainViewport();
            ImGui.SetNextWindowPos(viewport.Pos + viewport.Size * 0.5f + new Vector2(24 * (order % 8) * scale), ImGuiCond.Always, new Vector2(0.5f));
            ImGui.SetNextWindowSize(new Vector2(480, 360) * scale, ImGuiCond.Always);
            image.Placed = true;
        }
        ImGui.SetNextWindowSizeConstraints(new Vector2(100 * scale), new Vector2(float.MaxValue));
        var chrome = !image.Locked && (image.Hovered || image.Drag != ReferenceDrag.None || image.Loading);
        ImGui.SetNextWindowBgAlpha(chrome ? 0.7f : 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        var visible = ImGui.Begin($"{image.Name}###instantpose-reference-{image.Id}", flags);
        ImGui.PopStyleVar(2);
        if (visible)
            DrawContent(image, chrome);
        else
        {
            image.Hovered = false;
            image.Drag = ReferenceDrag.None;
        }
        ImGui.End();
    }

    private void DrawContent(ReferenceImage image, bool chrome)
    {
        var hovered = !image.Locked && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        var origin = ImGui.GetCursorScreenPos();
        var start = ImGui.GetCursorPos();
        var available = ImGui.GetContentRegionAvail();
        Mouse(image, hovered, origin, available);
        if (image.Texture is DalamudReferenceTexture { Wrap: var wrap } texture)
        {
            var size = new Vector2(texture.Width, texture.Height);
            image.Pan = ReferenceView.ClampPan(image.Pan, available, ReferenceView.FitSize(size, available, image.Zoom));
            if (ReferenceView.Corners(size, available, image.Zoom, image.Pan, image.Rotation) is { } corners)
                ImGui.GetWindowDrawList().AddImageQuad(wrap.Handle, origin + corners[0], origin + corners[1], origin + corners[2], origin + corners[3],
                    new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1), ImGui.GetColorU32(new Vector4(1, 1, 1, image.Opacity)));
            if ((chrome || image.Marking) && image.Area is { } area &&
                ReferenceView.AreaBox(size, available, image.Zoom, image.Pan, image.Rotation, area) is var (min, max))
            {
                // Dark under the accent, so it shows on any picture.
                var scale = Theme.Current.Metrics.Scale;
                var draw = ImGui.GetWindowDrawList();
                draw.AddRect(origin + min, origin + max, 0xAA000000, 0, ImDrawFlags.None, 4 * scale);
                draw.AddRect(origin + min, origin + max, ImGui.GetColorU32(Theme.Current.Palette.Accent), 0, ImDrawFlags.None, 2 * scale);
            }
        }
        ImGui.Dummy(available);
        // Out of the way while a box is drawn, which may reach the picture's top.
        if (chrome && image.Drag != ReferenceDrag.Mark)
        {
            ImGui.SetCursorPos(start);
            if (image.Loading)
            {
                ImGui.SetCursorPos(start + new Vector2(8 * Theme.Current.Metrics.Scale));
                Ui.Hint($"Loading {image.Name}…");
            }
            else
                DrawToolbar(image);
        }
        image.Hovered = hovered;
    }

    /// <summary>
    /// Brio's mouse: the wheel zooms, a drag moves the window, a right drag pans; held until the button is let go. While the box is being
    /// marked, a drag draws it instead, and letting go ends the marking (a click doesn't: it draws nothing). None while locked.
    /// </summary>
    private static void Mouse(ReferenceImage image, bool hovered, Vector2 origin, Vector2 available)
    {
        if (image.Locked)
        {
            image.Drag = ReferenceDrag.None;
            image.Marking = false;
            return;
        }
        var io = ImGui.GetIO();
        if (hovered && io.MouseWheel != 0 && image.Drag != ReferenceDrag.Mark)
            image.Zoom = ReferenceView.ZoomByWheel(image.Zoom, io.MouseWheel);
        if (image.Drag == ReferenceDrag.None && hovered && !ImGui.IsAnyItemHovered() && !ImGui.IsAnyItemActive())
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                image.Drag = image.Marking ? ReferenceDrag.Mark : ReferenceDrag.Move;
                image.MarkFrom = io.MousePos - origin;
            }
            else if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                image.Drag = ReferenceDrag.Pan;
            else if (image.Marking)
                ImGui.SetTooltip("Drag a box around the person.");
        }
        switch (image.Drag)
        {
            case ReferenceDrag.Mark when image.Texture is { } texture:
                var area = ReferenceView.Area(new Vector2(texture.Width, texture.Height), available, image.Zoom, image.Pan, image.Rotation,
                    image.MarkFrom, io.MousePos - origin);
                image.Area = area ?? image.Area;
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    break;
                image.Drag = ReferenceDrag.None;
                image.Marking = area == null;
                break;
            case ReferenceDrag.Move when ImGui.IsMouseDown(ImGuiMouseButton.Left):
                ImGui.SetWindowPos(ImGui.GetWindowPos() + io.MouseDelta);
                break;
            case ReferenceDrag.Pan when ImGui.IsMouseDown(ImGuiMouseButton.Right):
                image.Pan += io.MouseDelta;
                break;
            default:
                image.Drag = ReferenceDrag.None;
                break;
        }
    }

    /// <summary>
    /// Brio's toolbar over the picture's top: close, lock, opacity, zoom, rotation, a reset of the view, the box around one person and pose from
    /// picture, then the name last, so a long name or a narrow window cuts the name rather than the controls; the sliders narrow first.
    /// </summary>
    private void DrawToolbar(ReferenceImage image)
    {
        var scale = Theme.Current.Metrics.Scale;
        var style = ImGui.GetStyle();
        var top = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight() + style.ItemSpacing.Y * 2;
        var room = ImGui.GetContentRegionAvail().X;
        ImGui.GetWindowDrawList().AddRectFilled(top, top + new Vector2(room, height), 0xAA000000, 8 * scale);
        ImGui.SetCursorPos(ImGui.GetCursorPos() + new Vector2(8 * scale, style.ItemSpacing.Y));
        if (Ui.IconButton("reference-close", FontAwesomeIcon.Times, "Close this image."))
        {
            images.Close(image.Id);
            return;
        }
        ImGui.SameLine();
        // The toolbar shows only while unlocked, so this toggle is always off here; the Reference images popup unlocks.
        var locked = image.Locked;
        if (UiHelpers.IconToggle("reference-lock", FontAwesomeIcon.Lock, ref locked,
                "Lock the image so clicks pass through. Unlock it from the Reference images button."))
            image.Locked = locked;
        // What the buttons (each a frame's height square) and the gaps leave the three sliders.
        var buttons = ImagePose != null ? 6 : 3;
        var width = Math.Clamp((room - 16 * scale - buttons * ImGui.GetFrameHeight() - (buttons + 2) * style.ItemSpacing.X) / 3, 40 * scale, 90 * scale);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        var opacity = image.Opacity * 100f;
        if (ImGui.SliderFloat("##reference-opacity", ref opacity, ReferenceView.MinOpacity * 100f, ReferenceView.MaxOpacity * 100f, "%.0f%%", ImGuiSliderFlags.AlwaysClamp))
            image.Opacity = opacity / 100f;
        Ui.Tooltip("Opacity");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        var zoom = image.Zoom;
        if (ImGui.SliderFloat("##reference-zoom", ref zoom, ReferenceView.MinZoom, ReferenceView.MaxZoom, "%.1fx", ImGuiSliderFlags.AlwaysClamp))
            image.Zoom = zoom;
        Ui.Tooltip("Zoom (mouse wheel)");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width);
        var rotation = image.Rotation;
        // To 359: 360 wraps to 0, which would throw the thumb back to the left end.
        if (ImGui.SliderFloat("##reference-rotation", ref rotation, 0f, 359f, "%.0f°", ImGuiSliderFlags.AlwaysClamp))
            image.Rotation = rotation;
        Ui.Tooltip("Rotation, clockwise");
        ImGui.SameLine();
        if (Ui.IconButton("reference-reset", FontAwesomeIcon.UndoAlt, "Reset zoom, pan and rotation."))
        {
            image.Zoom = 1f;
            image.Pan = Vector2.Zero;
            image.Rotation = 0f;
        }
        if (ImagePose != null)
        {
            ImGui.SameLine();
            var marking = image.Marking;
            if (UiHelpers.IconToggle("reference-box", FontAwesomeIcon.CropAlt, ref marking, image.Marking
                    ? "Drag a box around the person. Click here to stop."
                    : "Pose from one person only: drag a box around them. For pictures with several people."))
                image.Marking = marking;
            ImGui.SameLine();
            if (Ui.IconButton("reference-box-clear", FontAwesomeIcon.Expand, "Remove the box and use the whole picture.", image.Area != null))
                image.Area = null;
            ImGui.SameLine();
            ImagePoseUi.DrawToolbarButton(ImagePose, image);
        }
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(image.Name);
        Ui.Tooltip(image.Path);
    }

    /// <summary>The unload: every picture freed.</summary>
    public void Dispose() => images.Dispose();
}
