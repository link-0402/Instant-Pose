using System.Numerics;
using Dalamud.Game.Command;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using InstantPose.Windows;
using LinkUi;

namespace InstantPose;

/// <summary>Instant Pose: the plugin entry, which sets up the LinkUi host and the main window.</summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/ipose";

    /// <summary>Instant Pose's accent colour, violet #9B7BEA.</summary>
    private static readonly Vector4 Accent = new(0x9B / 255f, 0x7B / 255f, 0xEA / 255f, 1f);

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commands;
    private readonly LinkUiHost host;
    private readonly WindowSystem windowSystem = new("InstantPose");
    private readonly MainWindow mainWindow;
    private readonly Action toggleMain;

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commands, IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.commands = commands;
        // The host comes first: a ToolWindow throws without one.
        host = new LinkUiHost(pluginInterface, log, new LinkUiOptions(Accent, FontAwesomeIcon.Child));
        mainWindow = new MainWindow();
        windowSystem.AddWindow(mainWindow);
        host.Draw += windowSystem.Draw;
        toggleMain = mainWindow.Toggle;
        pluginInterface.UiBuilder.OpenMainUi += toggleMain;
        commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open Instant Pose." });
    }

    public void Dispose()
    {
        commands.RemoveHandler(Command);
        pluginInterface.UiBuilder.OpenMainUi -= toggleMain;
        host.Draw -= windowSystem.Draw;
        windowSystem.RemoveAllWindows();
        host.Dispose();
    }

    private void OnCommand(string command, string args) => mainWindow.Toggle();
}
