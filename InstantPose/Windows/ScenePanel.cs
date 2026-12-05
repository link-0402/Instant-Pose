using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Scene tab (p8-map row P8.4, decision 5): one tree of your GPose character, Instant Pose's spawns, props, lights and cameras, with
/// folders (<see cref="SceneTree"/>), a second view over the lists the Actors, Props, Lights and Camera tabs own, after Brio's and Ktisis's
/// scene trees (GPL-3.0, design only). New folder, a folder's rename, its hide (carried down to all it holds, and to what goes in later), and
/// its delete after a choice: what it holds back to the top level, or deleted where Instant Pose made it (your GPose character and the default
/// camera go to the top level). Items and folders are dragged onto a folder to go in it, onto an item to go before it, or onto Top level; a
/// folder dropped inside itself is refused. A click picks the part in its own tab: an actor as the actor list's click does (the one to pose,
/// which the GPose target may follow), a prop or a light as their tabs' picks; a camera opens the Camera tab, as making it current would switch
/// the game camera. The row's eye and trash are the parts' own hide and delete (<see cref="SceneTreeActions"/>). Folders last for the GPose
/// session and are kept in scenes. No game write but those hides and deletes. Framework thread only.
/// </summary>
internal sealed class ScenePanel(PoseSession session, ActorRoster roster, PoseEditor editor)
{
    private const string Payload = "instantpose-scene-node";
    private const string RenamePopup = "scene-rename-folder";
    private const string DeletePopup = "scene-delete-folder";

    // The node being dragged; the folder a popup is for, the name being typed, and a popup to open after the tree; the last action's problem.
    private SceneNode? dragging;
    private Guid? popupFor;
    private string renameText = string.Empty;
    private string? opening;
    private string? problem;

    /// <summary>The hides and deletes a folder asks for, which a scene load's folders use too.</summary>
    public SceneTreeActions Actions { get; } = new(session, roster);

    /// <summary>The tab; <paramref name="openCamera"/> shows the Camera tab.</summary>
    public void Draw(PropPanel? props, LightPanel lights, Action openCamera)
    {
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Sitemap, "Not in GPose", "Enter GPose to see the scene. Folders last for the GPose session and are kept in scenes.");
            return;
        }
        var tree = session.Tree;
        var rows = Actions.Rows();
        var shown = rows.Select(row => row.Item).ToHashSet();
        tree.Prune(shown.Contains);
        if (Ui.PrimaryButton("New folder", FontAwesomeIcon.FolderPlus))
        {
            var (made, why) = tree.Create(NextName(tree));
            problem = why;
            if (made != null)
                Rename(made.Value, tree);
        }
        Ui.Tooltip("A new folder at the top level, named for you to rename.");
        Ui.HintWrapped("Drag a part or folder onto a folder to put it in, onto a part to put it before that one, or onto Top level to take it out. " +
                       "A folder's eye hides all it holds, and what goes in later. Folders last for this GPose session and are kept in scenes.");
        if (problem != null)
            Ui.Banner("scene-tree-problem", Severity.Warning, problem);

        if (ImGui.BeginTable("scene-tree", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn("Part", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
            var byItem = rows.ToDictionary(row => row.Item);
            foreach (var folder in tree.Roots)
                DrawFolder(folder, tree, byItem, props, lights, openCamera);
            foreach (var row in rows.Where(row => tree.FolderOf(row.Item) == null))
                DrawItem(row, null, tree, props, lights, openCamera);
            ImGui.EndTable();
        }
        ImGui.Selectable("Top level##scene-top", false, ImGuiSelectableFlags.None, new Vector2(0, ImGui.GetFrameHeight()));
        Ui.Tooltip("Drop a part or folder here to take it out of its folder.");
        DropTarget(null, null, tree);
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && ImGui.GetDragDropPayload().IsNull)
            dragging = null;

        if (opening != null)
        {
            ImGui.OpenPopup(opening);
            opening = null;
        }
        DrawRename(tree);
        DrawDelete(tree);
    }

    private void DrawFolder(Guid id, SceneTree tree, Dictionary<SceneItem, SceneRow> rows, PropPanel? props, LightPanel lights, Action openCamera)
    {
        if (tree.Find(id) is not { } folder)
            return;
        ImGui.PushID(id.ToString("N"));
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var count = tree.ItemsIn(id).Count;
        var label = $"{folder.Name} ({count}){(tree.Hides(id) ? " (hidden)" : string.Empty)}###folder";
        var open = ImGui.TreeNodeEx(label, ImGuiTreeNodeFlags.DefaultOpen | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.OpenOnArrow);
        DragSource(SceneNode.Of(id), folder.Name);
        DropTarget(id, null, tree);
        ImGui.TableNextColumn();
        if (Ui.IconButton("hide", folder.Hidden ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye,
                folder.Hidden ? "Hidden, with all it holds. Click to show them." : "Click to hide all it holds, and what goes in later."))
            Apply(tree.SetHidden(id, !folder.Hidden));
        ImGui.SameLine();
        if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename it."))
            Rename(id, tree);
        ImGui.SameLine();
        if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete it: what it holds goes to the top level, or is deleted where Instant Pose made it.", danger: true))
        {
            popupFor = id;
            opening = DeletePopup;
        }
        if (open)
        {
            foreach (var child in folder.Children)
            {
                if (child.IsFolder)
                    DrawFolder(child.Folder, tree, rows, props, lights, openCamera);
                else if (rows.TryGetValue(child.Item, out var row))
                    DrawItem(row, id, tree, props, lights, openCamera);
            }
            ImGui.TreePop();
        }
        ImGui.PopID();
    }

    private void DrawItem(SceneRow row, Guid? folder, SceneTree tree, PropPanel? props, LightPanel lights, Action openCamera)
    {
        var item = row.Item;
        ImGui.PushID($"{item.Kind}-{item.Id}-{item.Address:X}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var hidden = row.Hidden == true ? " (hidden)" : string.Empty;
        if (ImGui.Selectable($"{row.Label}  ({Kind(item.Kind)}){hidden}##item", Picked(item, props, lights)))
            problem = Pick(item, props, lights, openCamera);
        Ui.Tooltip(item.Kind == SceneItemKind.Camera ? "Click to open the Camera tab, where a camera is made current." : "Click to pick it in its own tab.");
        DragSource(SceneNode.Of(item), row.Label);
        DropTarget(folder, SceneNode.Of(item), tree);
        ImGui.TableNextColumn();
        if (item.Hideable)
        {
            var known = row.Hidden is not null;
            if (Ui.IconButton("hide", row.Hidden == true ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye,
                    !known ? "It isn't drawn." : row.Hidden == true ? "Hidden. Click to show it." : "Shown. Click to hide it.", known))
                problem = Actions.SetHidden(item, row.Hidden != true);
            if (item.Deletable)
                ImGui.SameLine();
        }
        if (item.Deletable && Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete it.", danger: true))
            problem = Actions.Delete(item);
        ImGui.PopID();
    }

    private void DrawRename(SceneTree tree)
    {
        if (!ImGui.BeginPopup(RenamePopup))
            return;
        if (popupFor is not { } id || tree.Find(id) is not { } folder)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        var enter = ImGui.InputTextWithHint("##scene-folder-name", folder.Name, ref renameText, SceneRecords.MaxText, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if (ImGui.Button("Rename##scene-folder-rename") || enter)
        {
            problem = tree.Rename(id, renameText);
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private void DrawDelete(SceneTree tree)
    {
        if (!ImGui.BeginPopup(DeletePopup))
            return;
        if (popupFor is not { } id || tree.Find(id) is not { } folder)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }
        var items = tree.ItemsIn(id);
        var ours = items.Count(item => item.Deletable);
        ImGui.TextUnformatted($"Delete the folder '{folder.Name}'?");
        if (ImGui.Button("Keep what it holds##scene-folder-keep"))
        {
            Apply(tree.Delete(id, false));
            ImGui.CloseCurrentPopup();
        }
        Ui.Tooltip("The folder goes; what it holds goes to the top level, its folders with what they hold, shown again where the folder hid it.");
        if (Ui.DangerButton(ours == 1 ? "Delete it and the 1 part Instant Pose made in it" : $"Delete it and the {ours} parts Instant Pose made in it"))
        {
            Apply(tree.Delete(id, true));
            ImGui.CloseCurrentPopup();
        }
        Ui.Tooltip("Its folders go too, and the spawns, props, lights and cameras in it are deleted. Your GPose character and the default camera are " +
                   "never deleted: they go to the top level.");
        if (ImGui.Button("Cancel##scene-folder-cancel"))
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void Rename(Guid id, SceneTree tree)
    {
        popupFor = id;
        renameText = tree.Find(id)?.Name ?? string.Empty;
        opening = RenamePopup;
    }

    private void DragSource(SceneNode node, string label)
    {
        if (!ImGui.BeginDragDropSource())
            return;
        dragging = node;
        ImGui.SetDragDropPayload(Payload, ReadOnlySpan<byte>.Empty, ImGuiCond.None);
        ImGui.TextUnformatted(label);
        ImGui.EndDragDropSource();
    }

    /// <summary>A drop on the last item: the node dragged goes into <paramref name="into"/> (the top level when null), before <paramref name="before"/>.</summary>
    private void DropTarget(Guid? into, SceneNode? before, SceneTree tree)
    {
        if (!ImGui.BeginDragDropTarget())
            return;
        if (!ImGui.AcceptDragDropPayload(Payload, ImGuiDragDropFlags.None).IsNull && dragging is { } node)
        {
            dragging = null;
            Apply(tree.Move(node, into, before));
        }
        ImGui.EndDragDropTarget();
    }

    private void Apply(SceneTreeChange change)
    {
        var problems = Actions.Apply(change);
        problem = problems.Count > 0 ? string.Join(" ", problems) : null;
    }

    private bool Picked(SceneItem item, PropPanel? props, LightPanel lights) => item.Kind switch
    {
        SceneItemKind.Prop => props?.Picked == item.Id,
        SceneItemKind.Light => lights.Picked == new LightPanel.Pick(item.Id, null),
        SceneItemKind.Camera => session.Cameras.Current.Id == item.Id,
        _ => editor.Actor is { } actor && actor.ObjectIndex == item.Id && actor.Address == item.Address,
    };

    /// <summary>Picks the part in its own tab. Why not, or null.</summary>
    private string? Pick(SceneItem item, PropPanel? props, LightPanel lights, Action openCamera)
    {
        switch (item.Kind)
        {
            case SceneItemKind.Prop:
                if (props != null)
                    props.Picked = item.Id;
                return null;
            case SceneItemKind.Light:
                lights.Picked = new LightPanel.Pick(item.Id, null);
                return null;
            case SceneItemKind.Camera:
                openCamera();
                return null;
            default:
                return roster.Row(item.Id) is { } row && row.Id.Address == item.Address ? roster.Click(row, false, false, [row]) : SceneTreeActions.Gone;
        }
    }

    private static string Kind(SceneItemKind kind) => kind switch
    {
        SceneItemKind.You => "you",
        SceneItemKind.Spawn => "spawn",
        SceneItemKind.Prop => "prop",
        SceneItemKind.Light => "light",
        _ => "camera",
    };

    /// <summary>"Folder N" with the first N no folder has.</summary>
    private static string NextName(SceneTree tree)
    {
        var names = tree.Folders.Select(folder => folder.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var number = 1;
        while (names.Contains($"Folder {number}"))
            number++;
        return $"Folder {number}";
    }
}
