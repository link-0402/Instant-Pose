using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Posing.Contact;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The pose editor's Reach to section (<see cref="PoseEditor.Reach"/>): a target actor (any tracked one, the posed actor too, by the name the
/// lists show), one of its body bones (the common targets first, then every bone, with a search), the gap, the Reach button and what the last
/// reach did, then Place on body (<see cref="PoseEditor.BeginPlace"/>) and its list of places on the target actor. Stacked one control a
/// row, so it fits the editor pane of a narrow window. Framework thread only.
/// </summary>
internal sealed class ReachPanel
{
    private ActorId? target;
    private string bone = string.Empty;
    // The gap in centimetres while its slider is held; saved when it is let go.
    private float? gapCm;
    private string search = string.Empty;
    private string? result;
    // The open list of places began the pick, so closing it ends that.
    private bool listBegan;

    public void Draw(PoseEditor editor)
    {
        if (!ImGui.CollapsingHeader("Reach to##reach-section"))
            return;
        var session = editor.Session;
        var actors = session.Tracker.Actors;
        // The chosen actor while it is tracked, else the first other one, else the posed actor itself.
        var index = -1;
        for (var i = 0; i < actors.Count && index < 0; i++)
            if (target is { } chosen && actors[i].ObjectIndex == chosen.ObjectIndex && actors[i].Address == chosen.Address)
                index = i;
        if (index < 0)
            for (var i = 0; i < actors.Count && index < 0; i++)
                if (actors[i].ObjectIndex != editor.ActorIndex)
                    index = i;
        if (index < 0 && actors.Count > 0)
            index = 0;
        var actor = index >= 0 ? actors[index] : null;
        target = actor != null ? new ActorId(actor.ObjectIndex, actor.Address) : null;

        Ui.Label("Actor");
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (Ui.Combo("##reach-actor", ref index, [.. actors.Select(session.PickerLabel)]) && (uint)index < (uint)actors.Count)
        {
            actor = actors[index];
            target = new ActorId(actor.ObjectIndex, actor.Address);
        }

        var (common, rest) = BoneReach.Choices(actor?.Body.Model.VisibleBoneNames() ?? []);
        if (!common.Contains(bone) && !rest.Contains(bone))
            bone = common.FirstOrDefault() ?? rest.FirstOrDefault() ?? string.Empty;
        Ui.Label("Bone");
        DrawBonePicker(common, rest);

        Ui.Label("Gap", "How far short of the target bone to stop, since bones sit inside the body.");
        var style = ImGui.GetStyle();
        var buttonWidth = ImGui.CalcTextSize("Reach").X + ImGui.GetFrameHeight() + style.FramePadding.X * 2;
        var gap = gapCm ?? editor.ReachGap * 100;
        ImGui.SetNextItemWidth(MathF.Max(60 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - buttonWidth - style.ItemSpacing.X));
        if (ImGui.SliderFloat("##reach-gap", ref gap, 0, BoneReach.MaxGap * 100, "%.0f cm", ImGuiSliderFlags.AlwaysClamp))
            gapCm = gap;
        if (ImGui.IsItemDeactivated())
        {
            editor.ReachGap = gap / 100;
            gapCm = null;
        }
        Ui.Tooltip("Ctrl+click to type a value.");
        ImGui.SameLine();
        var why = editor.PrimaryBone == null ? "Select a bone to move first." : target == null || bone.Length == 0 ? "Pick a target bone." : null;
        if (Ui.IconTextButton(FontAwesomeIcon.HandPointRight, "Reach##reach-go", why ?? "Move the active bone onto the target bone. With IK on, the limb or body follows.",
                enabled: why == null))
            result = editor.Reach(target!.Value, bone, gap / 100);
        if (result != null)
            Ui.HintWrapped(result);
        DrawPlace(editor);
        DrawPlaces(editor);
        ImGui.Separator();
    }

    /// <summary>
    /// Place on body (<see cref="PoseEditor.BeginPlace"/>): pressed while its pick in the game view lasts, and a click on it again cancels, or
    /// reads the bodies again when they couldn't be read. Greyed, with the reason as its tip, unless a hand that IK can move is active.
    /// </summary>
    private static void DrawPlace(PoseEditor editor)
    {
        var placing = editor.Placing;
        var failed = editor.PlaceFailed;
        var why = placing ? null : editor.PlaceRefusal();
        if (Ui.ToggleButton("Place on body##reach-place", ref placing, enabled: why == null))
        {
            if (placing || failed)
                editor.BeginPlace();
            else
                editor.CancelPlace(BodyPlace.Cancelled);
        }
        Ui.Tooltip(why ?? (failed ? "Click to read the bodies again."
            : placing ? "Click a body in the view to place the hand. Click here to cancel." : "Pick a spot on a body in the view for the palm to rest on."));
    }

    /// <summary>
    /// The places measured on the target actor (<see cref="PoseEditor.PlaceList"/>). Opening the list begins the pick when none is under way, to
    /// read the bodies; choosing a place does what a click there does.
    /// </summary>
    private void DrawPlaces(PoseEditor editor)
    {
        var why = editor.Placing ? null : editor.PlaceRefusal();
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.BeginDisabled(why != null);
        var open = ImGui.BeginCombo("##reach-places", "Pick a place", ImGuiComboFlags.HeightLarge);
        ImGui.EndDisabled();
        if (!open)
        {
            Ui.Tooltip(why ?? "Put the hand on this actor's shoulder, back or another place.");
            if (listBegan)
                editor.CancelPlace();
            listBegan = false;
            return;
        }
        if (ImGui.IsWindowAppearing() && (!editor.Placing || editor.PlaceFailed))
            listBegan = editor.BeginPlace() == null;
        PlaceSpot? chosen = null;
        if (!editor.Placing)
            ImGui.CloseCurrentPopup();
        else if (editor.PlaceFailed || editor.PlaceList is { IsFaulted: true })
            Ui.Hint("Couldn't read the bodies.");
        else if (editor.PlaceList is not { IsCompletedSuccessfully: true } list)
            Ui.Hint(BodyPlace.Reading);
        else
        {
            PlaceSpot[] places = [.. list.Result.Where(place => place.Actor == target?.ObjectIndex)];
            if (places.Length == 0)
                Ui.Hint(BodyPlace.NoPlaces);
            foreach (var place in places)
                if (ImGui.Selectable($"{place.RegionName}##reach-place-{place.RegionName}"))
                    chosen = place;
        }
        ImGui.EndCombo();
        if (chosen is { } spot)
            editor.PlaceOnBody(spot, stay: false);
    }

    /// <summary>The target bone's picker: a search, the common targets the skeleton has, then every other bone.</summary>
    private void DrawBonePicker(string[] common, string[] rest)
    {
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (!ImGui.BeginCombo("##reach-bone", bone.Length > 0 ? BoneNames.Readable(bone) : "No bones", ImGuiComboFlags.HeightLarge))
            return;
        if (ImGui.IsWindowAppearing())
        {
            search = string.Empty;
            ImGui.SetKeyboardFocusHere();
        }
        Ui.SearchBox("##reach-bone-search", ref search, "Search bones");
        var text = search.Trim();
        bool Found(string name) => text.Length == 0 || BoneNames.Readable(name).Contains(text, StringComparison.OrdinalIgnoreCase);
        string[] first = [.. common.Where(Found)];
        foreach (var name in first)
            Choice(name);
        if (first.Length > 0)
            ImGui.Separator();
        foreach (var name in rest.Where(Found))
            Choice(name);
        ImGui.EndCombo();
    }

    private void Choice(string name)
    {
        if (ImGui.Selectable($"{BoneNames.Readable(name)}##reach-bone-{name}", name == bone))
            bone = name;
    }
}
