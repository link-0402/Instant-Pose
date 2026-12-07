using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The first-time setup, after Instant Edit's (Ui/FirstTimeSetupWindow.cs): a welcome, the window size feature, and the ReShade add-on, which
/// it describes whether or not ReShade runs and installs only when it does. It opens when Instant Pose starts until it is finished or closed,
/// and again from Settings.
/// </summary>
internal sealed class SetupWindow : ToolWindow
{
    private static readonly string[] StepNames = ["Welcome", "Window size", "ReShade add-on"];
    private const int WelcomeStep = 0, SizeStep = 1, AddonStep = 2;

    private readonly ReShadeAddonPanel addon;
    private readonly Action done;
    private readonly Action openWindowSize;
    private readonly Func<string> sizeKey;
    private int step;

    /// <param name="done">Records the setup as done (saved), on Finish and on Close.</param>
    public SetupWindow(ReShadeAddonPanel addon, Action done, Action openWindowSize, Func<string> sizeKey)
        : base("Instant Pose setup###instantpose-setup", ImGuiWindowFlags.NoCollapse)
    {
        this.addon = addon;
        this.done = done;
        this.openWindowSize = openWindowSize;
        this.sizeKey = sizeKey;
        Size = new Vector2(560, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(480, 380), MaximumSize = new Vector2(900, 900) };
    }

    public override void OnOpen()
    {
        step = WelcomeStep;
        addon.Refresh();
    }

    /// <summary>Closing it any way counts as done, so it doesn't open again at the next start.</summary>
    public override void OnClose() => done();

    protected override void DrawContent()
    {
        var palette = Theme.Current.Palette;
        for (var i = 0; i < StepNames.Length; i++)
        {
            if (i > 0)
                ImGui.SameLine(0, 14 * Theme.Current.Metrics.Scale);
            ImGui.TextColored(i == step ? palette.Accent : i < step ? palette.Text : palette.Hint, $"{(i <= step ? "●" : "○")} {StepNames[i]}");
        }
        ImGui.Separator();
        ImGui.Spacing();
        var footer = ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y * 2;
        if (ImGui.BeginChild("setup-step", new Vector2(0, -footer)))
        {
            switch (step)
            {
                case WelcomeStep:
                    DrawWelcome();
                    break;
                case SizeStep:
                    DrawSize();
                    break;
                default:
                    Heading("ReShade add-on (optional)");
                    addon.Draw();
                    break;
            }
        }
        ImGui.EndChild();
        ImGui.Separator();
        DrawFooter();
    }

    private static void Heading(string text)
    {
        ImGui.TextColored(Theme.Current.Palette.Accent, text);
        ImGui.Spacing();
    }

    private static void DrawWelcome()
    {
        Heading("Welcome to Instant Pose");
        ImGui.TextWrapped("Posing and scene tools for GPose.");
        ImGui.Spacing();
        ImGui.BulletText("Pose: drag bones on the character, with IK, mirroring, hand shapes and expressions.");
        ImGui.BulletText("Scene: spawn actors, props and lights, change looks, the camera, time and weather.");
        ImGui.BulletText("Save: poses, scenes and presets, and open Brio, Ktisis and Anamnesis pose files.");
        ImGui.BulletText("Window size: make the game window larger than your monitor for big screenshots.");
        ImGui.Spacing();
        Ui.HintWrapped("Open Instant Pose with /ipose or from the plugin installer. Run this setup again from Settings.");
    }

    private void DrawSize()
    {
        Heading("Window size");
        ImGui.TextWrapped("For screenshots larger than your monitor, Instant Pose can make the game window larger, for example 3840 × 2160 " +
                          "on a 2560 × 1440 monitor. The window grows past the monitor's edges, so turn on the ReShade add-on's fitted frame " +
                          "(next step) to see all of it.");
        ImGui.Spacing();
        ImGui.BulletText($"{sizeKey()} switches between the target size and the original, in and out of GPose.");
        ImGui.BulletText("The game must be in borderless or windowed mode.");
        ImGui.BulletText("Keep game and plugin windows in reach, and an FPS limit while larger, are in the Window size window.");
        ImGui.Spacing();
        if (Ui.IconTextButton(Dalamud.Interface.FontAwesomeIcon.Expand, "Open Window size", "Set the target size, the hotkey and the rest."))
            openWindowSize();
        Ui.HintWrapped("It's also in the posing window's header, and /ipose size opens it.");
    }

    private void DrawFooter()
    {
        if (ImGui.Button("Close"))
            IsOpen = false;
        if (step > WelcomeStep)
        {
            ImGui.SameLine();
            if (ImGui.Button("Back"))
                step--;
        }
        ImGui.SameLine();
        if (step == AddonStep)
        {
            if (Ui.PrimaryButton("Finish"))
                IsOpen = false;
        }
        else if (Ui.PrimaryButton("Next"))
            step++;
    }
}
