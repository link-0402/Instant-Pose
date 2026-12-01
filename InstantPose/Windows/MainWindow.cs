using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Camera;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The main Instant Pose window. For now a debug view of the posing core: GPose state, every hook and what its detour
/// saw, the tracked actors, the selected actor's skeletons and partials, and a camera check that marks its root bone on
/// the screen. It draws only the session's managed snapshots, apart from reading the camera.
/// </summary>
internal sealed class MainWindow : ToolWindow
{
    private static readonly string[] PartialIndexText = Enumerable.Range(0, 64).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    private int selectedIndex = -1;
    private string? physicsMessage;
    private (int Edits, int Actors, int Bones, long SkippedPartials, long SkippedActors, long Missing) shownWriter = (-1, 0, 0, 0, 0, 0);
    private string editCountText = string.Empty;
    private string writerText = string.Empty;
    private int shownActorCount = -1;
    private string actorCountText = string.Empty;

    public MainWindow()
        : base("Instant Pose###instantpose-main")
    {
        Size = new Vector2(520, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>The posing core, once it has started.</summary>
    public PoseSession? Session { get; set; }

    /// <summary>Why the posing core didn't start, if it didn't.</summary>
    public string? StartError { get; set; }

    protected override void DrawContent()
    {
        if (StartError != null)
        {
            Ui.Banner("start-error", Severity.Error, StartError);
            return;
        }
        var session = Session;
        if (session == null)
        {
            Ui.EmptyState(FontAwesomeIcon.Child, "Starting", "The posing core starts two frames after the plugin loads.");
            return;
        }
        DrawGPose(session);
        ImGui.Spacing();
        DrawHooks(session);
        ImGui.Spacing();
        DrawPosing(session);
        ImGui.Spacing();
        var actor = DrawActors(session);
        if (actor == null)
            return;
        ImGui.Spacing();
        DrawSkeleton(actor);
        ImGui.Spacing();
        DrawCamera(actor);
    }

    private static void DrawGPose(PoseSession session)
    {
        var p = Theme.Current.Palette;
        Ui.SectionHeader("GPose");
        var on = session.GPose.IsGPosing;
        Ui.StatusDot("GPose", on ? p.Success : p.Muted, on ? "on" : "off");
        Ui.LabeledValue("Last change", session.GPose.LastChange);
        Ui.LabeledValue("Tracked range", GPoseIndices.RangeText, "Brio tracks 201 to 439; Ktisis and the vault put the GPose copies at 201 to 242.");
        Ui.LabeledValue("Indices seen", session.Tracker.SeenIndicesText, "Every index that has held a tracked actor since the plugin loaded.");
    }

    private static void DrawHooks(PoseSession session)
    {
        var p = Theme.Current.Palette;
        Ui.SectionHeader("Hooks");
        foreach (var hook in session.Hooks)
        {
            var colour = hook.State switch
            {
                HookState.Installed => hook.TotalCalls > 0 ? p.Success : p.Info,
                HookState.Unavailable => p.Error,
                _ => p.Muted,
            };
            Ui.StatusDot(hook.Name, colour, hook.Summary, hook.Source);
        }
    }

    /// <summary>The physics freeze and the edit store with what the writer did last frame.</summary>
    private void DrawPosing(PoseSession session)
    {
        var p = Theme.Current.Palette;
        Ui.SectionHeader("Posing");
        var physics = session.Physics;
        var colour = physics.State switch
        {
            FreezeState.On => p.Accent,
            FreezeState.Off => p.Muted,
            FreezeState.FrozenByOther => p.Warning,
            _ => p.Error,
        };
        Ui.StatusDot("Physics freeze", colour, physics.Detail);
        ImGui.SameLine();
        if (physics.State == FreezeState.On)
        {
            if (ImGui.SmallButton("Unfreeze"))
                physicsMessage = physics.Disable("turned off in the window");
        }
        else if (physics.State == FreezeState.Off)
        {
            using (Ui.Disabled(!session.GPose.IsGPosing))
                if (ImGui.SmallButton("Freeze"))
                    physicsMessage = physics.Enable(session.GPose.IsGPosing);
        }
        if (physicsMessage != null)
            Ui.Hint(physicsMessage);

        var writer = session.Writer;
        var key = (session.Edits.Count, writer.LastFrameActors, writer.LastFrameBones, writer.SkippedPartials, writer.SkippedActors, writer.MissingBones);
        if (key != shownWriter)
        {
            shownWriter = key;
            editCountText = key.Item1 == 1 ? "1 bone edited" : $"{key.Item1} bones edited";
            writerText = $"last frame {key.Item2} actors, {key.Item3} bones; skipped {key.Item4} partials, {key.Item5} actors; {key.Item6} names not found";
        }
        Ui.LabeledValue("Edits", editCountText);
        Ui.LabeledValue("Writer", writerText);
        // Through the gesture API, so each actor's clear is an undo step.
        if (Ui.DangerButton("Clear all edits", session.Edits.Count > 0 && session.Gestures.Active == null))
            session.Gestures.ClearAll();
    }

    /// <summary>The actor table; returns the selected actor.</summary>
    private ActorPose? DrawActors(PoseSession session)
    {
        var actors = session.Tracker.Actors;
        if (actors.Count != shownActorCount)
        {
            shownActorCount = actors.Count;
            actorCountText = actors.Count == 1 ? "1 actor" : $"{actors.Count} actors";
        }
        Ui.SectionHeader("Actors", actorCountText);
        if (actors.Count == 0)
        {
            Ui.Hint(session.GPose.IsGPosing ? "No GPose actors found." : "Enter GPose to track actors.");
            return null;
        }

        ActorPose? selected = null;
        foreach (var actor in actors)
            if (actor.ObjectIndex == selectedIndex)
                selected = actor;
        selected ??= actors[0];

        if (ImGui.BeginTable("actors", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("Index");
            ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Kind");
            ImGui.TableSetupColumn("Address");
            ImGui.TableSetupColumn("From");
            ImGui.TableHeadersRow();
            foreach (var actor in actors)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (ImGui.Selectable(actor.IndexText, actor == selected, ImGuiSelectableFlags.SpanAllColumns))
                    selected = actor;
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(actor.Name);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(actor.Kind);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(actor.AddressText);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(actor.Source);
            }
            ImGui.EndTable();
        }
        selectedIndex = selected.ObjectIndex;
        return selected;
    }

    private static void DrawSkeleton(ActorPose actor)
    {
        var p = Theme.Current.Palette;
        Ui.SectionHeader("Skeletons", actor.Name);
        Flag("Tail", actor.Flags, SkeletonFlags.Tail, p);
        ImGui.SameLine();
        Flag("IVCS", actor.Flags, SkeletonFlags.Ivcs, p);
        ImGui.SameLine();
        Flag("DT face (j_f_bero_01)", actor.Flags, SkeletonFlags.DawntrailFaceBrio, p);
        ImGui.SameLine();
        Flag("DT face (j_f_face)", actor.Flags, SkeletonFlags.DawntrailFaceKtisis, p);

        foreach (var slot in actor.Slots)
        {
            if (slot.DrawObject == 0)
                continue;
            ImGui.Spacing();
            ImGui.TextUnformatted(slot.SlotText);
            ImGui.SameLine();
            Ui.Hint(slot.ModelType);
            ImGui.SameLine();
            Ui.Hint(slot.DrawObjectText);
            ImGui.SameLine();
            Ui.Hint(slot.RebuildsText);
            if (slot.Model.Partials.Count == 0)
            {
                Ui.Hint("No partial skeletons.");
                continue;
            }
            if (!ImGui.BeginTable(slot.SlotText, 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingFixedFit))
                continue;
            ImGui.TableSetupColumn("Partial");
            ImGui.TableSetupColumn("Bones");
            ImGui.TableSetupColumn("Resource id");
            ImGui.TableSetupColumn("Pose");
            ImGui.TableSetupColumn("File", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();
            foreach (var partial in slot.Model.Partials)
            {
                if (partial == null)
                    continue;
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(PartialIndexText[partial.Index]);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(partial.BoneCountText);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(partial.IdText);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(partial.PosePresent ? "yes" : "no");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(partial.FileName);
            }
            ImGui.EndTable();
        }
    }

    private static void Flag(string text, SkeletonFlags flags, SkeletonFlags flag, Palette p) =>
        Ui.Badge(text, (flags & flag) != 0 ? p.Accent : p.Hint);

    private static void DrawCamera(ActorPose actor)
    {
        var p = Theme.Current.Palette;
        Ui.SectionHeader("Camera check");
        var camera = GameCamera.Read();
        if (camera is not { } matrices)
        {
            Ui.Hint("No active camera.");
            return;
        }
        if (GameCamera.Position(matrices.View) is { } eye)
            Ui.LabeledValue("Camera at", $"{eye.X:F2}, {eye.Y:F2}, {eye.Z:F2}");
        if (!actor.RootValid)
        {
            Ui.Hint("The root bone can't be read this frame.");
            return;
        }
        var world = RootCheck.World(actor);
        Ui.LabeledValue("Root in world", $"{world.X:F2}, {world.Y:F2}, {world.Z:F2}");
        var viewport = ImGui.GetMainViewport();
        if (!RootCheck.Screen(actor, matrices.View, matrices.Projection, viewport.Pos, viewport.Size, out var screen))
        {
            Ui.Hint("The root is behind the camera.");
            return;
        }
        Ui.LabeledValue("Root on screen", $"{screen.X:F0}, {screen.Y:F0}", "A ring marks it on the game screen; it should sit at the actor's feet.");
        var scale = Theme.Current.Metrics.Scale;
        ImGui.GetForegroundDrawList().AddCircle(screen, 9 * scale, ImGui.GetColorU32(p.Accent), 0, 2 * scale);
    }
}
