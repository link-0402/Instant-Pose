using System.Numerics;
using Dalamud.Bindings.ImGui;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// One effect's settings while its section draws (<see cref="EffectsPanel"/>, <see cref="ShaderLightsPanel"/>): the values as edited so far,
/// whether a row changed one, and the rows. A row is a label over a control of the full width; the frame the control changes, the row's
/// <c>with</c> puts the value into <see cref="Next"/>. The section hands <see cref="Next"/> on once, after its last row.
/// </summary>
internal sealed class EffectEdit<T>(T settings, Action closeOnEscape)
{
    public T Next { get; private set; } = settings;

    public bool Changed { get; private set; }

    public void Set(T next)
    {
        Next = next;
        Changed = true;
    }

    public void Checkbox(string label, bool value, Func<T, bool, T> with)
    {
        if (Ui.Checkbox(label, ref value))
            Set(with(Next, value));
    }

    public void Slider(string label, string id, float value, float min, float max, string format, Func<T, float, T> with, string? help = null, bool logarithmic = false)
    {
        Label(label, help);
        if (ImGui.SliderFloat(id, ref value, min, max, format, logarithmic ? ImGuiSliderFlags.AlwaysClamp | ImGuiSliderFlags.Logarithmic : ImGuiSliderFlags.AlwaysClamp))
            Set(with(Next, value));
    }

    public void Slider2(string label, string id, Vector2 value, float min, float max, string format, Func<T, Vector2, T> with, string? help = null)
    {
        Label(label, help);
        if (ImGui.SliderFloat2(id, ref value, min, max, format, ImGuiSliderFlags.AlwaysClamp))
            Set(with(Next, value));
    }

    /// <summary>Whole numbers; a typed one isn't clamped here.</summary>
    public void SliderInt(string label, string id, int value, int min, int max, Func<T, int, T> with, string? help = null)
    {
        Label(label, help);
        if (ImGui.SliderInt(id, ref value, min, max))
            Set(with(Next, value));
    }

    public void Colour(string label, string id, Vector3 value, Func<T, Vector3, T> with)
    {
        Label(label, null);
        if (ImGui.ColorEdit3(id, ref value))
            Set(with(Next, value));
    }

    /// <summary>A combo whose value is an index into <paramref name="names"/>; an entry's id is <paramref name="entryId"/> and its index.</summary>
    public void Combo(string label, string id, string entryId, string[] names, int value, Func<T, int, T> with, string? help = null)
    {
        Label(label, help);
        if (!ImGui.BeginCombo(id, names[Math.Clamp(value, 0, names.Length - 1)]))
            return;
        closeOnEscape();
        for (var i = 0; i < names.Length; i++)
            if (ImGui.Selectable($"{names[i]}{entryId}{i}", i == value))
                Set(with(Next, i));
        ImGui.EndCombo();
    }

    /// <summary>A combo of a folder's files, with <paramref name="none"/> first for no file (null).</summary>
    public void FileCombo(string label, string id, string none, IReadOnlyList<string> files, string? value, Func<T, string?, T> with, string? help = null)
    {
        Label(label, help);
        if (!ImGui.BeginCombo(id, value ?? none))
            return;
        closeOnEscape();
        if (ImGui.Selectable($"{none}{id}-none", value == null))
            Set(with(Next, value = null));
        foreach (var file in files)
            if (ImGui.Selectable($"{file}{id}-{file}", string.Equals(file, value, StringComparison.OrdinalIgnoreCase)))
                Set(with(Next, value = file));
        ImGui.EndCombo();
    }

    /// <summary>Reset at the end of the row before it, wrapping at <paramref name="width"/> (the button's own when null).</summary>
    public void Reset(string id, T defaults, float? width = null)
    {
        UiHelpers.SameLineIfFits(width ?? UiHelpers.ButtonWidth("Reset"));
        if (ImGui.SmallButton($"Reset{id}"))
            Set(defaults);
    }

    private static void Label(string label, string? help)
    {
        Ui.Label(label, help);
        ImGui.SetNextItemWidth(-1);
    }
}

internal static class EffectRows
{
    /// <summary>
    /// An effect's built-in presets as a wrapping row of small buttons, each showing its name's first word. A button's id is
    /// <paramref name="id"/> and that word, or the name with <paramref name="wholeId"/>. The preset clicked this frame, or null.
    /// </summary>
    public static string? Presets(string[] names, string id, Func<string, string>? tip = null, Func<string, float>? width = null, bool wholeId = false)
    {
        string? clicked = null;
        for (var i = 0; i < names.Length; i++)
        {
            var name = names[i];
            var shown = name.Split(' ')[0];
            if (i > 0)
                UiHelpers.SameLineIfFits(width?.Invoke(shown) ?? UiHelpers.ButtonWidth(shown));
            if (ImGui.SmallButton($"{shown}{id}{(wholeId ? name : shown)}"))
                clicked = name;
            if (tip != null)
                Ui.Tooltip(tip(name));
        }
        return clicked;
    }
}
