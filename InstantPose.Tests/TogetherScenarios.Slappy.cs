using InstantPose.Game;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

internal static partial class TogetherScenarios
{
    /// <summary>Two sessions running the real movement protocol with Slappy at different object indices.</summary>
    internal static class SlappyTogetherScenarios
    {
        public static void Run()
        {
            Scenarios.Run(ShareMovement);
            Scenarios.Run(RefuseBadMovement);
        }

        private sealed class Side
        {
            public readonly FakeSlappy Plugin = new() { Availability = SlappyAvailability.Setup };
            public readonly SlappySync Sync;
            public readonly SlappySetup Setup;
            public bool Posing = true;
            public int Barred = -1;

            public Side(Player player)
            {
                Setup = new(Plugin, () => Posing, () => player.Now, _ => null);
                player.Session.Slappy = Sync = new(Plugin, Setup, player.Ids, player.Game.Owned,
                    (index, adult) => !Posing || adult && index == Barred ? null : new ActorId(index, index + 10), () => Posing);
                Plugin.Settings[You] = Plugin.Settings[Other] = """{"oralBob":false,"leftHandSpeed":25}""";
            }
        }

        private static void ShareMovement()
        {
            var relay = new LoopbackRelay(() => Epoch);
            var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
            a.Sees(b);
            b.Sees(a);
            var host = new Side(a);
            var guest = new Side(b);
            var source = host.Plugin;
            var target = guest.Plugin;
            var link = new SlappyLink(You, Other, 2, 1);
            source.On.Add(link);
            source.Options[(You, Other, 2)] = """{"length":0.5,"chainScale":1}""";
            source.Settings[You] = """{"oralBob":true,"leftHandSpeed":83,"bjVolume":1,"measuredSpots":{}}""";
            source.Crouches[Other] = 2.12f;
            target.Crouches[You] = 0.3f;
            target.KindNames[2].Reverse();
            var players = Lobby(relay, a, b);
            host.Sync.Enabled = true;
            Tick(players, 5);
            Assertions.Check(target.On.Count == 0 && source.LinkReads == 0, "without a listener the controller never reads a link");
            guest.Barred = You;
            guest.Sync.Enabled = true;
            Tick(players, 6);
            Assertions.Check(target.Asked.Count == 0 && target.SettingsSets == 0, "a barred actor keeps both ends untouched");
            guest.Barred = -1;
            guest.Plugin.TimingFails = true;
            Tick(players);
            Assertions.Check(target.Asked.Count == 0, "wait for playback control before adding the shared link");
            guest.Plugin.TimingFails = false;
            Tick(players);
            var remote = new SlappyLink(Other, You, 2, 0);
            Assertions.Check(target.On.SequenceEqual([remote]) && target.Timing.SequenceEqual([true]), "the link maps both members and the kind by name");
            Assertions.Check(target.Settings[Other] == """{"oralBob":true,"leftHandSpeed":83}""" &&
                target.Options.GetValueOrDefault((Other, You, 2)) == """{"length":0.5}""" && target.Crouches[You] == 2.12f,
                "hand motion, bobbing, local link options and crouch arrive without sound, measurements or globals");
            var sent = a.Wire!.Data;
            Tick(players, 24);
            Assertions.Check(target.Asked.Count == 1 && target.SettingsSets == 1 && a.Wire.Data == sent, "a steady link runs locally without restarting or streaming frames");

            b.Session.Send(SlappyPayload.Empty);
            Tick(players);
            Assertions.Check(a.Session.Dropped(DropReason.ControllerOnly) == 1, "only the controller may send movement");
            var refused = false;
            a.Wire.Refuse = kind => kind == "slappy" && !refused && (refused = true);
            source.Crouches[Other] = 1;
            source.Changes++;
            Tick(players, 7);
            Assertions.Check(refused && target.Crouches[You] == 1 && target.Asked.Count == 1, "a refused slider change retries without recreating the link");
            guest.Sync.Enabled = false;
            Tick(players);
            guest.Setup.Step();
            Assertions.Check(target.On.Count == 0 && target.Crouches[You] == 0.3f && target.Settings[Other] == """{"oralBob":false,"leftHandSpeed":25}""" &&
                target.Timing.SequenceEqual([true, false]), "opting out releases timing, settings, crouch and the imported link");
            target.On.Add(new(You, 210, 0, 0));
            guest.Sync.Enabled = true;
            Tick(players, 6);
            Assertions.Check(target.On.Count == 1 && target.On[0].Other == 210 && target.Crouches[You] == 0.3f, "a local link on either actor wins");
            target.On.Clear();
            Tick(players);
            Assertions.Check(target.On.SequenceEqual([remote]), "once both actors are free the link can start");
            b.Resolver.Map[(a.Me.Name, a.Me.World)] = 207;
            target.Settings[207] = target.Settings[You];
            Tick(players);
            Assertions.Check(target.On.SequenceEqual([remote with { Doer = 207 }]), "replacing a stand-in moves the link to its new actor");
            host.Posing = false;
            Tick(players);
            Assertions.Check(target.On.Count == 0, "controller leaving GPose withdraws movement");
            host.Posing = true;
            Tick(players);
            Assertions.Check(target.On.Count == 1, "returning to GPose shares current movement again");
            source.On.Clear();
            source.Changes++;
            Tick(players);
            Assertions.Check(target.On.Count == 0 && target.Crouches[You] == 0.3f, "the last link ending withdraws the setup");
            source.On.Add(link);
            source.Changes++;
            Tick(players);
            host.Sync.Enabled = false;
            Tick(players);
            Assertions.Check(target.On.Count == 0 && source.On.Count == 1, "controller opt-out leaves the controller's original link alone");
            host.Sync.Enabled = true;
            Tick(players, 6);
            Assertions.Check(target.On.Count == 1, "the controller can resume");
            a.Session.GiveControl(b.Session.You);
            Tick(players, 6);
            Assertions.Check(target.On.Count == 0 && source.On.Count == 1, "a handover clears the old controller's links before sharing");
            b.Session.Leave();
            Assertions.Check(!guest.Sync.Enabled, "the opt-in ends with the lobby");
            a.Session.Dispose();
            b.Session.Dispose();
        }

        private static void RefuseBadMovement()
        {
            var id = Guid.NewGuid();
            var bad = new SlappyPayload([new(id, Guid.NewGuid(), "Hold", "", "")], [new(id, 1, "{}")]);
            Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(bad)) == null, "a movement link cannot name a missing actor");
            Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new SlappyPayload([], [new(id, 3, "{}")]))) == null, "invalid crouch refused");
            Assertions.Check(TogetherCodec.Decode("""{"v":1,"k":"slappy","links":[null],"actors":[]}"""u8) == null, "malformed movement refused");
        }
    }
}
