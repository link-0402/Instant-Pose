using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// The cutscene camera's game side, shared by the Camera tab, the hotkeys and the Bridge tool: the .xcp file opened (<see cref="XcpReader"/>,
/// its folder remembered as Brio's <c>LastXATPath</c>), the base actor (the GPose target when tracked, else your GPose character, or an actor
/// picked; where it is drawn and how it is turned, as Brio's <c>CutsceneManager.StartPlayback</c> reads the GPose target's draw object), play,
/// pause, stop and seek on <see cref="PoseSession.Cutscene"/>, and the hide-while-playing setting (Brio's "Hide Brio On Play"; here the windows
/// are simply not drawn while a cutscene plays, <see cref="Hiding"/>, so every way playback ends shows them again). The keys (row 112) are read
/// on the framework tick, before the game's update, as the free camera's are (<see cref="FreeCameraKeys"/>): with the game window in front and
/// nothing taking text (or the posing window having the keyboard), each cutscene key's press runs once and its key is taken from the game while
/// held, so they work with the windows hidden. Play or stop needs a file loaded, stop a cutscene playing; otherwise the keys are the game's.
/// Framework thread only.
/// </summary>
internal sealed unsafe class CutsceneKeys(PoseSession session, PoseEditor editor, ActorRoster roster, Configuration config, Action save, ShortcutKeys keys)
{
    private readonly HashSet<HotkeyAction> held = [];
    private bool windowKeyboard;

    /// <summary>Why the last key, or the last call, was refused; null after one that worked.</summary>
    public string? Problem { get; private set; }

    /// <summary>The base actor picked, or null for the GPose target (else your GPose character).</summary>
    public ActorId? BaseActor { get; set; }

    /// <summary>The path of the file loaded, or null.</summary>
    public string? FilePath { get; private set; }

    /// <summary>The folder an .xcp was last opened from, while it is there.</summary>
    public string? Folder => config.CutsceneFolder is { } folder && Directory.Exists(folder) ? folder : null;

    /// <summary>Whether Instant Pose's windows hide while a cutscene plays; saved.</summary>
    public bool HideWindows
    {
        get => config.CutsceneHideWindows;
        set
        {
            if (config.CutsceneHideWindows == value)
                return;
            config.CutsceneHideWindows = value;
            save();
        }
    }

    /// <summary>Whether the windows are hidden now: the setting on and a cutscene playing (not paused) in GPose.</summary>
    public bool Hiding => HideWindows && session.Cutscene.State == CutsceneState.Playing && session.GPose.IsGPosing;

    /// <summary>The posing window has the keyboard this frame with nothing taking text: the next tick reads the keys too.</summary>
    public void WindowHasKeyboard() => windowKeyboard = true;

    /// <summary>Reads the .xcp at <paramref name="path"/> and loads it (a playback under way stops first); <paramref name="remember"/> keeps its folder. Why not, or null.</summary>
    public string? Load(string path, bool remember = true)
    {
        var (read, why) = XcpReader.ReadFile(path);
        if (read == null)
            return Problem = why;
        session.Cutscene.Load(read, Path.GetFileName(path));
        FilePath = path;
        if (remember && Path.GetDirectoryName(path) is { Length: > 0 } folder && folder != config.CutsceneFolder)
        {
            config.CutsceneFolder = folder;
            save();
        }
        return Problem = null;
    }

    /// <summary>Plays from the start on the base actor now, or goes on from a pause. Why not, or null.</summary>
    public string? Play()
    {
        var player = session.Cutscene;
        if (player.Path == null)
            return Problem = CutscenePlayer.NoFile;
        if (player.State == CutsceneState.Paused)
            return Problem = player.Play(null);
        var (origin, _, why) = Base();
        return Problem = origin is { } placed ? player.Play(placed) : why;
    }

    public string? Pause() => Problem = session.Cutscene.Pause();

    public string? Stop()
    {
        session.Cutscene.Stop();
        return Problem = null;
    }

    /// <summary>Plays, or stops while one plays (the play or stop key).</summary>
    public string? Toggle() => session.Cutscene.State == CutsceneState.Playing ? Stop() : Play();

    /// <summary>The time moved to <paramref name="seconds"/>; stopped, it starts paused there on the base actor now. Why not, or null.</summary>
    public string? Seek(double seconds)
    {
        var player = session.Cutscene;
        if (player.Path == null)
            return Problem = CutscenePlayer.NoFile;
        CutsceneBase? origin = null;
        if (player.State == CutsceneState.Stopped)
        {
            var (found, _, why) = Base();
            if (found == null)
                return Problem = why;
            origin = found;
        }
        return Problem = player.Seek(seconds, origin);
    }

    /// <summary>
    /// The base actor's place now: the picked actor while it is tracked; else the GPose target when tracked, else your GPose character. Where its
    /// draw object is and how it is turned (its game object's place and facing without one). The actor used, or why there is none.
    /// </summary>
    public (CutsceneBase? Base, ActorId? Actor, string? Problem) Base()
    {
        int index;
        if (BaseActor is { } picked)
        {
            if (session.Tracker.Resolve(picked) == 0)
                return (null, null, "The base actor picked isn't there any more: pick another, or the GPose target.");
            index = picked.ObjectIndex;
        }
        else
            index = roster.TargetIndex ?? GPoseIndices.First;
        if (session.Tracker.Find(index) is not { } actor)
            return (null, null, CutscenePlayer.NoBase);
        var id = new ActorId(index, actor.Address);
        if (session.Tracker.Resolve(id) == 0)
            return (null, null, CutscenePlayer.NoBase);
        var gameObject = (GameObject*)actor.Address;
        CutsceneBase origin;
        if (gameObject->DrawObject != null)
        {
            var drawn = &gameObject->DrawObject->Object;
            origin = new CutsceneBase(new Vector3(drawn->Position.X, drawn->Position.Y, drawn->Position.Z),
                new Quaternion(drawn->Rotation.X, drawn->Rotation.Y, drawn->Rotation.Z, drawn->Rotation.W));
        }
        else
            origin = new CutsceneBase(gameObject->Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, gameObject->Rotation));
        return origin.Finite ? (origin, id, null) : (null, id, "The base actor's place can't be read.");
    }

    // Runs before the game's own update, which reads the keys.
    public void Tick(IFramework framework)
    {
        var window = windowKeyboard;
        windowKeyboard = false;
        var player = session.Cutscene;
        if (!session.GPose.IsGPosing || player.Path == null)
        {
            held.Clear();
            return;
        }
        var io = ImGui.GetIO();
        var gameKeyboard = !io.WantTextInput && FreeCameraKeys.GameInFront() && !ShortcutKeys.GameTyping();
        var ours = gameKeyboard && (!io.WantCaptureKeyboard || window);
        var table = editor.HotkeyTable;
        HotkeyAction? fired = null;
        foreach (var action in Hotkeys.Cutscene)
        {
            var binding = Hotkeys.Of(table, action);
            // Stop is the game's key while nothing plays.
            var live = ours && binding.IsBound && (action != HotkeyAction.CutsceneStop || player.State != CutsceneState.Stopped);
            var down = live && ShortcutKeys.Down((VirtualKey)binding.Key) && Hotkeys.Matches(binding, ShortcutKeys.Down(VirtualKey.CONTROL),
                ShortcutKeys.Down(VirtualKey.SHIFT), ShortcutKeys.Down(VirtualKey.MENU));
            if (!down)
            {
                held.Remove(action);
                continue;
            }
            keys.TakeFromGame((VirtualKey)binding.Key);
            // One action a tick: of two on the same key, the first.
            if (held.Add(action) && fired == null)
                fired = action;
        }
        if (fired is { } run)
            Run(run);
    }

    /// <summary>Runs a cutscene key's action, as its key does and the Bridge's press. What it did.</summary>
    public string Run(HotkeyAction action) => action switch
    {
        HotkeyAction.CutscenePlayStop => Toggle() ?? $"Cutscene {session.Cutscene.State.ToString().ToLowerInvariant()}.",
        HotkeyAction.CutsceneStop => Stop() ?? "Cutscene stopped.",
        _ => "Not a cutscene key.",
    };
}
