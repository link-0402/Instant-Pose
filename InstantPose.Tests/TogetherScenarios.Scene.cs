using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together's scene sync (G1b, gpose-together-map section 3.10) on two and three sessions over the loopback relay, each with the real light,
/// prop, camera and bone link lists over fake games and fake whole states: the scene payloads' codec; a light, prop and camera made, changed and
/// deleted on one side and the other, their ids kept and the view not switched; nothing echoed back; the soft locks holding another player's change
/// and the newer-than-your-last rule; the whole states from the controller only; Follow off then on; an owner leaving; the join snapshot in
/// chunks under the frame limit, the newcomer keeping and publishing its own; a bone-linked light whose actor can't be found here; and changes
/// waiting while the game isn't ready, GPose's end no delete.
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunScene()
    {
        Scenarios.Run(SceneCodec);
        Scenarios.Run(SceneLightScale);
        Scenarios.Run(SceneRoundTrip);
        Scenarios.Run(SceneMinionCopies);
        Scenarios.Run(SceneNoEcho);
        Scenarios.Run(SceneLocksDeferNewer);
        Scenarios.Run(SceneControllerOnlyStates);
        Scenarios.Run(SceneFogCodec);
        Scenarios.Run(SceneFogFollows);
        Scenarios.Run(SceneRevertsOwnStates);
        Scenarios.Run(SceneFollowOffOn);
        Scenarios.Run(SceneOwnerLeaves);
        Scenarios.Run(SceneJoinSnapshot);
        Scenarios.Run(SceneBoneLinkUnresolvable);
        Scenarios.Run(SceneApplyWaitsNotReady);
        Scenarios.Run(SceneCameraCurrentWaits);
        Scenarios.Run(SceneSyncRules);
        Scenarios.Run(ChangesSaidBefore);
        Scenarios.Run(SceneSnapshotRequest);
        Scenarios.Run(SceneBaselineSameFrame);
        Scenarios.Run(SceneSendAnswered);
        Scenarios.Run(SceneAnswersByRef);
        Scenarios.Run(SceneCameraDeleteAfterSwitch);
        Scenarios.Run(SceneCameraDeleteReplaced);
        Scenarios.Run(SceneCameraDeleteOtherLobby);
        Scenarios.Run(SceneCameraChangeAfterSwitch);
        Scenarios.Run(SceneCameraViewFollows);
        Scenarios.Run(SceneCameraLockedViewWaits);
        Scenarios.Run(SceneEarlyPayloadsHeld);
        Scenarios.Run(SceneEarlyPayloadsBounded);
        Scenarios.Run(SceneRejoinKeepsIds);
        Scenarios.Run(SceneRejoinAfterGPose);
        Scenarios.Run(OwnSceneAfterGPose);
        Scenarios.Run(SceneStartSeesGPoseEnd);
        Scenarios.Run(SceneOtherLobbyFresh);
        Scenarios.Run(SceneControllerFollowOff);
        Scenarios.Run(SceneRetriesSpaced);
        Scenarios.Run(SceneRateLimitedResent);
        Scenarios.Run(SceneShaderLightsState);
        Scenarios.Run(SceneShaderLightsFollow);
        Scenarios.Run(SceneSnapshotOneAtATime);
        Scenarios.Run(SceneTheirsBounded);
        Scenarios.Run(SceneDeletesBounded);
        Scenarios.Run(SceneStatePastFloat);
        Scenarios.Run(CraftedPayloadsRefused);
        Scenarios.Run(CraftedFrameKeepsTheTick);
        Scenarios.Run(CraftedRecordKeepsSnapshots);
        Scenarios.Run(CraftedSnapshotEntries);
        Scenarios.Run(SnapshotSeqsBounded);
        Scenarios.Run(BonesBounded);
        Scenarios.Run(OffsetsBounded);
        Scenarios.Run(ClaimsBounded);
    }

    /// <summary>A game holding lights by address.</summary>
    sealed class SceneLightGame : ILightGame
    {
        public readonly Dictionary<nint, LightValues> Live = [];
        private nint next = 0x1000;
        public bool InGPose { get; set; } = true;
        public bool Unloading => false;
        public FreePose? CameraPose { get; set; } = new(new Vector3(1, 2, 3), 0.7f, -0.3f);

        public (nint Address, string? Problem) Create(LightValues values, LightFields fields)
        {
            next += 0x100;
            Live[next] = default(LightValues).With(values, fields);
            return (next, null);
        }

        public bool Alive(nint address) => Live.ContainsKey(address);

        public LightRead? Read(nint address) => Live.TryGetValue(address, out var values) ? new LightRead(values, 0, true) : null;

        public bool Write(nint address, LightValues values, LightFields fields)
        {
            if (!Live.TryGetValue(address, out var now))
                return false;
            Live[address] = now.With(values, fields);
            return true;
        }

        public bool SetVisible(nint address, bool visible) => Live.ContainsKey(address);

        public void Destroy(nint address) => Live.Remove(address);

        public nint CameraSlot(int index) => 0;

        public string? CameraLightOff(int index, CameraLightMethod method) => null;

        public WorldWalk WalkWorld() => new([], 0, 0, false);

        public bool SetWorldVisible(nint address, bool visible) => false;

        public bool FileExists(string path) => false;

        public string? TextureUnavailable => null;

        public string? SetTexture(nint address, string path) => "No textures here.";

        public bool ClearTexture(nint address) => Live.ContainsKey(address);

        public LightTextureRead? ReadTexture(nint address) => null;
    }

    /// <summary>A game holding props by address.</summary>
    sealed class ScenePropGame : IPropGame
    {
        public readonly Dictionary<nint, ActorTransform> Live = [];
        private nint next = 0x9000;
        public bool InGPose { get; set; } = true;
        public bool Unloading => false;
        public Vector3? YourSpot { get; set; } = new Vector3(1, 0, 1);
        public Vector3? CameraSpot { get; set; } = new Vector3(5, 1, 5);

        public (nint Address, string? Problem) Create(PropModel model, byte stain0, byte stain1, ActorTransform transform)
        {
            next += 0x100;
            Live[next] = transform;
            return (next, null);
        }

        public bool Alive(nint address) => Live.ContainsKey(address);

        public bool SetTransform(nint address, ActorTransform transform)
        {
            if (!Live.ContainsKey(address))
                return false;
            Live[address] = transform;
            return true;
        }

        public bool Reload(nint address, PropModel model, byte stain0, byte stain1, ActorTransform transform, bool hidden) => Live.ContainsKey(address);

        public bool SetHidden(nint address, bool hidden) => Live.ContainsKey(address);

        public void Destroy(nint address) => Live.Remove(address);

        public PropRead? Read(nint address) => Live.TryGetValue(address, out var transform) ? new PropRead(new PropModel(9001, 269, 1), 0, 0, 0, transform) : null;
    }

    /// <summary>Your character (201) and the stand-in at 202 tracked, each one's every bone at a place of its own, moved by <see cref="Shift"/>.</summary>
    sealed class SceneBones : IBoneLinkGame
    {
        public readonly HashSet<ActorId> Actors = [SceneRig.Actor(You), SceneRig.Actor(Other)];
        public Vector3 Shift;
        public bool InGPose { get; set; } = true;

        public bool Tracked(ActorId actor) => Actors.Contains(actor);

        public WorldPlace? Bone(ActorId actor, string bone) =>
            Actors.Contains(actor) ? new WorldPlace(new Vector3(actor.ObjectIndex - 200, 1, 0) + Shift, Quaternion.Identity) : null;
    }

    /// <summary>The controller's whole states as a game would hold them: each kind's JSON now, taken whole on an apply, deferred while not <see cref="Ready"/>.</summary>
    sealed class FakeStates : ISceneStates
    {
        public readonly Dictionary<string, JsonObject> Now = new(StringComparer.Ordinal)
        {
            ["env"] = EnvironmentRecords.Write(new EnvironmentRecord(null, null, [], false)),
            ["fog"] = SceneStates.Write(new FogState(HeightFogSettings.Default)),
            ["void"] = SceneStates.Write(new VoidState(false)),
            ["studio"] = SceneStates.Write(new StudioState(null, new Dictionary<string, string>(), false)),
            ["stage"] = SceneStates.Write(new StageState(null, 30, false, null)),
            ["fxlights"] = SceneStates.WriteShaderLights(ShaderLightsSettings.Default),
        };

        /// <summary>Set: the shader lights held as the effects controller holds them, read and applied as TogetherStates does, in place of <see cref="Now"/>'s.</summary>
        public ShaderLightsSettings? ShaderLights;

        public readonly List<string> Applies = [];
        public bool Ready = true;
        public bool Refuse;
        public int Tries;
        public int Forgets;

        public void Forget() => Forgets++;

        public JsonObject? Read(string kind) =>
            kind == "fxlights" && ShaderLights is { } lights ? SceneStates.WriteShaderLights(lights) :
            Now.TryGetValue(kind, out var state) ? (JsonObject)state.DeepClone() : null;

        public ApplyResult Apply(string kind, JsonObject state)
        {
            if (!Ready)
                return ApplyResult.Deferred;
            Tries++;
            if (Refuse)
                return ApplyResult.Failed;
            if (kind == "fxlights" && ShaderLights is { } own)
                ShaderLights = (SceneStates.ReadShaderLights(state, own.DebugView) ?? own).Sanitize();
            else
                Now[kind] = (JsonObject)state.DeepClone();
            Applies.Add(kind);
            return ApplyResult.Applied;
        }

        public string Text(string kind) => Now[kind].ToJsonString();
    }

    sealed class NoSwitches : ICameraSwitches
    {
        public void Apply(CameraPlan plan)
        {
        }
    }

    /// <summary>One player's scene: the real lists over fake games, the adapter on them, and the sync on the player's ids and clock.</summary>
    sealed class SceneRig
    {
        public readonly SceneLightGame LightGame = new();
        public readonly ScenePropGame PropGame = new();
        public readonly SceneBones BoneGame = new();
        public readonly CameraScenarios.FakeGame CameraGame = new();
        public readonly List<string> Warnings = [];
        public readonly LightList Lights;
        public readonly PropSpawns Props;
        public readonly BoneLinkList Links;
        public readonly CameraList Cameras;
        public readonly FakeStates States = new();
        public readonly SceneObjects Objects;
        public readonly SceneSync Sync;
        public bool Busy;
        /// <summary>Hears of each change from the lobby right before it, as the scene's undo does.</summary>
        public Action? Changing;

        public SceneRig(SyncIds ids, Func<long> clock, Action<string> log, ISceneActors? actors = null, Func<int, bool>? owned = null, Func<Guid, bool>? returning = null)
        {
            Lights = new LightList(LightGame, Warnings.Add);
            Props = new PropSpawns(PropGame, Warnings.Add);
            Links = new BoneLinkList(BoneGame, Lights, Props, Warnings.Add);
            var baseline = new CameraBaseline(CameraGame);
            baseline.Take();
            Cameras = new CameraList(new CameraControl(CameraGame, baseline, new NoSwitches()));
            Objects = new SceneObjects(Lights, Props, Cameras, Links, () => InGPose, () => Busy,
                actor => ids.LinkId(actor.ObjectIndex, actor.ObjectIndex == You || owned?.Invoke(actor.ObjectIndex) == true),
                id => ids.LinkActor(id) is { } index && BoneGame.Tracked(Actor(index)) ? Actor(index) : null, actors, returning, () => Changing?.Invoke());
            Sync = new SceneSync(Objects, States, clock, log, () => Changing?.Invoke());
        }

        public static ActorId Actor(int objectIndex) => new(objectIndex, 0x10000 + objectIndex);

        public bool InGPose { get; private set; } = true;

        /// <summary>GPose ends as PoseSession ends it: the links cleared, every light and prop destroyed, the cameras cleared.</summary>
        public void EndGPose()
        {
            Links.Clear();
            Lights.DeleteAll();
            Props.DeleteAll();
            Cameras.Clear();
            InGPose = LightGame.InGPose = PropGame.InGPose = BoneGame.InGPose = false;
        }

        public void StartGPose() => InGPose = LightGame.InGPose = PropGame.InGPose = BoneGame.InGPose = true;

        public int AddLight()
        {
            var (light, problem) = Lights.Add((uint)LightShapeId.SpotLight);
            return light?.Id ?? throw new InvalidOperationException(problem);
        }

        public int AddProp()
        {
            var (prop, problem) = Props.Add(new PropModel(9001, 269, 1));
            return prop?.Id ?? throw new InvalidOperationException(problem);
        }

        public int AddCamera()
        {
            if (Cameras.Create() is { } problem)
                throw new InvalidOperationException(problem);
            return Cameras.Current.Id;
        }

        public float Range(int light) => Lights.Read(light)!.Value.Values.Range;

        public void SetRange(int light, float range) => Lights.Set(light, default(LightValues) with { Range = range }, LightFields.Range);

        /// <summary>The one light here with the sync id, by its list id.</summary>
        public int LightOf(Guid id) => Sync.LocalOf(id) ?? throw new InvalidOperationException($"no light {id} here");
    }

    static Player[] SceneLobby(int count, LoopbackRelay? relay = null)
    {
        relay ??= new LoopbackRelay(() => Epoch);
        var names = new[] { "Ada", "Bea", "Cid" };
        return Lobby(relay, [.. Enumerable.Range(0, count).Select(i => new Player(relay, names[i], i + 1, scene: true))]);
    }

    static SceneRig Rig(this Player player) => player.Scene!;

    static void SceneCodec()
    {
        var rig = new SceneRig(new SyncIds(new Resolver()), () => 0, _ => { });
        var light = rig.Objects.Read(SceneKind.Light, rig.AddLight())!;
        var prop = rig.Objects.Read(SceneKind.Prop, rig.AddProp())!;
        var camera = rig.Objects.Read(SceneKind.Camera, rig.AddCamera())!;
        var id = Guid.NewGuid();
        var json = Encoding.UTF8.GetString(TogetherCodec.Encode(new ScenePayload(SceneKind.Light, id, false, 3, light)));
        Assertions.Check(json.StartsWith($$"""{"v":1,"k":"light","id":"{{id:D}}","op":"set","owner":3,"rec":{""", StringComparison.Ordinal),
            $"the wire shape: v, k, id, op, owner, rec ({json[..Math.Min(json.Length, 90)]})");
        var all = true;
        foreach (var (kind, record) in new[] { (SceneKind.Light, light), (SceneKind.Prop, prop), (SceneKind.Camera, camera) })
            all &= TogetherCodec.Decode(TogetherCodec.Encode(new ScenePayload(kind, id, false, 3, record))) is ScenePayload { Delete: false, Owner: 3 } back &&
                   back.Object == kind && back.Id == id && back.Record!.ToJsonString() == record.ToJsonString() && back.Kind == SceneKinds.Name(kind);
        Assertions.Check(all, "a light, a prop and a camera round-trip: kind, id, owner, the record to the same JSON");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new ScenePayload(SceneKind.Prop, id, true, 2, null))) is ScenePayload { Object: SceneKind.Prop, Delete: true, Owner: 2, Record: null } gone &&
                         gone.Id == id, "a delete round-trips with no record");
        var state = SceneStates.Write(new StageState("tt777", 42.5f, true, [3, 1], new Vector3(1.5f, -2, 300)));
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new StatePayload("stage", state))) is StatePayload { StateKind: "stage" } stage &&
                         SceneStates.ReadStage(stage.State) is { Id: "tt777", Radius: 42.5f, Sky: true, Layers: [1, 3] } readStage && readStage.At == new Vector3(1.5f, -2, 300) &&
                         TogetherCodec.Decode(TogetherCodec.Encode(new StatePayload("studio", SceneStates.Write(new StudioState("Paper", new Dictionary<string, string> { ["Backdrop"] = "Blue" }, true, new Vector3(4, 0, -9), 0.75f))))) is
                             StatePayload { State: var studio } && SceneStates.ReadStudio(studio) is { Layout: "Paper", Lights: true, Yaw: 0.75f } read && read.Choices["Backdrop"] == "Blue" && read.At == new Vector3(4, 0, -9),
            "a stage and a studio state round-trip, with the place they stand at");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new SnapPayload(id, 1, 2, "part \"two\" é"))) is SnapPayload { Index: 1, Count: 2, Data: "part \"two\" é" } snap &&
                         snap.Id == id, "a snapshot chunk round-trips");

        var anchored = (JsonObject)camera.DeepClone();
        anchored["Anchor"] = "Target";
        var brokenLight = (JsonObject)light.DeepClone();
        brokenLight.Remove("Range");
        Assertions.Check(TogetherCodec.Decode("""{"v":1,"k":"light"}"""u8) == null &&
                         TogetherCodec.Decode(TogetherCodec.Encode(new ScenePayload(SceneKind.Camera, id, false, 1, anchored))) == null &&
                         TogetherCodec.Decode(TogetherCodec.Encode(new ScenePayload(SceneKind.Light, id, false, 1, brokenLight))) == null &&
                         TogetherCodec.Decode(Encoding.UTF8.GetBytes($$"""{"v":1,"k":"prop","id":"{{id}}","op":"set","owner":1}""")) == null &&
                         TogetherCodec.Decode(Encoding.UTF8.GetBytes($$"""{"v":1,"k":"prop","id":"x","op":"del","owner":1}""")) == null,
            "refused: a scene kind with nothing, a camera anchored to a target, a light missing a value, a set with no record, a bad id");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new SnapPayload(id, 2, 2, "x"))) == null &&
                         TogetherCodec.Decode(TogetherCodec.Encode(new SnapPayload(id, 0, TogetherCodec.MaxSnapChunks + 1, "x"))) == null &&
                         TogetherCodec.Decode("""{"v":1,"k":"void","s":{"On":1}}"""u8) == null &&
                         TogetherCodec.Decode("""{"v":1,"k":"env","s":{"Version":99}}"""u8) == null &&
                         TogetherCodec.Decode("""{"v":1,"k":"stage","s":{"Id":null,"Radius":5,"Sky":false,"Layers":[1.5]}}"""u8) == null,
            "refused: a chunk index past its count, too many chunks, a void that isn't true or false, an environment it can't read, a layer that isn't whole");
    }

    /// <summary>
    /// A light's scale and fixture in its scene record (L1): read from the light, made and changed on another member's side with them; a record
    /// from a member before the scale (no Scale, no Fixture) makes or sets the light at 1 by 1 with no fixture.
    /// </summary>
    static void SceneLightScale()
    {
        var a = new SceneRig(new SyncIds(new Resolver()), () => 0, _ => { });
        var b = new SceneRig(new SyncIds(new Resolver()), () => 0, _ => { });
        var strip = a.Lights.Add(LightFixtures.Find("Strip softbox")!).Light!;
        var record = a.Objects.Read(SceneKind.Light, strip.Id)!;
        Assertions.Check(record[LightRecords.ScaleKey] is JsonArray { Count: 2 } scale && (float)scale[0]! == 0.3f && (float)scale[1]! == 1.6f &&
                         (string?)record[LightRecords.FixtureKey] == "Strip softbox", "read: the light's scale and fixture in its record");
        Assertions.Check(b.Objects.Apply(SceneKind.Light, null, record, out var made) == ApplyResult.Applied &&
                         b.Lights.Read(made)!.Value.Values.Scale == new Vector2(0.3f, 1.6f) && b.Lights.Find(made) is { Fixture: "Strip softbox" },
            "made on the other side with the scale and the fixture");
        Assertions.Check(b.Objects.Read(SceneKind.Light, made)!.ToJsonString() == record.ToJsonString(), "read back there as sent: nothing to echo");

        var old = (JsonObject)record.DeepClone();
        old.Remove(LightRecords.ScaleKey);
        old.Remove(LightRecords.FixtureKey);
        old["Intensity"] = 0.75f;
        Assertions.Check(b.Objects.Apply(SceneKind.Light, made, old, out var same) == ApplyResult.Applied && same == made &&
                         b.Lights.Read(made)!.Value.Values is { Intensity: 0.75f } changed && changed.Scale == new Vector2(0.3f, 1.6f) && b.Lights.Find(made) is { Fixture: null },
            "changed by a member from before the scale: the change taken, the light's own 0.3 x 1.6 kept (not 1 by 1), no fixture, the same light");
        Assertions.Check(b.Objects.Apply(SceneKind.Light, null, old, out var fresh) == ApplyResult.Applied && b.Lights.Read(fresh)!.Value.Values.Scale == Vector2.One,
            "made from such a record: 1 by 1");
        var renamed = (JsonObject)old.DeepClone();
        renamed["Name"] = "Rim";
        Assertions.Check(b.Objects.Apply(SceneKind.Light, made, renamed, out var remade) == ApplyResult.Applied && b.Lights.Find(remade) is { Label: "Rim" } &&
                         b.Lights.Read(remade)!.Value.Values.Scale == new Vector2(0.3f, 1.6f), "renamed by such a member: made again with the light's scale");
        var sizedRecord = (JsonObject)renamed.DeepClone();
        sizedRecord[LightRecords.ScaleKey] = new JsonArray(2f, 0.5f);
        Assertions.Check(b.Objects.Apply(SceneKind.Light, remade, sizedRecord, out var sized) == ApplyResult.Applied && sized == remade &&
                         b.Lights.Read(remade)!.Value.Values.Scale == new Vector2(2f, 0.5f), "a record with the scale writes it as before");
        var tooBig = (JsonObject)sizedRecord.DeepClone();
        tooBig[LightRecords.ScaleKey] = new JsonArray(25f, 1f);
        Assertions.Check(b.Objects.Apply(SceneKind.Light, remade, tooBig, out _) == ApplyResult.Failed && b.Lights.Read(remade)!.Value.Values.Scale == new Vector2(2f, 0.5f),
            "a record with a scale past 20 is refused, the light left as it is");
    }

    static void SceneMinionCopies()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0].Rig(), players[1].Rig());
        var choice = MinionPropScenarios.Room;
        var first = a.Props.Add(default, minion: choice).Prop!;
        var second = a.Props.Duplicate(first.Id).Prop!;
        var moved = first.Transform with { Position = new Vector3(7, 1, 3) };
        a.Props.SetTransform(second.Id, moved);
        Tick(players, 15);
        var remote = b.Props.Views.Single(prop => prop.Label == second.Label);
        b.Props.Step();
        Assertions.Check(remote.Minion == choice && remote.Transform == moved && b.Props.Count == 2 && b.Props.Find(remote.Id)?.Problem != null &&
            b.PropGame.Live.Count == 0, "two copies sync independently even when the recipient has no minion backend");
        var changed = choice with { Options = [1, 3] };
        b.Props.SetOptions(remote.Id, changed);
        b.Props.SetHidden(remote.Id, true);
        Tick(players, 15);
        Assertions.Check(a.Props.Find(second.Id) is { Hidden: true } updated && updated.Minion == changed && updated.Transform == moved &&
            a.Props.Find(first.Id)?.Minion == choice, "a peer changes only one copy's options and visibility, with its id and placement intact");
        a.Props.Delete(first.Id);
        Tick(players, 15);
        Assertions.Check(b.Props.Views.Single().Id == remote.Id && b.Props.Find(remote.Id)?.Minion == changed,
            "deleting the original leaves the other copy on both clients");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void SceneRoundTrip()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        var light = a.Rig().AddLight();
        var prop = a.Rig().AddProp();
        var camera = a.Rig().AddCamera();
        Tick(players, 5);
        var ids = SceneKindsAll.ToDictionary(kind => kind, kind => a.Rig().Sync.Owners(kind).Keys.Single());
        Assertions.Check(SceneKindsAll.All(kind => b.Rig().Sync.Owners(kind) is { Count: 1 } owners && owners.Single().Key == ids[kind] && owners.Single().Value == a.Session.You),
            "made: each object reached the other with the sender's id, owned by the sender");
        Assertions.Check(b.Rig().Lights.Views.Count == 1 && b.Rig().Props.Views.Count == 1 && b.Rig().Cameras.Cameras.Count == 2,
            "made: a light, a prop and a camera entry on the other side");
        Assertions.Check(b.Rig().Cameras.Current.Kind == CameraKind.Default && b.Rig().Cameras.Find(b.Rig().Sync.LocalOf(ids[SceneKind.Camera])!.Value)!.Name == a.Rig().Cameras.Find(camera)!.Name,
            "made: the camera is listed with its name, the other's view not switched to it");
        var (bLight, bProp, bCamera) = (b.Rig().LightOf(ids[SceneKind.Light]), b.Rig().Sync.LocalOf(ids[SceneKind.Prop])!.Value, b.Rig().Sync.LocalOf(ids[SceneKind.Camera])!.Value);

        a.Rig().SetRange(light, 7.5f);
        var moved = new ActorTransform(new Vector3(4, 0.5f, -2), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1), new Vector3(2));
        a.Rig().Props.SetTransform(prop, moved);
        a.Rig().Cameras.Rename(camera, "Wide");
        Tick(players, 5);
        Assertions.Check(b.Rig().Range(bLight) == 7.5f && b.Rig().Props.Find(bProp)!.Transform == moved && b.Rig().Cameras.Find(bCamera)!.Name == "Wide",
            "changed: the light's range, the prop's place and the camera's name reached the other");
        Assertions.Check(b.Rig().LightOf(ids[SceneKind.Light]) == bLight && b.Rig().Sync.LocalOf(ids[SceneKind.Prop]) == bProp && b.Rig().Sync.LocalOf(ids[SceneKind.Camera]) == bCamera &&
                         b.Rig().Lights.Views.Count == 1, "changed: the same objects changed in place, not made again");

        // The maker's lock from its change gone first (a second idle), else this waits behind it.
        Tick(players, 10);
        b.Rig().SetRange(bLight, 2);
        Tick(players, 5);
        Assertions.Check(a.Rig().Range(light) == 2 && a.Rig().Sync.Owners(SceneKind.Light)[ids[SceneKind.Light]] == a.Session.You,
            "changed by the other: anyone may change it, the owner stays");

        a.Rig().Lights.Delete(light);
        a.Rig().Props.Delete(prop);
        a.Rig().Cameras.Delete(camera);
        // The other's lock from its change holds the light's delete back for the rest of its second.
        Tick(players, 15);
        Assertions.Check(b.Rig().Lights.Views.Count == 0 && b.Rig().Props.Views.Count == 0 && b.Rig().Cameras.Cameras.Count == 1 &&
                         SceneKindsAll.All(kind => b.Rig().Sync.Count(kind) == 0 && a.Rig().Sync.Count(kind) == 0),
            "deleted: gone on the other side and from both tables");
        Assertions.Check(b.Session.Locks.Count == 0 && a.Session.Locks.Count == 0, "deleted: no lock left behind");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static readonly SceneKind[] SceneKindsAll = [SceneKind.Light, SceneKind.Prop, SceneKind.Camera];

    static void SceneNoEcho()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        Tick(players, 15);
        var (aSent, bSent) = (a.Wire!.Data, b.Wire!.Data);
        var light = a.Rig().AddLight();
        Tick(players, 20);
        Assertions.Check(b.Rig().Lights.Views.Count == 1 && b.Wire.Data == bSent && b.Rig().Sync.Locked == 0,
            $"applied on the other side, which sent nothing back and took no lock ({b.Wire.Data - bSent} frames)");
        Assertions.Check(a.Wire.Data - aSent == 3 && a.Rig().Sync.Locked == 0 && b.Session.Locks.Count == 0,
            $"the maker sent the lock, the light and, a second later, the lock back: 3 frames ({a.Wire.Data - aSent})");
        (aSent, bSent) = (a.Wire.Data, b.Wire.Data);
        b.Rig().SetRange(b.Rig().Lights.Views.Single().Id, 3);
        Tick(players, 20);
        Assertions.Check(a.Rig().Range(light) == 3 && a.Wire.Data == aSent && b.Wire.Data - bSent == 3,
            $"the other way too: applied, nothing back ({a.Wire.Data - aSent} frames from the maker)");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void SceneLocksDeferNewer()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        var light = a.Rig().AddLight();
        Tick(players, 15);
        var id = a.Rig().Sync.Owners(SceneKind.Light).Keys.Single();
        var bLight = b.Rig().LightOf(id);

        // A newer change while you hold the lock: it waits, then lands.
        a.Rig().SetRange(light, 3);
        Tick(players, 2);
        Assertions.Check(b.Rig().Range(bLight) == 3 && b.Session.Locks.ContainsKey(id.ToString("D")), "newer: the other has the change and sees the lock");
        b.Rig().SetRange(bLight, 5);
        Tick(players, 2);
        Assertions.Check(a.Rig().Range(light) == 3 && a.Rig().Sync.Pending == 1 && a.Rig().Sync.Locked == 1,
            "newer: while the lock holds, the other's change waits");
        Tick(players, 12);
        Assertions.Check(a.Rig().Range(light) == 5 && b.Rig().Range(bLight) == 5 && a.Rig().Sync.Pending == 0,
            "newer: the lock given back, the other's later change lands; both show it");

        // Both change at once with the frames truly crossing: the other side sends before it has read this side's frame (held in flight).
        // Every client ends on the frame the relay stamped last.
        Tick(players, 12);
        b.Wire!.Paused = true;
        a.Rig().SetRange(light, 8);
        b.Rig().SetRange(bLight, 9);
        Tick(players, 1);
        b.Wire.Paused = false;
        Tick(players, 2);
        Assertions.Check(a.Rig().Range(light) == 8 && a.Rig().Sync.Pending == 1, "crossing: the other's change waits behind the lock");
        Tick(players, 15);
        Assertions.Check(a.Rig().Range(light) == 9 && b.Rig().Range(bLight) == 9 && a.Rig().Sync.Pending == 0 && b.Rig().Sync.Pending == 0 &&
                         a.Rig().Sync.SeqOf(id) == b.Rig().Sync.SeqOf(id),
            $"crossing in flight: both end on the frame the relay stamped last, with its seq; no split ({a.Rig().Range(light)} / {b.Rig().Range(bLight)})");

        // The same the other way round: this side's frame stamped last.
        Tick(players, 12);
        a.Wire!.Paused = true;
        b.Rig().SetRange(bLight, 4);
        a.Rig().SetRange(light, 6);
        Tick([b, a], 1);
        a.Wire.Paused = false;
        Tick(players, 20);
        Assertions.Check(a.Rig().Range(light) == 6 && b.Rig().Range(bLight) == 6 && a.Rig().Sync.SeqOf(id) == b.Rig().Sync.SeqOf(id),
            $"crossing the other way: both end on the later frame ({a.Rig().Range(light)} / {b.Rig().Range(bLight)})");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void SceneControllerOnlyStates()
    {
        var players = SceneLobby(3);
        var (a, b, c) = (players[0], players[1], players[2]);
        Tick(players, 5);
        var before = c.Rig().States.Text("void");
        b.Rig().States.Now["void"] = SceneStates.Write(new VoidState(true));
        Tick(players, 5);
        Assertions.Check(a.Rig().States.Text("void") == before && c.Rig().States.Text("void") == before && a.Rig().Sync.Latest("void") is { } kept &&
                         SceneStates.ReadVoid(kept) is { On: false }, "a member without the role changing its own void mode sends nothing");
        Assertions.Check(b.Rig().States.Text("void") == before && b.Rig().Sync.Reverted == 1 && a.Rig().Sync.Reverted == 0 && c.Rig().Sync.Reverted == 0,
            $"and, following, its own void mode is put back to the lobby's ({b.Rig().Sync.Reverted} put back)");
        b.Session.Send(new StatePayload("void", SceneStates.Write(new VoidState(true))));
        Tick(players, 3);
        Assertions.Check(a.Session.Dropped(DropReason.ControllerOnly) == 1 && c.Session.Dropped(DropReason.ControllerOnly) == 1 && c.Rig().States.Text("void") == before,
            "a void state sent by a member without the role anyway: dropped by both others");
        a.Rig().States.Now["env"] = EnvironmentRecords.Write(new EnvironmentRecord(null, 3, [], false));
        a.Rig().States.Now["stage"] = SceneStates.Write(new StageState("tt777", 25, true, [0, 2]));
        Tick(players, 5);
        Assertions.Check(b.Rig().States.Text("env") == a.Rig().States.Text("env") && c.Rig().States.Text("env") == a.Rig().States.Text("env") &&
                         b.Rig().States.Text("stage") == a.Rig().States.Text("stage") && c.Rig().States.Text("stage") == a.Rig().States.Text("stage"),
            "the controller's environment and stage reach both members");
        Assertions.Check(b.Rig().States.Text("void") == before && b.Rig().Sync.Reverted == 1,
            "the void mode put back stays the lobby's; the controller's other states applied over it put nothing back");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static ShaderLightItem ShaderLight(int i) => new()
    {
        Id = $"light{i:00}", Name = $"Shader Light {i}", Type = (ShaderLightType)(i % 3), Position = new Vector3(100.25f + i, 2.5f, -300.75f - i),
        Direction = Vector3.Normalize(new Vector3(0.3f, -0.4f, -0.8f)), Color = new Vector3(1, 0.8f, 0.6f), Intensity = 4.5f, Range = 9, CastShadows = i % 2 == 0,
    };

    static ShaderLightsSettings ShaderLightsOn(int count) => ShaderLightsSettings.Default with
    {
        Enabled = true, IncludeNativeLights = true, GlobalIntensity = 1.2f, Lights = [.. Enumerable.Range(1, count).Select(ShaderLight)],
    };

    /// <summary>
    /// The shader lights' state (<c>fxlights</c>): written as an effects record holds them, its debug view the default and off always the default
    /// state; round-trips through the codec and reads back with the reader's own debug view; a state the reader refuses is no payload; and
    /// 24 lights fit one payload and one snapshot chunk, which a newcomer applies.
    /// </summary>
    static void SceneShaderLightsState()
    {
        var full = ShaderLightsOn(ShaderLightsSettings.MaxLights) with { DebugView = ShaderLightDebugView.ShadowsOnly };
        var state = SceneStates.WriteShaderLights(full);
        Assertions.Check(state["DebugView"]!.GetValue<string>() == "Final" && state["Lights"] is JsonArray { Count: ShaderLightsSettings.MaxLights } &&
                         SceneStates.WriteShaderLights(full with { Enabled = false }).ToJsonString() == SceneStates.WriteShaderLights(ShaderLightsSettings.Default).ToJsonString(),
            "written: every light, the debug view as its default; off is the default state, whatever lights were kept");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new StatePayload("fxlights", state))) is StatePayload { StateKind: "fxlights" } back &&
                         back.State.ToJsonString() == state.ToJsonString() && SceneStates.ReadShaderLights(back.State, ShaderLightDebugView.LightingOnly) is
                             { Enabled: true, IncludeNativeLights: true, DebugView: ShaderLightDebugView.LightingOnly } read &&
                         read.Lights.Length == ShaderLightsSettings.MaxLights && read.Lights[23].Position == full.Lights[23].Position && read.Lights[23].Id == "light24" &&
                         read.Lights[22].Type == full.Lights[22].Type && read.Lights[22].CastShadows == full.Lights[22].CastShadows,
            "round-trips through the codec, the lights at their world places; read back with the reader's own debug view");
        Assertions.Check(TogetherCodec.Decode("""{"v":1,"k":"fxlights","s":{"DebugView":"Sparkle"}}"""u8) == null &&
                         TogetherCodec.Decode("""{"v":1,"k":"fxlights","s":{"Lights":[1]}}"""u8) == null &&
                         TogetherCodec.Decode("""{"v":1,"k":"fxlights","s":{"GlobalIntensity":"bright"}}"""u8) == null &&
                         TogetherCodec.Decode("""{"v":1,"k":"fxlights","s":[]}"""u8) == null &&
                         TogetherCodec.ControllerOnly.Contains("fxlights") && SceneKinds.States.Contains("fxlights"),
            "refused: an unknown debug view, a light that isn't an object, a value that isn't a number, a state that isn't an object; a controller-only state kind");
        var bytes = TogetherCodec.Encode(new StatePayload("fxlights", state)).Length;
        Assertions.Check(bytes < SceneSync.MaxSnapBytes, $"24 lights in one payload: {bytes} bytes, under {SceneSync.MaxSnapBytes}");

        long now = 0;
        var holderStates = new FakeStates { ShaderLights = full };
        var holder = new SceneSync(new StubScene(), holderStates, () => now);
        holder.Start(1, 1, false);
        now += 200;
        var sent = holder.Take(1).Where(due => due.Payload is StatePayload).ToList();
        foreach (var first in sent)
            first.Sent!(50);
        var chunks = holder.Snapshot(2);
        Assertions.Check(sent.Count == SceneKinds.States.Length && chunks.Count == 1 &&
                         chunks.All(chunk => TogetherCodec.Encode(chunk.Payload).Length <= SceneSync.MaxSnapBytes),
            $"the controller's states, 24 shader lights among them, in one snapshot chunk ({chunks.Count})");
        var newStates = new FakeStates { ShaderLights = ShaderLightsSettings.Default with { DebugView = ShaderLightDebugView.LightingOnly } };
        var newcomer = new SceneSync(new StubScene(), newStates, () => now);
        newcomer.Start(2, 1, true);
        foreach (var chunk in chunks)
            newcomer.Receive((SnapPayload)chunk.Payload, SnapSeq, [1, 2]);
        newcomer.Tick(1);
        Assertions.Check(newStates.ShaderLights is { Enabled: true, DebugView: ShaderLightDebugView.LightingOnly, Lights.Length: ShaderLightsSettings.MaxLights } &&
                         newcomer.Latest("fxlights")!.ToJsonString() == state.ToJsonString() && newcomer.Pending == 0,
            "the newcomer applies them from the snapshot, keeping its own debug view");
    }

    /// <summary>
    /// The shader lights in a lobby of three: the controller's reach both members, each keeping its own debug view (a change of it is no change
    /// of the lobby's, never put back); turned off, they go off everywhere; sent by a member without the role, dropped; a member's own change
    /// put back to the lobby's.
    /// </summary>
    static void SceneShaderLightsFollow()
    {
        var players = SceneLobby(3);
        var (a, b, c) = (players[0], players[1], players[2]);
        foreach (var player in players)
            player.Rig().States.ShaderLights = ShaderLightsSettings.Default;
        c.Rig().States.ShaderLights = ShaderLightsSettings.Default with { DebugView = ShaderLightDebugView.ShadowsOnly };
        Tick(players, 5);
        a.Rig().States.ShaderLights = ShaderLightsOn(2) with { DebugView = ShaderLightDebugView.LightingOnly };
        Tick(players, 5);
        var (aLights, bLights, cLights) = (a.Rig().States.ShaderLights!, b.Rig().States.ShaderLights!, c.Rig().States.ShaderLights!);
        Assertions.Check(bLights is { Enabled: true, Lights.Length: 2 } && cLights is { Enabled: true, Lights.Length: 2 } &&
                         bLights.Lights[1].Position == aLights.Lights[1].Position && cLights.Lights[0].Color == aLights.Lights[0].Color && bLights.GlobalIntensity == aLights.GlobalIntensity,
            "the controller's shader lights reach both members, at the same world places");
        Assertions.Check(bLights.DebugView == ShaderLightDebugView.Final && cLights.DebugView == ShaderLightDebugView.ShadowsOnly &&
                         aLights.DebugView == ShaderLightDebugView.LightingOnly && b.Rig().Sync.Latest("fxlights")!["DebugView"]!.GetValue<string>() == "Final",
            "each keeps its own debug view: the controller's isn't sent");

        var cSent = c.Wire!.Data;
        c.Rig().States.ShaderLights = cLights with { DebugView = ShaderLightDebugView.LightingOnly };
        Tick(players, 5);
        Assertions.Check(c.Rig().States.ShaderLights!.DebugView == ShaderLightDebugView.LightingOnly && c.Rig().Sync.Reverted == 0 && c.Wire.Data == cSent,
            "a member's own debug view change: kept, not put back, nothing sent");

        a.Rig().States.ShaderLights = aLights with { Enabled = false };
        Tick(players, 5);
        Assertions.Check(b.Rig().States.ShaderLights is { Enabled: false } && c.Rig().States.ShaderLights is { Enabled: false, DebugView: ShaderLightDebugView.LightingOnly },
            "turned off by the controller: off for both members");

        b.Session.Send(new StatePayload("fxlights", SceneStates.WriteShaderLights(ShaderLightsOn(3))));
        Tick(players, 3);
        Assertions.Check(a.Session.Dropped(DropReason.ControllerOnly) == 1 && c.Session.Dropped(DropReason.ControllerOnly) == 1 &&
                         a.Rig().States.ShaderLights is { Enabled: false } && c.Rig().States.ShaderLights is { Enabled: false },
            "shader lights sent by a member without the role: dropped by both others");

        b.Rig().States.ShaderLights = ShaderLightsOn(1);
        Tick(players, 5);
        Assertions.Check(b.Rig().States.ShaderLights is { Enabled: false } && b.Rig().Sync.Reverted == 1 && a.Rig().States.ShaderLights is { Enabled: false },
            $"a member's own shader lights, following: put back to the lobby's, never sent ({b.Rig().Sync.Reverted} put back)");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>The height fog's state: every setting but the debug view written, read back whole, a missing, mistyped or non-finite one refused.</summary>
    static void SceneFogCodec()
    {
        var fog = new HeightFogSettings
        {
            Enabled = true, Density = 0.05f, HeightDensity = 0.6f, MaxOpacity = 0.7f, FloorY = -12.5f, HeightFalloff = 1.25f, StartDistance = 3,
            FarFogCap = 220, FogColor = new Vector3(0.2f, 0.3f, 0.4f), ScatterColor = new Vector3(1, 0.8f, 0.6f), LightScatterStrength = 1.5f,
            Anisotropy = 0.4f, LinkLights = false, NoiseAmount = 0.3f, NoiseScale = 0.5f, NoiseSpeed = 0.2f, FreezeNoise = true, NoisePhase = 4.5f,
            DebugView = HeightFogDebugView.FogOnly,
        };
        var state = SceneStates.Write(new FogState(fog));
        Assertions.Check(!state.ContainsKey("DebugView") && state.Count == 18, $"fog: every setting but the debug view written ({state.Count} keys)");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new StatePayload("fog", state))) is StatePayload { StateKind: "fog" } back &&
                         SceneStates.ReadFog(back.State) is { } read && read.Fog == fog with { DebugView = HeightFogDebugView.Final },
            "fog: round-trips every setting, its debug view read as Final");
        Assertions.Check(SceneStates.Write(new FogState(fog with { DebugView = HeightFogDebugView.Final })).ToJsonString() == state.ToJsonString(),
            "fog: a change of the debug view alone changes nothing sent");
        Assertions.Check(SceneStates.Onto(new FogState(HeightFogSettings.Default), fog).DebugView == HeightFogDebugView.FogOnly &&
                         SceneStates.Onto(new FogState(HeightFogSettings.Default), fog) with { DebugView = HeightFogDebugView.Final } == HeightFogSettings.Default,
            "fog: the lobby's fog put over yours keeps your debug view");

        JsonObject Broken(Action<JsonObject> change)
        {
            var copy = (JsonObject)state.DeepClone();
            change(copy);
            // Read back from text, as the wire brings it.
            return JsonNode.Parse(copy.ToJsonString())!.AsObject();
        }
        var refused = new[]
        {
            Broken(s => s.Remove("Density")),
            Broken(s => s["Enabled"] = 1),
            Broken(s => s["FloorY"] = "low"),
            Broken(s => s["FogColor"] = new JsonArray(0.1f, 0.2f)),
            Broken(s => s["ScatterColor"] = null),
        };
        Assertions.Check(refused.All(bad => SceneStates.ReadFog(bad) == null), "fog: a missing setting, a switch that isn't true or false, a word, a two-number colour, no colour refused");
        // As the wire brings it: a number past a float's range reads as infinite.
        var huge = state.ToJsonString().Replace("\"NoisePhase\":4.5", "\"NoisePhase\":1e39", StringComparison.Ordinal);
        Assertions.Check(huge.Contains("1e39", StringComparison.Ordinal) && TogetherCodec.Decode(Encoding.UTF8.GetBytes($$"""{"v":1,"k":"fog","s":{{huge}}}""")) == null,
            "fog: a number that isn't finite refused");
        Assertions.Check(TogetherCodec.Decode(Encoding.UTF8.GetBytes($$"""{"v":1,"k":"fog","s":{{refused[3].ToJsonString()}}}""")) == null &&
                         TogetherCodec.Decode("""{"v":1,"k":"fog","s":{"Enabled":true}}"""u8) == null && TogetherCodec.Decode("""{"v":1,"k":"fog"}"""u8) == null,
            "fog: a payload it can't read is dropped whole");
        Assertions.Check(TogetherCodec.ControllerOnly.Contains("fog") && SceneKinds.States.Contains("fog"),
            "fog: a whole state, the controller's only");
    }

    /// <summary>
    /// The controller's fog reaches the member who follows and isn't echoed back; the member's own change of it is refused (the gate) and, if
    /// made anyway, put back to the lobby's; with Follow off it is theirs.
    /// </summary>
    static void SceneFogFollows()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        Tick(players, 5);
        var mist = SceneStates.Write(new FogState(HeightFogSettings.Default with { Enabled = true, FloorY = 4, Density = 0.08f }));
        a.Rig().States.Now["fog"] = mist;
        Tick(players, 5);
        Assertions.Check(b.Rig().States.Text("fog") == mist.ToJsonString() && b.Rig().States.Applies.Contains("fog"),
            "fog: the controller's fog reaches the member");
        Assertions.Check(!a.Rig().States.Applies.Contains("fog") && a.Rig().States.Text("fog") == mist.ToJsonString(), "fog: nothing echoed back to the controller");

        Assertions.Check(Locks(b).SceneRefusal() != null && Locks(a).SceneRefusal() == null, "fog: following, the member's own fog change is refused; the controller's isn't");
        var reverted = b.Rig().Sync.Reverted;
        b.Rig().States.Now["fog"] = SceneStates.Write(new FogState(HeightFogSettings.Default));
        Tick(players, 5);
        Assertions.Check(b.Rig().States.Text("fog") == mist.ToJsonString() && b.Rig().Sync.Reverted == reverted + 1 && a.Rig().States.Text("fog") == mist.ToJsonString(),
            "fog: a member's own fog made anyway goes back to the lobby's and never reaches the controller");

        b.Rig().Sync.Follow = false;
        var own = SceneStates.Write(new FogState(HeightFogSettings.Default with { Enabled = true, FloorY = -1 }));
        b.Rig().States.Now["fog"] = own;
        Tick(players, 5);
        Assertions.Check(Locks(b).SceneRefusal() == null && b.Rig().States.Text("fog") == own.ToJsonString() && a.Rig().States.Text("fog") == mist.ToJsonString(),
            "fog: Follow off, the member's own fog is theirs and stays theirs");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>
    /// The remote's backstop on the sync alone (no role): your own change to a state the lobby holds goes back to the lobby's with Follow on and
    /// is never sent; with Follow off it is kept, unsent; nothing is put back while the snapshot is owed, only once it has settled the states;
    /// the controller's own change still goes out.
    /// </summary>
    static void SceneRevertsOwnStates()
    {
        long now = 0;
        var lobbyVoid = SceneStates.Write(new VoidState(true));
        var states = new FakeStates();
        var sync = new SceneSync(new StubScene(), states, () => now);
        sync.Start(2, 1, false);
        List<Outgoing> StatesOut(SceneSync from, int controller) => [.. from.Take(controller).Where(due => due.Payload is StatePayload)];
        sync.Receive(new StatePayload("void", lobbyVoid), 100);
        sync.Tick(1);
        now += 200;
        Assertions.Require(states.Text("void") == lobbyVoid.ToJsonString() && StatesOut(sync, 1).Count == 0 && sync.Reverted == 0,
            "the controller's void applied: nothing put back, nothing sent");
        states.Now["void"] = SceneStates.Write(new VoidState(false));
        now += 200;
        var sent = StatesOut(sync, 1);
        sync.Tick(1);
        Assertions.Check(sent.Count == 0 && sync.Reverted == 1 && states.Text("void") == lobbyVoid.ToJsonString() && sync.Pending == 0,
            "Follow on, without the role: your own void put back to the lobby's on the next tick, never sent");
        now += 200;
        var after = StatesOut(sync, 1);
        sync.Tick(1);
        Assertions.Check(after.Count == 0 && sync.Reverted == 1 && states.Applies.Count(kind => kind == "void") == 2, "put back once: read back the same, nothing more");

        sync.Follow = false;
        states.Now["void"] = SceneStates.Write(new VoidState(false));
        now += 200;
        var off = StatesOut(sync, 1);
        sync.Tick(1);
        Assertions.Check(off.Count == 0 && sync.Reverted == 1 && SceneStates.ReadVoid(states.Now["void"]) is { On: false },
            "Follow off: your own void kept, not sent, not put back");

        // A newcomer still owed the snapshot: its own state stays until the snapshot has settled the states, then goes back.
        var newStates = new FakeStates();
        var newcomer = new SceneSync(new StubScene(), newStates, () => now);
        newcomer.Start(3, 1, true);
        newcomer.Receive(new StatePayload("void", lobbyVoid), 300);
        newcomer.Tick(1);
        newStates.Now["void"] = SceneStates.Write(new VoidState(false));
        now += 200;
        newcomer.Take(1);
        newcomer.Tick(1);
        Assertions.Check(newcomer.AwaitingSnapshot && newcomer.Reverted == 0 && SceneStates.ReadVoid(newStates.Now["void"]) is { On: false },
            "the snapshot owed: nothing put back yet");
        var holderStates = new FakeStates();
        holderStates.Now["void"] = (JsonObject)lobbyVoid.DeepClone();
        var holder = new SceneSync(new StubScene(), holderStates, () => now);
        holder.Start(1, 1, false);
        now += 200;
        foreach (var first in StatesOut(holder, 1))
            first.Sent!(50);
        foreach (var chunk in holder.Snapshot(3))
            newcomer.Receive((SnapPayload)chunk.Payload, SnapSeq, [1, 3]);
        now += 200;
        var settled = StatesOut(newcomer, 1);
        newcomer.Tick(1);
        Assertions.Check(!newcomer.AwaitingSnapshot && settled.Count == 0 && newcomer.Reverted == 1 && newStates.Text("void") == lobbyVoid.ToJsonString(),
            $"the snapshot settled: your own void put back then, never sent ({newcomer.Reverted} put back)");

        // The controller's own change goes out as before, nothing put back.
        holderStates.Now["void"] = SceneStates.Write(new VoidState(false));
        now += 200;
        var changed = StatesOut(holder, 1);
        Assertions.Check(changed is [{ Payload: StatePayload { StateKind: "void" } }] && holder.Reverted == 0 && SceneStates.ReadVoid(holderStates.Now["void"]) is { On: false },
            "the controller's own change to its void still goes out");
    }

    static void SceneFollowOffOn()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        Tick(players, 5);
        b.Rig().Sync.Follow = false;
        var own = b.Rig().States.Text("void");
        a.Rig().States.Now["void"] = SceneStates.Write(new VoidState(true));
        Tick(players, 5);
        a.Rig().States.Now["studio"] = SceneStates.Write(new StudioState("Paper", new Dictionary<string, string> { ["Backdrop"] = "Blue" }, true));
        Tick(players, 5);
        Assertions.Check(b.Rig().States.Text("void") == own && b.Rig().Sync.Latest("void")!.ToJsonString() == a.Rig().States.Text("void") &&
                         b.Rig().Sync.Latest("studio")!.ToJsonString() == a.Rig().States.Text("studio") && b.Rig().Sync.Pending == 0,
            "Follow off: the controller's void mode and studio set kept, not applied, nothing counted as waiting");
        b.Rig().Sync.Follow = true;
        Tick(players, 2);
        Assertions.Check(b.Rig().States.Text("void") == a.Rig().States.Text("void") && b.Rig().States.Text("studio") == a.Rig().States.Text("studio"),
            "Follow back on: the latest of each applied at once");
        var applies = b.Rig().States.Applies.Count;
        Tick(players, 5);
        Assertions.Check(b.Rig().States.Applies.Count == applies, "and applied once, not again");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void SceneOwnerLeaves()
    {
        var players = SceneLobby(3);
        var (a, b, c) = (players[0], players[1], players[2]);
        b.Rig().AddLight();
        var cLight = c.Rig().AddLight();
        Tick(players, 15);
        var bId = b.Rig().Sync.Owners(SceneKind.Light).Single(owner => owner.Value == b.Session.You).Key;
        var cId = c.Rig().Sync.Owners(SceneKind.Light).Single(owner => owner.Value == c.Session.You).Key;
        b.Session.Leave();
        Tick(players, 3);
        Assertions.Check(a.Rig().Sync.Owners(SceneKind.Light)[bId] == a.Session.You && c.Rig().Sync.Owners(SceneKind.Light)[bId] == a.Session.You &&
                         a.Rig().Lights.Views.Count == 2 && c.Rig().Lights.Views.Count == 2,
            "the owner left: its light stays on everyone's side, now the controller's");
        a.Session.Leave();
        Tick([c], 3);
        Assertions.Check(c.Session.IsController && c.Rig().Sync.Owners(SceneKind.Light).Values.All(owner => owner == c.Session.You) && c.Rig().Lights.Views.Count == 2,
            "the controller left: the role moved, and every object with it");
        c.Rig().SetRange(cLight, 4);
        Tick([c], 3);
        Assertions.Check(c.Rig().Sync.Owners(SceneKind.Light).ContainsKey(cId) && c.Session.Problem == null, "the one left goes on");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void SceneJoinSnapshot()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        Lobby(relay, a, b);
        const int Lights = 120;
        for (var i = 0; i < Lights; i++)
            a.Rig().SetRange(a.Rig().AddLight(), 1 + i * 0.25f);
        var bProp = b.Rig().AddProp();
        a.Rig().States.Now["env"] = EnvironmentRecords.Write(new EnvironmentRecord(null, 3, [], false));
        Tick([a, b], 80);
        Assertions.Require(b.Rig().Lights.Views.Count == Lights && a.Rig().Props.Views.Count == 1 && a.Session.Held == 0 && b.Session.Held == 0,
            $"the first two have the scene ({b.Rig().Lights.Views.Count} lights)");

        var c = new Player(relay, "Cid", 3, scene: true);
        var cLight = c.Rig().AddLight();
        c.Rig().SetRange(cLight, 99);
        c.Session.Join(a.Session.Code!, c.Me);
        Player[] all = [a, b, c];
        Tick(all, 60);
        Assertions.Check(a.Rig().Sync.SnapshotChunks >= 2 && c.Rig().Sync.Snapshots == 1 && a.Session.Problem == null && c.Rig().Sync.Problem == null,
            $"the snapshot went in {a.Rig().Sync.SnapshotChunks} chunks, every frame within the relay's limit, and was read whole");
        Assertions.Check(c.Rig().Lights.Views.Count == Lights + 1 && c.Rig().Props.Views.Count == 1 && c.Rig().States.Text("env") == a.Rig().States.Text("env"),
            "the newcomer has everyone's lights and props and the controller's environment, and its own light too");
        var cId = c.Rig().Sync.IdOf(SceneKind.Light, cLight)!.Value;
        Assertions.Check(c.Rig().Range(cLight) == 99 && c.Rig().Sync.Owners(SceneKind.Light)[cId] == c.Session.You,
            "its own light kept as it was, still its own");
        Assertions.Check(a.Rig().Range(a.Rig().LightOf(cId)) == 99 && b.Rig().Range(b.Rig().LightOf(cId)) == 99 &&
                         a.Rig().Sync.Owners(SceneKind.Light)[cId] == c.Session.You && a.Rig().Lights.Views.Count == Lights + 1,
            "and published: the others have it, owned by the newcomer");
        var sample = a.Rig().Lights.Views[57];
        var sampleId = a.Rig().Sync.IdOf(SceneKind.Light, sample.Id)!.Value;
        Assertions.Check(c.Rig().Range(c.Rig().LightOf(sampleId)) == a.Rig().Range(sample.Id) &&
                         c.Rig().Sync.Owners(SceneKind.Prop).Single().Value == b.Session.You,
            "a light from the middle of the snapshot has its values and the prop its owner");
        var cSent = c.Wire!.Data;
        Tick(all, 15);
        Assertions.Check(c.Wire.Data == cSent, "nothing from the snapshot echoes back");
        foreach (var player in all)
            player.Session.Dispose();
    }

    static void SceneBoneLinkUnresolvable()
    {
        var players = SceneLobby(3);
        var (a, b, c) = (players[0], players[1], players[2]);
        c.Sees(a);
        var light = a.Rig().AddLight();
        Assertions.Require(a.Rig().Links.Attach(BoneLinkTarget.Light(light), SceneRig.Actor(You), "j_te_r") == null, "the light attaches to the maker's hand");
        Tick(players, 15);
        var id = a.Rig().Sync.Owners(SceneKind.Light).Keys.Single();
        var (bLight, cLight) = (b.Rig().LightOf(id), c.Rig().LightOf(id));
        Assertions.Check(b.Rig().Lights.Views.Count == 1 && b.Rig().Links.Find(BoneLinkTarget.Light(bLight)) == null,
            "an actor this client can't find: the light made, unlinked here");
        Assertions.Check(c.Rig().Links.Find(BoneLinkTarget.Light(cLight)) is { } seen && seen.Link.Actor == SceneRig.Actor(Other) && seen.Link.Bone == "j_te_r",
            "an actor this client shows: the light on the same bone of its stand-in");

        var aSent = a.Wire!.Data;
        var height = a.Rig().Lights.Read(light)!.Value.Values.Position.Y;
        a.Rig().BoneGame.Shift = new Vector3(0, 0.5f, 0);
        Tick(players, 5);
        Assertions.Check(a.Wire.Data == aSent && MathF.Abs(a.Rig().Lights.Read(light)!.Value.Values.Position.Y - height - 0.5f) < 1e-4f,
            $"the bone moves the light on the maker's side: no change sent for it ({a.Wire.Data - aSent} frames)");

        b.Rig().SetRange(bLight, 6);
        Tick(players, 15);
        Assertions.Check(a.Rig().Range(light) == 6 && a.Rig().Links.Find(BoneLinkTarget.Light(light)) != null && c.Rig().Links.Find(BoneLinkTarget.Light(cLight)) != null,
            "changed where it isn't linked: the link carried, so it stays on for the others");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void SceneApplyWaitsNotReady()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        Tick(players, 5);
        b.Rig().Busy = true;
        var light = a.Rig().AddLight();
        a.Rig().States.Now["void"] = SceneStates.Write(new VoidState(true));
        Tick(players, 15);
        Assertions.Check(b.Rig().Lights.Views.Count == 0 && b.Rig().Sync.Count(SceneKind.Light) == 1 && b.Rig().Sync.Pending == 2 &&
                         SceneStates.ReadVoid(b.Rig().States.Now["void"]) is { On: false },
            "busy: the light and the void mode wait, kept");
        b.Rig().Busy = false;
        Tick(players, 2);
        Assertions.Check(b.Rig().Lights.Views.Count == 1 && b.Rig().Sync.Pending == 0 && SceneStates.ReadVoid(b.Rig().States.Now["void"]) is { On: true },
            "ready again: both applied");

        var bSent = b.Wire!.Data;
        b.Rig().EndGPose();
        Tick(players, 5);
        Assertions.Check(a.Rig().Lights.Views.Count == 1 && b.Wire.Data == bSent && b.Rig().Sync.Count(SceneKind.Light) == 1,
            "GPose ends on one side: its lights went with it, but no delete went out");
        a.Rig().SetRange(light, 4);
        Tick(players, 15);
        b.Rig().States.Ready = false;
        b.Rig().StartGPose();
        b.Rig().States.Now["void"] = SceneStates.Write(new VoidState(false));
        Tick(players, 3);
        Assertions.Check(b.Rig().Lights.Views.Count == 1 && b.Rig().Range(b.Rig().Lights.Views.Single().Id) == 4 && b.Rig().Sync.Count(SceneKind.Light) == 1,
            "GPose back: the light made again, with the change made meanwhile, under the same id");
        Assertions.Check(b.Rig().Sync.Pending == SceneKinds.States.Length && SceneStates.ReadVoid(b.Rig().States.Now["void"]) is { On: false },
            "the controller's states wait to be applied again while their game side isn't ready");
        b.Rig().States.Ready = true;
        Tick(players, 15);
        Assertions.Check(SceneStates.ReadVoid(b.Rig().States.Now["void"]) is { On: true } && b.Rig().Sync.Pending == 0 && b.Wire.Data == bSent &&
                         a.Rig().Lights.Views.Count == 1 && a.Rig().Sync.Count(SceneKind.Light) == 1,
            $"then applied; nothing went back from the side that came back ({b.Wire.Data - bSent} frames)");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void SceneCameraCurrentWaits()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        var camera = a.Rig().AddCamera();
        Tick(players, 15);
        var id = a.Rig().Sync.Owners(SceneKind.Camera).Keys.Single();
        var bCamera = b.Rig().Sync.LocalOf(id)!.Value;
        Assertions.Require(b.Rig().Cameras.Select(bCamera) == null, "the other looks through the camera");
        Tick(players, 15);
        var bSent = b.Wire!.Data;
        a.Rig().Cameras.Rename(camera, "Wide");
        Tick(players, 15);
        Assertions.Check(b.Rig().Cameras.Find(bCamera)!.Name == "Wide" && b.Rig().Cameras.Current.Id == bCamera && b.Rig().Sync.Pending == 0 && b.Wire.Data == bSent,
            "a change to the camera you look through lands at once, the view staying on it; nothing goes back");
        a.Rig().Cameras.Delete(camera);
        Tick(players, 15);
        Assertions.Check(b.Rig().Cameras.Find(bCamera) != null && b.Rig().Cameras.Current.Id == bCamera && b.Rig().Sync.Count(SceneKind.Camera) == 1 &&
                         b.Rig().Sync.LocalOf(id) == bCamera && b.Wire.Data == bSent,
            "its delete waits too: the view stays, the camera stays bound, nothing published under a new id");
        b.Rig().Cameras.Select(0);
        Tick(players, 15);
        Assertions.Check(b.Rig().Cameras.Find(bCamera) == null && b.Rig().Sync.Count(SceneKind.Camera) == 0 && b.Rig().Sync.Pending == 0 && b.Wire.Data == bSent &&
                         a.Rig().Sync.Count(SceneKind.Camera) == 0,
            $"switched away: the delete lands, nothing goes back ({b.Wire.Data - bSent} frames)");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>A scene of objects as JSON by kind and list id; deletes refused while <see cref="DeleteResult"/> says so.</summary>
    sealed class StubScene : ISceneGame
    {
        public readonly Dictionary<(SceneKind, int), JsonObject> Live = [];
        public ApplyResult DeleteResult = ApplyResult.Applied;
        public ApplyResult ApplyResult = ApplyResult.Applied;
        public int Applies;
        private int next;

        public bool InGPose { get; set; } = true;

        public bool Busy => false;

        public bool Viewing(SceneKind kind, int local) => false;

        public IEnumerable<(SceneKind Kind, int Local)> Objects => Live.Keys;

        public JsonObject? Read(SceneKind kind, int local) => Live.TryGetValue((kind, local), out var record) ? (JsonObject)record.DeepClone() : null;

        public ApplyResult Apply(SceneKind kind, int? local, JsonObject record, out int made)
        {
            Applies++;
            made = 0;
            if (ApplyResult != ApplyResult.Applied)
                return ApplyResult;
            made = local is { } at && Live.ContainsKey((kind, at)) ? at : ++next;
            Live[(kind, made)] = (JsonObject)record.DeepClone();
            return ApplyResult.Applied;
        }

        public int Deletes;

        public ApplyResult Delete(SceneKind kind, int local)
        {
            Deletes++;
            if (DeleteResult == ApplyResult.Applied)
                Live.Remove((kind, local));
            return DeleteResult;
        }
    }

    /// <summary>The undo history hears of each change made here from the lobby right before it, and of nothing else.</summary>
    static void ChangesSaidBefore()
    {
        long now = 0;
        int[] members = [1, 2, 3];
        var game = new StubScene();
        var states = new FakeStates();
        var heard = new List<string>();
        var sync = new SceneSync(game, states, () => now, changing: () => heard.Add($"{game.Live.Count}/{game.Applies}/{game.Deletes}/{states.Applies.Count}"));
        sync.Start(1, 2, false);
        void Ticks(int count)
        {
            for (var i = 0; i < count; i++)
            {
                now += 50;
                sync.Take(2);
                sync.Tick(2);
            }
        }
        // One of yours sent, and nothing from the lobby.
        game.Live[(SceneKind.Prop, 500)] = new JsonObject { ["Name"] = "Mine" };
        Ticks(20);
        Assertions.Check(heard.Count == 0, $"said before: reading and sending yours is no change here ({string.Join(", ", heard)})");
        var id = Guid.NewGuid();
        sync.Receive(new ScenePayload(SceneKind.Light, id, false, 2, new JsonObject { ["Name"] = "Key", ["Range"] = 3 }), 2, 100, members);
        Ticks(20);
        Assertions.Check(heard.SequenceEqual(["1/0/0/0"]), $"said before: a light made, said once and before it is there ({string.Join(", ", heard)})");
        heard.Clear();
        sync.Receive(new StatePayload("void", SceneStates.Write(new VoidState(true))), 200);
        Ticks(20);
        Assertions.Check(heard.SequenceEqual(["2/1/0/0"]) && states.Applies.Count == 1, $"said before: a state applied ({string.Join(", ", heard)})");
        heard.Clear();
        sync.Receive(new ScenePayload(SceneKind.Light, id, true, 2, null), 2, 300, members);
        Ticks(20);
        Assertions.Check(heard.SequenceEqual(["2/1/0/1"]) && game.Live.Count == 1, $"said before: a light deleted ({string.Join(", ", heard)})");
    }

    /// <summary>The sync's rules on its own: a refused delete keeps the binding, a state waits for its ack, the snapshot asked for again, answers once a second.</summary>
    static void SceneSyncRules()
    {
        long now = 0;
        int[] members = [1, 2, 3];
        var game = new StubScene();
        var sync = new SceneSync(game, new FakeStates(), () => now);
        sync.Start(1, 1, false);
        var id = Guid.NewGuid();
        sync.Receive(new ScenePayload(SceneKind.Light, id, false, 2, new JsonObject { ["Name"] = "Key", ["Range"] = 3 }), 2, 100, members);
        sync.Tick(1);
        var local = sync.LocalOf(id);
        now += 200;
        Assertions.Check(local != null && sync.Take(1).Count(due => due.Payload is ScenePayload) == 0, "applied, nothing echoed");
        game.DeleteResult = ApplyResult.Failed;
        sync.Receive(new ScenePayload(SceneKind.Light, id, true, 2, null), 2, 200, members);
        for (var i = 0; i < RemoteApply.Attempts; i++)
        {
            sync.Tick(1);
            // Tried again a second after each refusal, not every frame.
            sync.Tick(1);
            now += RemoteApply.RetryWait(0);
        }
        now += 200;
        Assertions.Check(game.Live.Count == 1 && sync.LocalOf(id) == local && sync.Failed == 1 && sync.Pending == 1 && sync.Problem != null &&
                         game.Deletes == RemoteApply.Attempts &&
                         sync.Take(1).Count(due => due.Payload is ScenePayload) == 0,
            "a delete the list refuses: said after its tries, still waiting, the object still bound, never published again under a new id");
        game.DeleteResult = ApplyResult.Applied;
        now += RemoteApply.RetryWait(RemoteApply.Attempts);
        sync.Tick(1);
        Assertions.Check(game.Live.Count == 0 && sync.Pending == 0 && sync.Count(SceneKind.Light) == 0 && sync.Problem == null, "the list takes it: gone here too, the problem with it");

        // The controller's states: one that comes while yours waits for its ack waits too, then the seqs decide.
        foreach (var (ours, theirs, wins) in new[] { (600L, 500L, "ours"), (400L, 500L, "theirs") })
        {
            var states = new FakeStates();
            var controller = new SceneSync(new StubScene(), states, () => now);
            controller.Start(1, 1, false);
            states.Now["void"] = SceneStates.Write(new VoidState(true));
            now += 200;
            var sent = controller.Take(1).Where(due => due.Payload is StatePayload).ToDictionary(due => ((StatePayload)due.Payload).StateKind);
            controller.Receive(new StatePayload("void", SceneStates.Write(new VoidState(false))), theirs);
            controller.Tick(1);
            var held = controller.Latest("void")!.ToJsonString();
            sent["void"].Sent!(ours);
            controller.Tick(1);
            now += 200;
            var won =SceneStates.ReadVoid(controller.Latest("void")!)!.On == (wins == "ours");
            Assertions.Check(sent.Count == SceneKinds.States.Length && held == SceneStates.Write(new VoidState(true)).ToJsonString() && won && controller.Pending == 0 &&
                             SceneStates.ReadVoid(states.Now["void"])!.On == (wins == "ours") && controller.Take(1).Count(due => due.Payload is StatePayload) == 0,
                $"a state crossing yours ({wins} later): held back until your ack, then the later one is the lobby's, applied here and not sent back");
        }

        // A newcomer waiting for its snapshot: asked again after five seconds without a chunk, then at growing waits, and of each new controller.
        var newcomer = new SceneSync(new StubScene(), new FakeStates(), () => now);
        now = 10_000;
        newcomer.Start(3, 1, true);
        int Asked(int to) => newcomer.Take(1 + (to - 1)).Count(due => due.Payload is SnapRequestPayload && due.To == to);
        now += SceneSync.SnapWait - 100;
        var early = Asked(1);
        now += 100;
        var late = Asked(1);
        now += 2 * SceneSync.SnapWait - 100;
        var soon = Asked(1);
        now += 100;
        var again = Asked(1);
        var moved = Asked(2);
        Assertions.Check(early == 0 && late == 1 && soon == 0 && again == 1 && moved == 1 && newcomer.SnapshotRequests == 3 && newcomer.AwaitingSnapshot,
            "a snapshot owed: asked after five seconds without a chunk, again after ten more, and of the new controller when the role moves");
        newcomer.Take(3);
        Assertions.Check(!newcomer.AwaitingSnapshot, "the role come to the newcomer: nothing more to wait for");

        // The controller answers a member once a second at most.
        var first = sync.Answer(3).Count;
        var twice = sync.Answer(3).Count;
        now += SceneSync.SnapAgain;
        var later = sync.Answer(3).Count;
        Assertions.Check(first >= 1 && twice == 0 && later >= 1 && sync.SnapshotsSent == 2, "a request within a second of the last snapshot sent to that member is ignored");
    }

    static void SceneSnapshotRequest()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        Lobby(relay, a, b);
        a.Rig().AddLight();
        b.Rig().AddProp();
        Tick([a, b], 20);
        var c = new Player(relay, "Cid", 3, scene: true);
        c.Session.Join(a.Session.Code!, c.Me);
        // The newcomer's hello is out, but the controller leaves before it reads it: no snapshot comes from it.
        Tick([c], 1);
        a.Session.Leave();
        Tick([b, c], 30);
        Assertions.Check(b.Session.IsController && c.Rig().Sync.SnapshotRequests == 1 && b.Rig().Sync.SnapshotsSent == 1 && c.Rig().Sync.Snapshots == 1 &&
                         !c.Rig().Sync.AwaitingSnapshot,
            $"the controller left before the snapshot: the newcomer asked the new one, which sent it ({c.Rig().Sync.SnapshotRequests} asked, {b.Rig().Sync.SnapshotsSent} sent)");
        Assertions.Check(c.Rig().Lights.Views.Count == 1 && c.Rig().Props.Views.Count == 1, "the newcomer has the scene: the light the old controller made and the prop");
        foreach (var player in new[] { a, b, c })
            player.Session.Dispose();
    }

    static void SceneBaselineSameFrame()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        var light = a.Rig().AddLight();
        Tick(players, 15);
        var bLight = b.Rig().Lights.Views.Single().Id;
        a.Rig().SetRange(light, 3);
        Tick(players, 1);
        Assertions.Require(b.Rig().Range(bLight) == 3, "the change applied on the other side within the round");
        // Changed right after the apply, in the same frame: it is a change of its own and goes out.
        b.Rig().SetRange(bLight, 5);
        Tick(players, 20);
        Assertions.Check(a.Rig().Range(light) == 5 && b.Rig().Range(bLight) == 5, $"a change made just after an apply is sent ({a.Rig().Range(light)})");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>Every frame the sync sends hears an answer, in send order: the relay's ack with its seq, or 0 for one refused or never sent.</summary>
    static void SceneSendAnswered()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        Tick(players, 3);
        var answers = new List<(string What, long Seq)>();
        a.Session.Send(new LockPayload("one", false), sent: seq => answers.Add(("one", seq)));
        a.Session.Send(new LockPayload("two", false), to: 9, sent: seq => answers.Add(("nobody", seq)));
        a.Session.Send(new LockPayload("three", false), to: 2, sent: seq => answers.Add(("three", seq)));
        var huge = new ScenePayload(SceneKind.Light, Guid.NewGuid(), false, 1, new JsonObject { ["Name"] = new string('x', RelayFrames.MaxFrameBytes) });
        a.Session.Send(huge, sent: seq => answers.Add(("huge", seq)));
        Assertions.Check(answers.SequenceEqual([("huge", 0L)]) && a.Session.Unacked == 3, "too large: answered 0 at once, never queued");
        Tick(players, 2);
        Assertions.Check(answers.Count == 4 && answers[1] is ("one", > 0) && answers[2] == ("nobody", 0) && answers[3] is ("three", > 0) &&
                         answers[3].Seq > answers[1].Seq && a.Session.Unacked == 0,
            $"the relay's answers in send order: acked, refused (no-such-member), acked ({string.Join(", ", answers)})");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>A control frame's error among unanswered data frames answers none of them: every later ack lands on its own frame, by ref.</summary>
    static void SceneAnswersByRef()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        Tick(players, 3);
        var received = new List<long>();
        b.Wire!.Received += frame =>
        {
            if (frame.Kind == RelayFrameKind.Data)
                received.Add(frame.Seq);
        };
        var errors = new List<RelayFrame>();
        a.Wire!.Received += frame =>
        {
            if (frame.Kind == RelayFrameKind.Error)
                errors.Add(frame);
        };
        var answers = new Dictionary<string, long>();
        a.Session.Send(new LockPayload("one", false), sent: seq => answers["one"] = seq);
        a.Session.GiveControl(42);
        a.Session.Send(new LockPayload("two", false), to: 2, sent: seq => answers["two"] = seq);
        a.Session.Send(new LockPayload("three", false), to: 9, sent: seq => answers["three"] = seq);
        a.Session.Send(new LockPayload("four", false), sent: seq => answers["four"] = seq);
        Assertions.Require(a.Session.Unacked == 4, "four data frames out, none answered yet");
        Tick(players, 2);
        Assertions.Check(errors is [{ Code: "no-such-member", Ref: 0 }, { Code: "no-such-member", Ref: > 0 }] && received.Count >= 3 && answers.Count == 4 &&
                         answers["one"] == received[0] && answers["two"] == received[1] && answers["three"] == 0 && answers["four"] == received[2] &&
                         a.Session.Unacked == 0,
            $"the give's error (no ref) answers no data frame; each ack lands on its own frame, the refused one 0 ({string.Join(", ", answers)} / {string.Join(", ", received.Take(3))})");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>The other player deletes the camera you look through; you move your view, then switch away: the delete lands, nothing comes back.</summary>
    static void SceneCameraDeleteAfterSwitch()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        var camera = a.Rig().AddCamera();
        Tick(players, 15);
        var id = a.Rig().Sync.Owners(SceneKind.Camera).Keys.Single();
        var bCamera = b.Rig().Sync.LocalOf(id)!.Value;
        b.Rig().Cameras.Select(bCamera);
        Tick(players, 15);
        var bSent = b.Wire!.Data;
        a.Rig().Cameras.Delete(camera);
        Tick(players, 15);
        // The view moved, then saved into the camera by the switch away: no change of b's.
        b.Rig().CameraGame.Change(CameraScenarios.GPoseCamera, values => values with { Distance = values.Distance + 1.5f });
        b.Rig().Cameras.Select(0);
        Tick(players, 20);
        Assertions.Check(a.Rig().Sync.Count(SceneKind.Camera) == 0 && b.Rig().Sync.Count(SceneKind.Camera) == 0 && b.Rig().Cameras.Find(bCamera) == null &&
                         a.Rig().Cameras.Cameras.All(each => each.Id != camera) && b.Wire.Data == bSent,
            $"a delete of the camera looked through lands at the switch away; the view the switch saved isn't sent and brings nothing back ({a.Rig().Sync.Count(SceneKind.Camera)} / {b.Rig().Sync.Count(SceneKind.Camera)}, {b.Wire.Data - bSent} frames)");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>
    /// The delete of the camera you look through waits, then a newer value of it comes: it lands at once, on the view, as with no delete before
    /// it; a delete after that waits again.
    /// </summary>
    static void SceneCameraDeleteReplaced()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        var camera = a.Rig().AddCamera();
        Tick(players, 15);
        var id = a.Rig().Sync.Owners(SceneKind.Camera).Keys.Single();
        var bCamera = b.Rig().Sync.LocalOf(id)!.Value;
        Assertions.Require(b.Rig().Cameras.Select(bCamera) == null, "the other looks through the camera");
        Tick(players, 15);
        var record = (JsonObject)a.Rig().Objects.Read(SceneKind.Camera, camera)!.DeepClone();
        record["Name"] = "Back";
        a.Rig().Cameras.Delete(camera);
        Tick(players, 15);
        Assertions.Require(b.Rig().Sync.Pending == 1 && b.Rig().Cameras.Find(bCamera) != null, "its delete waits while it is looked through");
        a.Session.Send(new ScenePayload(SceneKind.Camera, id, false, a.Session.You, record));
        Tick(players, 5);
        Assertions.Check(b.Rig().Cameras.Find(bCamera) is { Name: "Back" } && b.Rig().Cameras.Current.Id == bCamera && b.Rig().Sync.Pending == 0,
            $"a newer value in the delete's place lands at once, the view staying ({b.Rig().Cameras.Find(bCamera)?.Name}, {b.Rig().Sync.Pending} waiting)");
        a.Session.Send(new ScenePayload(SceneKind.Camera, id, true, a.Session.You, null));
        Tick(players, 15);
        Assertions.Check(b.Rig().Sync.Pending == 1 && b.Rig().Cameras.Current.Id == bCamera, "a delete after it waits as the first did");
        b.Rig().Cameras.Select(0);
        Tick(players, 15);
        Assertions.Check(b.Rig().Cameras.Find(bCamera) == null && b.Rig().Sync.Pending == 0, "and lands at the switch away");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>
    /// The delete of the camera you look through waits as you leave: in the next lobby the camera, still looked through, is one like any other,
    /// and another player's change of it lands at once.
    /// </summary>
    static void SceneCameraDeleteOtherLobby()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        Lobby(relay, a, b);
        var camera = a.Rig().AddCamera();
        Tick([a, b], 15);
        var bCamera = b.Rig().Sync.LocalOf(a.Rig().Sync.Owners(SceneKind.Camera).Keys.Single())!.Value;
        Assertions.Require(b.Rig().Cameras.Select(bCamera) == null, "the other looks through the camera");
        Tick([a, b], 15);
        a.Rig().Cameras.Delete(camera);
        Tick([a, b], 15);
        Assertions.Require(b.Rig().Sync.Pending == 1 && b.Rig().Cameras.Current.Id == bCamera, "its delete waits while it is looked through");
        b.Session.Leave();
        var c = new Player(relay, "Cid", 3, scene: true);
        c.Session.Create(c.Me);
        Tick([c], 2);
        b.Session.Join(c.Session.Code!, b.Me);
        Tick([b, c], 30);
        Assertions.Require(b.Rig().Cameras.Current.Id == bCamera && b.Rig().Sync.IdOf(SceneKind.Camera, bCamera) is { } fresh && c.Rig().Sync.LocalOf(fresh) != null,
            "the next lobby has the camera, still looked through");
        Assertions.Check(!b.Rig().Objects.Viewing(SceneKind.Camera, bCamera), "the delete that waited in the lobby before holds nothing back here");
        c.Rig().Cameras.Rename(c.Rig().Sync.LocalOf(b.Rig().Sync.IdOf(SceneKind.Camera, bCamera)!.Value)!.Value, "Wide");
        Tick([b, c], 15);
        Assertions.Check(b.Rig().Cameras.Find(bCamera) is { Name: "Wide" } && b.Rig().Sync.Pending == 0,
            $"a change of it there lands at once ({b.Rig().Cameras.Find(bCamera)?.Name}, {b.Rig().Sync.Pending} waiting)");
        foreach (var player in new[] { a, b, c })
            player.Session.Dispose();
    }

    /// <summary>
    /// The other player renames the camera you both look through, then you move your view and switch away: the rename lands at once, your view
    /// goes to them (their view follows), and the camera ends the same on both sides.
    /// </summary>
    static void SceneCameraChangeAfterSwitch()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        var camera = a.Rig().AddCamera();
        Tick(players, 15);
        var id = a.Rig().Sync.Owners(SceneKind.Camera).Keys.Single();
        var bCamera = b.Rig().Sync.LocalOf(id)!.Value;
        b.Rig().Cameras.Select(bCamera);
        Tick(players, 15);
        a.Rig().Cameras.Rename(camera, "Wide");
        Tick(players, 15);
        Assertions.Check(b.Rig().Cameras.Find(bCamera)!.Name == "Wide", "the rename lands at once");
        b.Rig().CameraGame.Change(CameraScenarios.GPoseCamera, values => values with { Distance = values.Distance + 1.5f });
        Tick(players, 20);
        var distance = b.Rig().CameraGame.Cameras[CameraScenarios.GPoseCamera].Distance;
        b.Rig().Cameras.Select(0);
        Tick(players, 20);
        var aView = a.Rig().Cameras.Saved(a.Rig().Cameras.Find(camera)!)!.Value.View;
        Assertions.Check(a.Rig().Cameras.Find(camera)!.Name == "Wide" && b.Rig().Cameras.Find(bCamera)!.Name == "Wide" && aView.Distance == distance &&
                         b.Rig().Cameras.Find(bCamera)!.View == aView && a.Rig().Sync.SeqOf(id) == b.Rig().Sync.SeqOf(id),
            $"your view's move goes to the other, whose view follows; the switch away saves the same camera on both sides ({aView.Distance} / {distance})");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>
    /// Both look through the same camera: the other's edits (a panel edit and a mouse-style orbit straight on the game camera) move your view
    /// with theirs, and nothing echoes back from you.
    /// </summary>
    static void SceneCameraViewFollows()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        var camera = a.Rig().AddCamera();
        Tick(players, 15);
        var id = a.Rig().Sync.Owners(SceneKind.Camera).Keys.Single();
        var bCamera = b.Rig().Sync.LocalOf(id)!.Value;
        Assertions.Require(b.Rig().Cameras.Select(bCamera) == null, "the other looks through the camera");
        Tick(players, 15);
        var bSent = b.Wire!.Data;
        Assertions.Require(a.Rig().Cameras.Edit(control => control.SetDistance(9)) == null, "a's edit is taken");
        a.Rig().Cameras.Commit();
        Tick(players, 15);
        var bNow = b.Rig().CameraGame.Cameras[CameraScenarios.GPoseCamera];
        Assertions.Check(bNow.Distance == 9 && b.Rig().Cameras.Current.Id == bCamera && b.Wire.Data == bSent,
            $"a panel edit on a's view moves b's ({bNow.Distance}, {b.Wire.Data - bSent} frames back)");
        // Past the edit's soft lock, as a mouse drag a while later.
        Tick(players, 30);
        a.Rig().CameraGame.Change(CameraScenarios.GPoseCamera, values => values with { DirH = values.DirH + 0.4f, DirV = values.DirV - 0.1f });
        Tick(players, 15);
        var aNow = a.Rig().CameraGame.Cameras[CameraScenarios.GPoseCamera];
        bNow = b.Rig().CameraGame.Cameras[CameraScenarios.GPoseCamera];
        Assertions.Check(bNow.DirH == aNow.DirH && bNow.DirV == aNow.DirV && bNow.Distance == aNow.Distance && b.Wire.Data == bSent &&
                         b.Rig().Cameras.Find(bCamera)!.View == a.Rig().Cameras.Saved(a.Rig().Cameras.Current)!.Value.View,
            $"a's orbit moves b's view too, saved into b's camera; nothing echoes ({bNow.DirH} / {aNow.DirH}, {b.Wire.Data - bSent} frames back)");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>The camera you look through is locked: the other's change of it waits until you switch away, as before.</summary>
    static void SceneCameraLockedViewWaits()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        a.Rig().AddCamera();
        Tick(players, 15);
        var id = a.Rig().Sync.Owners(SceneKind.Camera).Keys.Single();
        var bCamera = b.Rig().Sync.LocalOf(id)!.Value;
        Assertions.Require(b.Rig().Cameras.Select(bCamera) == null && b.Rig().Cameras.SetLocked(bCamera, true) == null, "the other looks through it, locked");
        Tick(players, 15);
        var before = b.Rig().CameraGame.Cameras[CameraScenarios.GPoseCamera].Distance;
        a.Rig().Cameras.Edit(control => control.SetDistance(9));
        a.Rig().Cameras.Commit();
        Tick(players, 15);
        Assertions.Check(b.Rig().CameraGame.Cameras[CameraScenarios.GPoseCamera].Distance == before && b.Rig().Sync.Pending == 1,
            "a change to a locked camera you look through waits");
        b.Rig().Cameras.Select(0);
        Tick(players, 15);
        Assertions.Check(b.Rig().Cameras.Find(bCamera)!.View.Distance == 9 && b.Rig().Sync.Pending == 0, "and lands once you switch away");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>A light made by a member who hasn't read the newcomer's joined yet reaches the newcomer before that member's hello: held, then taken.</summary>
    static void SceneEarlyPayloadsHeld()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        Lobby(relay, a, b);
        Tick([a, b], 20);
        var c = new Player(relay, "Cid", 3, scene: true);
        c.Session.Join(a.Session.Code!, c.Me);
        Tick([c], 1);
        Tick([a], 2);
        b.Wire!.Paused = true;
        b.Rig().AddLight();
        Tick([b], 3);
        b.Wire.Paused = false;
        Tick([a, b, c], 30);
        Assertions.Check(c.Rig().Lights.Views.Count == 1 && a.Rig().Lights.Views.Count == 1 && c.Session.Dropped(DropReason.NoHello) == 0,
            $"held until the maker's hello, then taken: the light reaches the newcomer (c {c.Rig().Lights.Views.Count}, a {a.Rig().Lights.Views.Count})");
        foreach (var player in new[] { a, b, c })
            player.Session.Dispose();
    }

    /// <summary>Past <see cref="TogetherSession.EarlyFrames"/> payloads before a member's hello, the oldest go, counted and said; a member who leaves takes theirs.</summary>
    static void SceneEarlyPayloadsBounded()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        Lobby(relay, a, b);
        Tick([a, b], 20);
        var c = new Player(relay, "Cid", 3, scene: true);
        c.Session.Join(a.Session.Code!, c.Me);
        Tick([c, a], 2);
        // Bea hasn't read Cid's joined, so her hello isn't out: everything she sends Cid reaches him first.
        b.Wire!.Paused = true;
        const int sent = TogetherSession.EarlyFrames + 44;
        for (var i = 0; i < sent; i++)
            b.Session.Send(new LockPayload($"early-{i}", false));
        for (var round = 0; round < 10; round++)
        {
            b.Now += 3000;
            Tick([b, c], 1);
        }
        Assertions.Check(b.Session.Held == 0 && c.Session.Dropped(DropReason.NoHello) >= 44 && c.Session.Problem is { } why && why.Contains("before their hello"),
            $"the oldest past the limit dropped, counted and said ({c.Session.Dropped(DropReason.NoHello)} dropped)");
        var dropped = c.Session.Dropped(DropReason.NoHello);
        b.Session.Leave();
        Tick([a, c], 5);
        Assertions.Check(c.Session.Dropped(DropReason.NoHello) == dropped && c.Session.Members.Count == 2, "the member left: what was held for them went, nothing more dropped or taken");
        foreach (var player in new[] { a, b, c })
            player.Session.Dispose();
    }

    /// <summary>
    /// A member leaves (or loses the connection) and joins the same lobby again: what came from the lobby keeps its ids, one of each on both sides;
    /// a delete made while away lands; what was made meanwhile goes out as new.
    /// </summary>
    static void SceneRejoinKeepsIds()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        Lobby(relay, a, b);
        var light = a.Rig().AddLight();
        var prop = a.Rig().AddProp();
        b.Rig().AddLight();
        Tick([a, b], 20);
        var ids = a.Rig().Sync.Owners(SceneKind.Light).Keys.Order().ToArray();
        b.Session.Leave();
        Tick([a, b], 3);
        a.Rig().Props.Delete(prop);
        a.Rig().SetRange(light, 7);
        Tick([a], 20);
        b.Rig().AddLight();
        b.Session.Join(a.Session.Code!, b.Me);
        Tick([a, b], 40);
        var bLight = b.Rig().LightOf(a.Rig().Sync.IdOf(SceneKind.Light, light)!.Value);
        Assertions.Check(a.Rig().Lights.Views.Count == 3 && b.Rig().Lights.Views.Count == 3 && a.Rig().Props.Views.Count == 0 && b.Rig().Props.Views.Count == 0 &&
                         ids.All(id => a.Rig().Sync.LocalOf(id) != null && b.Rig().Sync.LocalOf(id) != null) && a.Rig().Sync.Owners(SceneKind.Light).Count == 3 &&
                         b.Rig().Range(bLight) == 7,
            $"rejoined: one of each, the ids kept, the prop deleted while away gone, the change made while away here, the light made meanwhile out as new (lights a {a.Rig().Lights.Views.Count} b {b.Rig().Lights.Views.Count}, props a {a.Rig().Props.Views.Count} b {b.Rig().Props.Views.Count})");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>
    /// A member leaves, their GPose ends, and they join the same lobby again, still out of GPose or back in it: what GPose's end took down there is
    /// made again and deleted for no one.
    /// </summary>
    static void SceneRejoinAfterGPose()
    {
        foreach (var backFirst in new[] { true, false })
        {
            var relay = new LoopbackRelay(() => Epoch);
            var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
            Lobby(relay, a, b);
            a.Rig().AddLight();
            a.Rig().AddProp();
            a.Rig().AddCamera();
            b.Rig().AddLight();
            Tick([a, b], 20);
            Assertions.Require(b.Rig().Lights.Views.Count == 2 && b.Rig().Props.Views.Count == 1 && b.Rig().Sync.Count(SceneKind.Camera) == 1, "both hold the scene");
            var ids = new[] { SceneKind.Light, SceneKind.Prop, SceneKind.Camera }.SelectMany(kind => a.Rig().Sync.Owners(kind).Keys).ToArray();
            b.Session.Leave();
            Tick([a, b], 3);
            b.Rig().EndGPose();
            Tick([a, b], 3);
            if (backFirst)
            {
                b.Rig().StartGPose();
                Tick([a, b], 3);
            }
            b.Session.Join(a.Session.Code!, b.Me);
            Tick([a, b], 20);
            if (!backFirst)
                b.Rig().StartGPose();
            Tick([a, b], 40);
            Assertions.Check(a.Rig().Lights.Views.Count == 2 && a.Rig().Props.Views.Count == 1 && b.Rig().Lights.Views.Count == 2 && b.Rig().Props.Views.Count == 1 &&
                             ids.Length == 4 && ids.All(id => a.Rig().Sync.LocalOf(id) != null && b.Rig().Sync.LocalOf(id) != null),
                $"left, GPose ended, rejoined {(backFirst ? "back in" : "still out of")} GPose: nothing deleted for anyone, all made again (lights a {a.Rig().Lights.Views.Count} b {b.Rig().Lights.Views.Count}, props a {a.Rig().Props.Views.Count} b {b.Rig().Props.Views.Count})");
            a.Session.Dispose();
            b.Session.Dispose();
        }
    }

    /// <summary>
    /// GPose left and entered again by the one who made the scene: their own objects and settings, held as they were read here and never as text from
    /// another member, are made again and can be read.
    /// </summary>
    static void OwnSceneAfterGPose()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        Lobby(relay, a, b);
        a.Rig().AddLight();
        a.Rig().AddProp();
        a.Rig().AddCamera();
        var env = EnvironmentRecords.Write(new EnvironmentRecord(new EnvironmentTime(600, 4), 2, [new EnvironmentSection(WorldParts.Sky, [new EnvironmentField("skyId", [5])])], false));
        var stage = SceneStates.Write(new StageState("tt1", 30, true, [3, 7], new Vector3(1, 0, 2)));
        Assertions.Require(EnvironmentRecords.Read(JsonNode.Parse(env.ToJsonString()), out _) != null && SceneStates.ReadStage((JsonObject)JsonNode.Parse(stage.ToJsonString())!) != null,
            "the settings are sound");
        var states = a.Rig().States.Now;
        (states["env"], states["stage"]) = (env, stage);
        Tick([a, b], 20);
        Assertions.Require(b.Rig().Props.Views.Count == 1 && b.Rig().States.Text("env") == env.ToJsonString() && b.Rig().States.Text("stage") == stage.ToJsonString(), "both hold the scene");
        a.Rig().EndGPose();
        states["env"] = EnvironmentRecords.Write(new EnvironmentRecord(null, null, [], false));
        states["stage"] = SceneStates.Write(new StageState(null, 30, false, null));
        Tick([a, b], 5);
        a.Rig().StartGPose();
        Tick([a, b], 40);
        Assertions.Check(a.Rig().Lights.Views.Count == 1 && a.Rig().Props.Views.Count == 1 && a.Rig().Sync.Count(SceneKind.Camera) == 1 && a.Rig().Sync.Pending == 0 &&
                         a.Rig().Sync.Failed == 0 && b.Rig().Lights.Views.Count == 1 && b.Rig().Props.Views.Count == 1,
            $"your own light, prop and camera made again (lights {a.Rig().Lights.Views.Count}, props {a.Rig().Props.Views.Count}, waiting {a.Rig().Sync.Pending}, {a.Rig().Sync.Problem})");
        Assertions.Check(EnvironmentRecords.Read(states["env"], out var why) is { HoldsAnything: true } && SceneStates.ReadStage(states["stage"]) is { Layers: [3, 7] } &&
                         b.Rig().States.Text("env") == env.ToJsonString() && b.Rig().States.Text("stage") == stage.ToJsonString(),
            $"your own sky and stage given back as they can be read, the lobby's unchanged ({why})");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>GPose ended with no tick before the join: the start sees it, so the first read back in GPose deletes nothing; a light deleted while away in GPose stays deleted.</summary>
    static void SceneStartSeesGPoseEnd()
    {
        foreach (var ended in new[] { true, false })
        {
            long now = 0;
            var game = new StubScene();
            var sync = new SceneSync(game, new FakeStates(), () => now);
            sync.Start(1, 1, false, "lobby");
            var id = Guid.NewGuid();
            sync.Receive(new ScenePayload(SceneKind.Light, id, false, 2, new JsonObject { ["Name"] = "Key", ["Range"] = 3 }), 2, 100, [1, 2]);
            sync.Tick(1);
            Assertions.Require(sync.LocalOf(id) != null, "made");
            sync.Leave();
            game.Live.Clear();
            game.InGPose = !ended;
            sync.Start(1, 1, false, "lobby");
            game.InGPose = true;
            now += 200;
            var deletes = sync.Take(1).Count(due => due.Payload is ScenePayload { Delete: true });
            sync.Tick(1);
            Assertions.Check(ended ? deletes == 0 && sync.LocalOf(id) != null : deletes == 1 && game.Live.Count == 0,
                ended ? "GPose ended unseen: the join sees it, no delete sent, the light made again" : "deleted while away, GPose never ended: the delete goes out, the light stays gone");
        }
    }

    /// <summary>Leaving a lobby and joining another starts a fresh table: what came from the first goes out under new ids.</summary>
    static void SceneOtherLobbyFresh()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        Lobby(relay, a, b);
        a.Rig().AddLight();
        Tick([a, b], 20);
        var first = a.Rig().Sync.Owners(SceneKind.Light).Keys.Single();
        b.Session.Leave();
        var c = new Player(relay, "Cid", 3, scene: true);
        c.Session.Create(c.Me);
        Tick([c], 2);
        b.Session.Join(c.Session.Code!, b.Me);
        Tick([b, c], 30);
        var bLight = b.Rig().Lights.Views.Single().Id;
        Assertions.Check(b.Rig().Sync.IdOf(SceneKind.Light, bLight) is { } fresh && fresh != first && c.Rig().Sync.Owners(SceneKind.Light).Keys.Single() == fresh &&
                         c.Rig().Lights.Views.Count == 1,
            "another lobby: a fresh table, the light out under a new id, no id of the first lobby's");
        foreach (var player in new[] { a, b, c })
            player.Session.Dispose();
    }

    /// <summary>Follow off, then the role given to you: the controller's kept states count as applied, never reach your game; yours go out.</summary>
    static void SceneControllerFollowOff()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        Tick(players, 5);
        b.Rig().Sync.Follow = false;
        a.Rig().States.Now["void"] = SceneStates.Write(new VoidState(true));
        Tick(players, 10);
        Assertions.Require(SceneStates.ReadVoid(b.Rig().Sync.Latest("void")!) is { On: true } && SceneStates.ReadVoid(b.Rig().States.Now["void"]) is { On: false },
            "Follow off: the controller's void kept, not applied");
        var applies = b.Rig().States.Applies.Count;
        a.Session.GiveControl(b.Session.You);
        Tick(players, 10);
        Assertions.Check(b.Session.IsController && b.Rig().States.Applies.Count == applies && SceneStates.ReadVoid(b.Rig().States.Now["void"]) is { On: false } &&
                         b.Rig().Sync.Pending == 0 && SceneStates.ReadVoid(a.Rig().States.Now["void"]) is { On: false } &&
                         SceneStates.ReadVoid(b.Rig().Sync.Latest("void")!) is { On: false },
            "the role taken with Follow off: your own void is the lobby's, the old controller's never applied here, the others follow yours");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>Refused applies are tried again a second apart, not every frame, then less and less often; what is refused stays waiting, said once.</summary>
    static void SceneRetriesSpaced()
    {
        long now = 0;
        var game = new StubScene();
        var states = new FakeStates();
        var sync = new SceneSync(game, states, () => now);
        sync.Start(2, 1, false);
        var id = Guid.NewGuid();
        sync.Receive(new ScenePayload(SceneKind.Light, id, false, 1, new JsonObject { ["Name"] = "Key", ["Range"] = 3 }), 1, 100, [1, 2]);
        sync.Tick(1);
        Assertions.Require(sync.LocalOf(id) != null, "made");
        game.InGPose = false;
        game.Live.Clear();
        sync.Tick(1);
        game.InGPose = true;
        game.ApplyResult = ApplyResult.Failed;
        var applies = game.Applies;
        for (var frame = 0; frame < 30; frame++)
        {
            now += 100;
            sync.Tick(1);
        }
        Assertions.Check(game.Applies - applies == 3 && sync.Failed == 1 && sync.Pending == 1 && sync.Problem != null,
            $"3 s of frames: three tries a second apart, said once, the object still to be made ({game.Applies - applies} tries)");
        for (var frame = 0; frame < 30; frame++)
        {
            now += 100;
            sync.Tick(1);
        }
        Assertions.Check(game.Applies - applies == 5 && sync.Failed == 1, $"still tried, less often, said once ({game.Applies - applies} tries)");
        game.ApplyResult = ApplyResult.Applied;
        now += RemoteApply.RetryWait(5);
        sync.Tick(1);
        Assertions.Check(sync.Pending == 0 && sync.LocalOf(id) != null && game.Live.Count == 1, "the game takes it again: made");

        // The controller's state the game refuses: tried a second apart, then less often, never dropped.
        states.Refuse = true;
        sync.Receive(new StatePayload("void", SceneStates.Write(new VoidState(true))), 200);
        for (var frame = 0; frame < 15; frame++)
        {
            now += 100;
            sync.Tick(1);
        }
        Assertions.Check(states.Tries == 2 && sync.Pending == 1, $"a state refused: 1.5 s of frames, two tries ({states.Tries})");
        for (var frame = 0; frame < 25; frame++)
        {
            now += 100;
            sync.Tick(1);
        }
        Assertions.Check(states.Tries == RemoteApply.Attempts + 1 && sync.Failed == 2 && sync.Pending == 1 && sync.Problem != null,
            $"a state refused: {RemoteApply.Attempts} tries a second apart, said, then on at growing waits ({states.Tries})");
        // The role taken meanwhile: what the game shows instead is no change to send, a change of yours is.
        now += 100;
        var unasked = sync.Take(2).Count(due => due.Payload is StatePayload { StateKind: "void" });
        states.Now["void"] = SceneStates.Write(new VoidState(true));
        states.Now["void"]["On"] = false;
        states.Now["void"]["Mine"] = true;
        now += 200;
        var changed = sync.Take(2).Where(due => due.Payload is StatePayload { StateKind: "void" }).ToArray();
        Assertions.Check(unasked == 0 && changed.Length == 1 && sync.Pending == 0, "with the role: the state it can't show stays the lobby's until you change it");
    }

    /// <summary>A frame the relay refused for now (rate-limited, -1) goes out again on the next read; one refused for good (0) doesn't.</summary>
    static void SceneRateLimitedResent()
    {
        long now = 0;
        var game = new StubScene();
        var sync = new SceneSync(game, new FakeStates(), () => now);
        sync.Start(1, 1, false);
        game.Live[(SceneKind.Light, 1)] = new JsonObject { ["Name"] = "Key", ["Range"] = 3 };
        now += 200;
        List<Outgoing> Changes() => [.. sync.Take(1).Where(due => due.Payload is ScenePayload)];
        var first = Changes().Single();
        first.Sent!(-1);
        now += 200;
        var again = Changes();
        Assertions.Check(again.Count == 1 && ((ScenePayload)again[0].Payload).Id == ((ScenePayload)first.Payload).Id, "rate-limited: sent again on the next read, same id");
        again[0].Sent!(0);
        now += 200;
        Assertions.Check(Changes().Count == 0, "refused for good: not sent again");
        game.Live.Clear();
        now += 200;
        var delete = Changes().Single();
        delete.Sent!(-1);
        now += 200;
        Assertions.Check(delete.Payload is ScenePayload { Delete: true } && Changes() is [{ Payload: ScenePayload { Delete: true } }], "a delete rate-limited: sent again");
    }
}
