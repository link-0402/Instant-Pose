using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using InstantPose.Game;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace InstantPose.Together;

/// <summary>
/// The party and friends directory's game side (gpose-together-map section 3.15): your content id, your party (the main group through
/// Dalamud's party list, a cross-world party through <c>InfoProxyCrossRealm</c>) and your whole friend list (<c>InfoProxyFriendList</c>,
/// filled without the Friends window open), each marked near when their character stands within <see cref="NearRange"/> of yours, and synced when
/// a sync plugin (Lightless, PlayerSync, Mare) lists its address. A sync plugin that isn't there gives no mark, and an IPC failing otherwise is
/// logged once.
/// Framework thread only.
/// </summary>
internal sealed unsafe class DirectoryGame
{
    /// <summary>How close someone's character is to yours to be listed, in metres (<see cref="TogetherTexts.NoPeople"/> says it too).</summary>
    private const float NearRange = 20;

    private static readonly string[] SyncPlugins = ["LightlessSync", "PlayerSync", "MareSynchronos"];

    private readonly IClientState clientState;
    private readonly IPlayerState player;
    private readonly IObjectTable objects;
    private readonly IPartyList party;
    private readonly IPluginLog log;
    private readonly (string Name, ICallGateSubscriber<List<nint>> Call)[] handled;
    private readonly HashSet<string> failed = [];

    public DirectoryGame(IDalamudPluginInterface pluginInterface, IClientState clientState, IPlayerState player, IObjectTable objects, IPartyList party, IPluginLog log)
    {
        this.clientState = clientState;
        this.player = player;
        this.objects = objects;
        this.party = party;
        this.log = log;
        handled = [.. SyncPlugins.Select(name => (name, pluginInterface.GetIpcSubscriber<List<nint>>(name + ".GetHandledAddresses")))];
    }

    /// <summary>
    /// Your contacts now, or null while logged out. On a loading screen (logged in, your character not loaded, or the friend list not there)
    /// the list is null: the directory keeps what it read last, and its connection, prompts and knocks stay.
    /// </summary>
    public DirectoryContacts? Read()
    {
        var self = clientState.IsLoggedIn ? player.ContentId : 0;
        if (self == 0)
            return null;
        var friends = InfoProxyFriendList.Instance();
        if (objects.LocalPlayer is not { Address: not 0 } you || friends == null)
            return new DirectoryContacts(self, null);
        var near = Near(you.Position);
        var synced = Synced();
        var list = new List<DirectoryContact>();
        var seen = new HashSet<ulong> { self };
        void Add(ulong id, string name, uint world, ContactKind kind)
        {
            if (id != 0 && name.Length > 0 && seen.Add(id))
                list.Add(new DirectoryContact(id, name, world, kind, near.Contains(id), synced.Contains(id)));
        }

        foreach (var member in party)
            Add((ulong)member.ContentId, member.Name.TextValue, member.World.RowId, ContactKind.Party);
        if (InfoProxyCrossRealm.IsCrossRealmParty())
        {
            var count = InfoProxyCrossRealm.GetPartyMemberCount();
            for (uint i = 0; i < count; i++)
                if (InfoProxyCrossRealm.GetGroupMember(i) is var member && member != null)
                    Add(member->ContentId, member->NameString, (uint)member->HomeWorld, ContactKind.Party);
        }
        for (uint i = 0; i < friends->EntryCount; i++)
            if (friends->GetEntry(i) is var friend && friend != null)
                Add(friend->ContentId, friend->NameString, friend->HomeWorld, ContactKind.Friend);
        return new DirectoryContacts(self, list);
    }

    /// <summary>The content ids of the players within <see cref="NearRange"/> of <paramref name="you"/>, by where they stand in the world (GPose copies left out).</summary>
    private HashSet<ulong> Near(Vector3 you)
    {
        var near = new HashSet<ulong>();
        foreach (var gameObject in objects)
            if (gameObject.ObjectKind == ObjectKind.Pc && !GPoseIndices.InRange(gameObject.ObjectIndex) && Vector3.Distance(gameObject.Position, you) <= NearRange)
                near.Add(((Character*)gameObject.Address)->ContentId);
        return near;
    }

    /// <summary>The content ids of the characters near you that a sync plugin handles.</summary>
    private HashSet<ulong> Synced()
    {
        var addresses = new HashSet<nint>();
        foreach (var (name, call) in handled)
        {
            try
            {
                if (call.InvokeFunc() is { } listed)
                    addresses.UnionWith(listed);
            }
            catch (IpcNotReadyError)
            {
            }
            catch (Exception error)
            {
                if (failed.Add(name))
                    log.Warning(error, "Could not read {Plugin}'s handled players for GPose Together's synced mark.", name);
            }
        }
        var synced = new HashSet<ulong>();
        if (addresses.Count == 0)
            return synced;
        foreach (var gameObject in objects)
            if (gameObject.ObjectKind == ObjectKind.Pc && addresses.Contains(gameObject.Address))
                synced.Add(((Character*)gameObject.Address)->ContentId);
        return synced;
    }
}
