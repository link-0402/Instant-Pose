using InstantPose.Game;

namespace InstantPose.Tests.Support;

/// <summary>Slappy &amp; Grabby as the window sees it: its availability, DPS, its pairs (IPC v1), its links, settings and presets (v2), and what it was told.</summary>
internal sealed class FakeSlappy : ISlappy
{
    public SlappyAvailability Availability { get; set; } = SlappyAvailability.Ready;
    public bool Enabled { get; set; } = true;
    public bool DpsOn { get; set; } = true;
    public List<SlappyPair> Current { get; } = [];
    public bool Refuse { get; set; }
    public int TurnedOn { get; private set; }

    public void TurnOn()
    {
        TurnedOn++;
        DpsOn = true;
    }

    public IReadOnlyList<SlappyPair> Pairs() => [.. Current];

    public bool Add(SlappyPair pair)
    {
        if (Refuse)
            return false;
        Current.RemoveAll(each => each.Giver == pair.Giver);
        Current.Add(pair);
        return true;
    }

    public bool Remove(SlappyPair pair) => Current.Remove(pair);

    public void Clear() => Current.Clear();

    // ---- IPC v2 ----

    /// <summary>The links on, what the next adds say (Ok once empty), and the adds asked for.</summary>
    public List<SlappyLink> On { get; } = [];
    public Queue<SlappyAdded> Answers { get; } = [];
    public List<SlappyLink> Asked { get; } = [];

    public List<string> ActionNames { get; } = ["Hold", "Kiss", "DPS"];
    public Dictionary<int, List<string>> KindNames { get; } = new() { [2] = ["Front", "Back"] };
    public Dictionary<(int Doer, int Other, int Action), string> Options { get; } = [];
    public Dictionary<int, string> Settings { get; } = [];
    public Dictionary<int, float> Crouches { get; } = [];
    public string Schema { get; set; } = "[]";
    public bool RefuseCrouch { get; set; }
    public int SettingsSets { get; private set; }
    public int CrouchSets { get; private set; }
    public List<string> PresetNames { get; } = [];

    /// <summary>The links a preset's load puts on, and what runs as a link is asked for.</summary>
    public List<SlappyLink> PresetLinks { get; } = [];
    public Action? OnAdd { get; set; }

    /// <summary>Each time it was told who has the timing.</summary>
    public List<bool> Timing { get; } = [];
    public bool TimingFails { get; set; }
    public int LinkReads { get; private set; }
    public int ActionReads { get; private set; }

    public int Changes { get; set; }

    public IReadOnlyList<string> Actions()
    {
        ActionReads++;
        return ActionNames;
    }

    public IReadOnlyList<string> Kinds(int action) => KindNames.GetValueOrDefault(action) ?? [];

    public IReadOnlyList<SlappyLink> Links()
    {
        LinkReads++;
        return [.. On];
    }

    public SlappyAdded AddLink(SlappyLink link)
    {
        OnAdd?.Invoke();
        Asked.Add(link);
        var answer = Answers.Count > 0 ? Answers.Dequeue() : SlappyAdded.Ok;
        if (answer != SlappyAdded.Ok)
            return answer;
        On.RemoveAll(link.Same);
        On.Add(link);
        return SlappyAdded.Ok;
    }

    public bool RemoveLink(SlappyLink link) => On.RemoveAll(link.Same) > 0;

    public void ClearLinks() => On.Clear();

    public string LinkSchema(int action) => Schema;

    public string LinkOptions(SlappyLink link) => Options.GetValueOrDefault((link.Doer, link.Other, link.Action)) ?? string.Empty;

    public bool SetLinkOptions(SlappyLink link, string json)
    {
        if (!On.Any(link.Same))
            return false;
        Options[(link.Doer, link.Other, link.Action)] = json;
        return true;
    }

    public SlappyPoints? AlignPoints(int doer, int other, int action) => action == 2 ? new SlappyPoints(default, default) : null;

    public string ActorSchema() => Schema;

    public string ActorSettings(int actor) => Settings.GetValueOrDefault(actor) ?? string.Empty;

    public bool SetActorSettings(int actor, string json)
    {
        SettingsSets++;
        Settings[actor] = json;
        return true;
    }

    public string ActorState(int actor) =>
        $$"""{"offered":true,"hasPenis":true,"holes":["mouth"],"crouch":{{Crouches.GetValueOrDefault(actor).ToString(System.Globalization.CultureInfo.InvariantCulture)}},"canCrouch":true}""";

    public bool SetCrouch(int actor, float level)
    {
        CrouchSets++;
        if (RefuseCrouch)
            return false;
        Crouches[actor] = level;
        return true;
    }

    public bool Climax(int actor) => true;

    public bool PushOut(int actor) => true;

    public bool CleanUp(int actor) => true;

    public bool GroupClimax() => true;

    public IReadOnlyList<string> Presets() => [.. PresetNames];

    public bool LoadPreset(string name)
    {
        if (!PresetNames.Contains(name))
            return false;
        On.AddRange(PresetLinks);
        return true;
    }

    public bool SavePreset(string name)
    {
        PresetNames.Remove(name);
        PresetNames.Add(name);
        return true;
    }

    public bool DeletePreset(string name) => PresetNames.Remove(name);

    public bool ExternalTiming(bool on)
    {
        if (TimingFails)
            return false;
        Timing.Add(on);
        return true;
    }
}
