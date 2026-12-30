using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class MinionModScenarios
{
    public static void Run()
    {
        Scenarios.Run(SeparatePieces);
        Scenarios.Run(FileWinners);
        Scenarios.Run(EffectAndRefusals);
    }

    private sealed class Folder : IDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("MinionMod-");

        public string FileAt(string name) => Path.Combine(folder.FullName, name);

        public MinionMod? Read(string json, params string[] files)
        {
            foreach (var file in files)
                File.WriteAllBytes(FileAt(file), []);
            File.WriteAllText(FileAt("meta.json"), json);
            return MinionMod.Read(folder.FullName);
        }

        public void Dispose() => folder.Delete(true);
    }

    private const string Model = "chara/monster/m8058/obj/body/b0001/model/m8058b0001.mdl";

    private static void SeparatePieces()
    {
        using var folder = new Folder();
        const string json = """
            {"FileVersion":4,"Name":"Studio","Author":"Artist","Version":"1.0","Groups":[
              {"Type":"Single","Name":"Screen","Options":[{"Name":"Off"},{"Name":"On","Files":{
                "chara/monster/m8058/obj/body/b0001/model/m8058b0001.mdl":"screen.mdl"}}]},
              {"Type":"Single","Name":"Room","Options":[{"Name":"Off"},{"Name":"Bright","Files":{
                "chara/monster/m8058/obj/body/b0002/model/m8058b0002.mdl":"room.mdl"}}]},
              {"Type":"Single","Name":"Colour","DefaultSettings":1,"Options":[{"Name":"Blue"},{"Name":"Red","Files":{
                "chara/common/paint.tex":"red.tex"}}]}]}
            """;
        var mod = folder.Read(json, "screen.mdl", "room.mdl", "red.tex")!;
        Assertions.Check(mod.Name == "Studio" && mod.Author == "Artist" && mod.Version == "1.0" &&
            mod.Targets.Count == 2 && mod.Targets.Contains(((ushort)8058, (ushort)2)), "minion mod: two bodies on the same monster");
        Assertions.Check(mod.Relevant(0, 8058, 1) && !mod.Relevant(1, 8058, 1) && mod.Relevant(2, 8058, 1),
            "minion mod: hide the other body's options, keep the shared ones");
        Assertions.Check(mod.Defaults(8058, 1).SequenceEqual([1u, 0u, 1u]) && mod.Defaults(8058, 2).SequenceEqual([0u, 1u, 1u]),
            "minion mod: enable only the requested piece and keep the author's colour");
        var paths = mod.Resolve(8058, 1, mod.Defaults(8058, 1));
        Assertions.Check(paths.Count == 2 && paths[Model] == folder.FileAt("screen.mdl") && paths["chara/common/paint.tex"] == folder.FileAt("red.tex"),
            "minion mod: the selected model and shared dependency resolve locally");
        Assertions.Reject(() => mod.Resolve(8058, 1, [0, 1, 1]), "minion mod: the other body can't stand in for the selected one");
        Assertions.Reject(() => mod.Resolve(8058, 1, [1]), "minion mod: incomplete choice list refused");
        Assertions.Reject(() => mod.Resolve(8058, 1, [1, 2, 0]), "minion mod: invalid single selection refused");
        Assertions.Check(mod.Schema.Length == 64 && mod.Schema == folder.Read(json.Replace("screen.mdl", "local.mdl"))!.Schema &&
            mod.Schema != folder.Read(json.Replace("Bright", "Dark"))!.Schema, "minion mod: schema depends on option layout, independent of file names");
    }

    private static void FileWinners()
    {
        using var folder = new Folder();
        const string json = """
            {"FileVersion":4,"Name":"Room","DefaultData":{"Files":{
               "chara/monster/m8058/obj/body/b0001/model/m8058b0001.mdl":"room.mdl",
               "chara/common/bed.tex":"base.tex"}},
             "Groups":[
              {"Type":"Multi","Name":"Styles","DefaultSettings":3,"Priority":1,"Options":[
                {"Name":"A","Files":{"chara/common/bed.tex":"a.tex"}},
                {"Name":"B","Files":{"chara/common/bed.tex":"b.tex"}},
                {"Name":"C","Priority":1,"Files":{"chara/common/bed.tex":"c.tex"}}]},
              {"Type":"Single","Name":"Overlay","Options":[{"Name":"Gold","Files":{"chara/common/bed.tex":"gold.tex"},
                "FileSwaps":{"chara/common/border.tex":"chara/common/gold.tex"}}]}]}
            """;
        var mod = folder.Read(json, "room.mdl", "a.tex", "b.tex", "c.tex", "gold.tex", "base.tex")!;
        var paths = mod.Resolve(8058, 1, mod.Defaults(8058, 1));
        Assertions.Check(paths["chara/common/bed.tex"] == folder.FileAt("a.tex") && paths["chara/common/border.tex"] == "chara/common/gold.tex",
            "minion mod: higher group priority and earlier tied multi option win, swaps stay game paths");
        Assertions.Check(mod.Resolve(8058, 1, [7, 0])["chara/common/bed.tex"] == folder.FileAt("c.tex"), "minion mod: higher multi option priority wins");
        var tied = folder.Read(json.Replace(@"""Priority"":1", @"""Priority"":0"))!;
        Assertions.Check(tied.Resolve(8058, 1, [7, 0])["chara/common/bed.tex"] == folder.FileAt("gold.tex"),
            "minion mod: later tied group beats earlier group and default files");
        Assertions.Reject(() => mod.Resolve(8058, 1, [8, 0]), "minion mod: unknown multi option refused");
    }

    private static void EffectAndRefusals()
    {
        using var folder = new Folder();
        const string json = """
            {"FileVersion":4,"Name":"Sky","DefaultData":{"Files":{
              "chara/monster/m8373/obj/body/b0001/vfx/eff/vm0001.avfx":"sky.avfx",
              "prefix/chara/monster/m8058/obj/body/b0001/model/m8058b0001.mdl":"unused.mdl"}}}
            """;
        var mod = folder.Read(json, "sky.avfx", "unused.mdl")!;
        Assertions.Check(mod.Targets.Count == 1 && mod.Resolve(8373, 1, []).Count == 2, "minion mod: effect-only sky and no target from a prefixed path");
        Assertions.Check(folder.Read(json.Replace("vm0001.avfx", "vm0001.tex")) == null, "minion mod: a texture alone is no target");
        Assertions.Check(folder.Read(json.Replace(@"""Files""", @"""Manipulations"":[{}],""Files""")) == null, "minion mod: unsupported manipulations skipped");
        Assertions.Reject(() => folder.Read(json.Replace("sky.avfx", "../outside.avfx")), "minion mod: climbing out of the folder refused");
        Assertions.Reject(() => folder.Read(json.Replace("sky.avfx", "C:/outside.avfx")), "minion mod: absolute path refused");
        Assertions.Reject(() => folder.Read(json.Replace("sky.avfx", "absent.avfx"))!.Resolve(8373, 1, []), "minion mod: missing local file refused");
    }
}
