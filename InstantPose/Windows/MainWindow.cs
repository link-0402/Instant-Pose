using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>The main Instant Pose window. Empty until the first features land.</summary>
internal sealed class MainWindow : ToolWindow
{
    public MainWindow()
        : base("Instant Pose###instantpose-main")
    {
        Size = new Vector2(420, 320);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    protected override void DrawContent() =>
        Ui.EmptyState(FontAwesomeIcon.Child, "Nothing here yet", "Posing tools arrive with the first features.");
}
