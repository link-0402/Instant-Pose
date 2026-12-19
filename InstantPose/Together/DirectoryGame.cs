using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace InstantPose.Together;

/// <summary>
/// The party and friends directory's game side (gpose-together-map section 3.15): your content id and zone, your party (the main group through
/// Dalamud's party list, a cross-world party through <c>InfoProxyCrossRealm</c>) and your whole friend list (<c>InfoProxyFriendList</c>,
/// filled without the Friends window open; online friends with their zone), each marked synced when a sync plugin (Lightless, PlayerSync, Mare)
/// lists their character's address near you. A sync plugin that isn't there gives no mark, and an IPC failing otherwise is logged once.
/// Framework thread only.
/// </summary>
internal sealed unsafe class DirectoryGame
{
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
        if (objects.LocalPlayer is not { Address: not 0 } || friends == null)
            return new DirectoryContacts(self, clientState.TerritoryType, null);
        var synced = Synced();
        var list = new List<DirectoryContact>();
        var seen = new HashSet<ulong> { self };
        void Add(ulong id, string name, uint world, ContactKind kind, uint zone)
        {
            if (id != 0 && name.Length > 0 && seen.Add(id))
                list.Add(new DirectoryContact(id, name, world, kind, zone, synced.Contains(id)));
        }

        foreach (var member in party)
            Add((ulong)member.ContentId, member.Name.TextValue, member.World.RowId, ContactKind.Party, member.Territory.RowId);
        if (InfoProxyCrossRealm.IsCrossRealmParty())
        {
            var count = InfoProxyCrossRealm.GetPartyMemberCount();
            for (uint i = 0; i < count; i++)
                if (InfoProxyCrossRealm.GetGroupMember(i) is var member && member != null)
                    Add(member->ContentId, member->NameString, (uint)member->HomeWorld, ContactKind.Party, 0);
        }
        for (uint i = 0; i < friends->EntryCount; i++)
            if (friends->GetEntry(i) is var friend && friend != null)
            {
                var online = (friend->State & InfoProxyCommonList.CharacterData.OnlineStatus.Online) != 0;
                Add(friend->ContentId, friend->NameString, friend->HomeWorld, ContactKind.Friend, online ? friend->Location : 0u);
            }
        return new DirectoryContacts(self, clientState.TerritoryType, list);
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
