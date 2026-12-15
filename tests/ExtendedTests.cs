using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace GtnhMigrator
{
    internal static partial class Tests
    {
        static void TestWorlds()
        {
            var a = Make("World-A", "1.0", true, true);
            var b = Make("World-B", "1.1", true, false);
            string level = Put(a.Game, @"saves\主世界\level.dat", "N");
            Put(a.Game, @"saves\主世界\DIM-1\region\r.0.0.mca", "blocks");
            Put(a.Game, @"saves\主世界\playerdata\player.dat", "player");
            Put(a.Game, @"saves\主世界\session.lock", "lock");
            Put(a.Game, @"saves\主世界\mods\unwanted.jar", "mod");
            Put(a.Game, @"saves\主世界\mod.jar", "not a save");
            Put(a.Game, @"saves\备用\level.dat_old", "old save");
            Put(a.Game, @"saves\NEI\global\notes", "NEI");
            Put(a.Game, @"mods\mod.jar", "mod");
            Put(a.Game, @"coremods\mod.jar", "mod");
            Put(a.Game, @"nestedmods\mod.jar", "mod");
            Put(a.Game, @"journeymap\data\mod.jar", "no");
            var dest = Put(b.Game, @"saves\主世界\level.dat", "N");
            var extra = Put(b.Game, @"saves\主世界\region\local.mca", "existing");
            var plan = Migration.Preview(a, b, Quiet);
            Check(plan.RenamedWorlds.Count == 1 && plan.Adds == 5 && plan.Replaces == 0 &&
                plan.Files.Count(x => x.Category == Worlds.Label) == 4, "world files, old level.dat and NEI without locks or mods");
            string copy = Path.Combine(b.Game, @"saves\主世界 (迁移)");
            Check(!Directory.Exists(copy) && !Directory.Exists(b.BackupRoot), "world preview is read-only");
            var late = Put(a.Game, @"saves\主世界\region\new.mca", "spawned");
            Blocked(() => Migration.Apply(plan, Quiet), "source gains a chunk after preview");
            File.Delete(late);
            File.WriteAllText(level, "edited", Encoding.UTF8);
            Blocked(() => Migration.Apply(plan, Quiet), "source world edited after preview");
            File.WriteAllText(level, "N", Encoding.UTF8);
            string lateDest = Put(b.Game, @"saves\主世界 (迁移)\level.dat", "new arrival");
            Blocked(() => Migration.Apply(plan, Quiet), "destination world arrives after preview");
            Check(File.ReadAllText(lateDest) == "new arrival", "never merge a late world");
            File.Delete(lateDest);
            Directory.Delete(copy);
            string backup = Migration.Apply(plan, Quiet);
            string id = Path.GetFileName(backup);
            Check(File.ReadAllText(Path.Combine(copy, @"DIM-1\region\r.0.0.mca")) == "blocks" &&
                File.ReadAllText(Path.Combine(copy, @"playerdata\player.dat")) == "player" &&
                File.ReadAllText(extra) == "existing" && File.ReadAllText(dest) == "N", "intact world directory and original preserved");
            Check(!File.Exists(Path.Combine(copy, "session.lock")) && !Directory.Exists(Path.Combine(copy, "mods")) &&
                !Directory.Exists(Path.Combine(b.Game, "mods")), "no session lock or mods copied");
            Check(Migration.Preview(a, b, Quiet).Count == 0, "repeated migration does not duplicate renamed worlds");
            var undo = Migration.PreviewRollback(b, id, Quiet);
            string newChunk = Put(copy, @"region\future.mca", "new progress");
            Blocked(() => Migration.Apply(undo, Quiet), "new chunks block the entire rollback");
            Check(File.Exists(Path.Combine(b.Game, @"saves\NEI\global\notes")) && File.Exists(newChunk), "rollback check precedes any changes");
            File.Delete(newChunk);
            File.WriteAllText(Path.Combine(copy, "level.dat"), "played");
            Blocked(() => Migration.PreviewRollback(b, id, Quiet), "played world never rolled back");
            File.WriteAllText(Path.Combine(copy, "level.dat"), "N", Encoding.UTF8);
            Migration.Apply(undo, Quiet);
            Check(!Directory.Exists(copy) && File.Exists(Path.Combine(backup, @"reverted\saves\主世界 (迁移)\level.dat")) &&
                File.Exists(extra) && Migration.PreviewRollback(b, id, Quiet).Count == 0, "rollback moves an intact world back and is idempotent");
            Blocked(() => Migration.Apply(plan, s => {
                if (s == @"正在写入完整存档 saves\备用") throw new IOException("simulated interruption");
            }), "failure after first world move");
            Check(!Directory.Exists(copy) && !File.Exists(Path.Combine(b.Game, @"saves\NEI\global\notes")), "interrupted migration undoes file and world writes");
        }

        static void TestSettings()
        {
            var a = Make("Settings-A", "3.1.0", false, false);
            var b = Make("Settings-B", "3.2.0", false, false);
            var oldPack = Make("Original-A", a.Version, true, false);
            var newPack = Make("Original-B", b.Version, true, false);
            Action<string, string, string, string, string> fixture = (file, oldBase, newBase, oldValue, newValue) => {
                string path = @"config\" + file;
                if (oldBase != null && PackSettings.IsSetting(path)) Put(oldPack.Game, path, oldBase);
                if (newBase != null && PackSettings.IsSetting(path)) Put(newPack.Game, path, newBase);
                Put(a.Game, path, oldValue);
                Put(b.Game, path, newValue);
            };
            string oldText = "screen {\n I:zoom=1\n B:tips=true\n S:label=a\n}\n";
            string newText = "# new defaults\r\nscreen {\r\n S:label=b\r\n B:tips=true\r\n I:zoom=2\r\n}\r\n";
            string targetText = newText.Replace("label=b", "label=target");
            fixture(@"GregTech\Client.cfg", oldText, newText, oldText.Replace("tips=true", "tips=false").Replace("label=a", "label=source"), targetText);
            fixture("add.cfg", "I:x=1", "I:x=1\nI:y=2", "I:x=9", "I:x=1\nI:y=2");
            fixture("type.cfg", "I:x=1", "S:x=1", "I:x=2", "S:x=1");
            fixture("depth.cfg", "a {\nI:x=1\n}", "b {\nI:x=1\n}", "a {\nI:x=4\n}", "b {\nI:x=1\n}");
            fixture("multi.cfg", "S:list <\nabc\n>\n", "S:list <\n123\n>\n", "S:list <\nxyz\n>\n", "S:list <\n123\n>\n");
            fixture("header.cfg", "~CONFIG_VERSION: 1\nB:x=true", "~CONFIG_VERSION: 2\nB:x=true", "~CONFIG_VERSION: 1\nB:x=false", "~CONFIG_VERSION: 2\nB:x=true");
            fixture(@"NEI\client.cfg", "group\n{\nprefixRedefinitions={}\nenabled=false\n}", "group\n{\nprefixRedefinitions={}\nenabled=false\n}",
                "group\n{\nprefixRedefinitions={}\nenabled=true\n}", "group\n{\nprefixRedefinitions={}\nenabled=false\n}");
            fixture("shifted.json", "{\"x\":[1]}", "{\"x\":[1]}", "{\"x\":[2,1]}", "{\"x\":[1]}");
            fixture("changed-list.cfg", "I:k <\n1\n>", "I:k <\n1\n>", "I:k <\n3\n2\n>", "I:k <\n1\n>");
            fixture("local.properties", "volume=1\nstyle=old", "volume=3\nstyle=new", "volume=2\nstyle=old", "volume=3\nstyle=new");
            fixture("bad.properties", "foo=a", null, "foo=b", "foo=a");
            fixture("app.ini", "[ui]\nscale=1", "[ui]\nscale=2", "[ui]\nscale=3", "[ui]\nscale=2  ; default");
            fixture("bad.ini", "k=1", "k=2", "k=3\nk=4", "k=2");
            fixture("user.json", "{\"a\":{\"x\":[1,true]},\"version\":1}", "{\"version\":2,\"a\":{\"x\":[2,true]}}",
                "{\"version\":5,\"a\":{\"x\":[1,false]}}", "{\"version\":2,\"a\":{\"x\":[2,true]}}");
            fixture("shape.json", "{\"x\":1}", "{\"x\":{}}", "{\"x\":3}", "{\"x\":{}}");
            const string first = "{\"id\":\"A\",\"enabled\":true}";
            const string second = "{\"id\":\"B\",\"enabled\":true}";
            string reordered = "[" + second + "," + first + "]";
            string edited = first.Replace("true", "false");
            fixture("rules.json", "[" + first + "," + second + "]", reordered, "[" + edited + "," + second + "]", reordered);
            fixture("conflict.cfg", "I:x=1", "I:x=2", "I:x=3", "I:x=4");
            fixture("default.cfg", "B:x=false", "B:x=true", "B:x=false", "B:x=true");
            fixture(@"txloader\assets\test.json", "{\"x\":1}", "{\"x\":1}", "{\"x\":2}", "{\"x\":1}");
            fixture("injectedDependencies.json", "{\"x\":1}", "{\"x\":1}", "{\"x\":2}", "{\"x\":1}");
            Put(a.Game, @"config\malicious.jar", "mod");
            Put(a.Game, @"saves\World\level.dat", "test");
            string cache = Directory.CreateDirectory(Path.Combine(root, "Settings-Cache")).FullName;
            var library = new ConfigLibrary(cache, (url, cap) => { throw new Exception("Unexpected request"); });
            Func<Plan> preview = () => Migration.Preview(a, b, Quiet, library: library);
            Action<GameInstance> savePack = pack => {
                string archive = Path.Combine(cache, "fixture.zip");
                ZipFile.CreateFromDirectory(pack.Game, archive);
                File.Move(archive, Path.Combine(cache, pack.Version + "-" + Digest(File.ReadAllBytes(archive)) + ".zip"));
            };
            Check(Migration.Preview(a, b, Quiet, oldPack.Game, newPack.Game, false, library).SettingsSources == null,
                "legacy source and target directories cannot enable settings migration");
            savePack(oldPack);
            var missing = preview();
            Check(missing.Count == 1 && missing.SettingsSources == null && missing.SettingsWarning.Contains(b.Version) &&
                missing.Files.All(x => x.Category == Worlds.Label), "a missing target version skips only settings");
            savePack(newPack);
            var plan = preview();
            Check(plan.Replaces == 8 && plan.Adds == 1 && plan.Skipped == 9, "library-only structural checks and conflicts");
            Check(!plan.Files.Any(f => f.Path.Contains("DreamCore") || f.Path.Contains("injected") || f.Path.Contains("txloader") ||
                f.Path.EndsWith(".jar")), "version markers, dependencies and pack assets protected");
            string cfg = Path.Combine(b.Game, @"config\GregTech\Client.cfg");
            string ini = Path.Combine(a.Game, @"config\app.ini");
            File.WriteAllText(ini, "modified");
            Blocked(() => Migration.Apply(plan, Quiet), "source config modified after comparison");
            File.WriteAllText(ini, "[ui]\nscale=3", Encoding.UTF8);
            File.WriteAllText(cfg, "target changed");
            Blocked(() => Migration.Apply(plan, Quiet), "target config changed after comparison");
            File.WriteAllText(cfg, targetText, Encoding.UTF8);
            string id = Path.GetFileName(Migration.Apply(plan, Quiet));
            Check(File.ReadAllText(Path.Combine(b.Game, @"config\rules.json")) == "[" + second + "," + edited + "]",
                "verified library configuration applies edits to the matching id after an array reorder");
            Check(File.ReadAllText(Path.Combine(b.Game, @"config\header.cfg")) == "~CONFIG_VERSION: 2\nB:x=false",
                "preserve target Forge config version header");
            Check(File.ReadAllText(Path.Combine(b.Game, @"config\NEI\client.cfg")).Contains("enabled=true"), "NEI-style nested sections with empty maps");
            Check(File.ReadAllText(Path.Combine(b.Game, @"config\shifted.json")) == "{\"x\":[1]}" &&
                File.ReadAllText(Path.Combine(b.Game, @"config\changed-list.cfg")) == "I:k <\n1\n>", "refuse shifted list indices");
            Check(File.ReadAllText(cfg) == targetText.Replace("tips=true", "tips=false") &&
                File.ReadAllBytes(cfg)[0] == 0xef, "only user changes merge, preserving target defaults, conflicts, BOM and comments");
            Check(File.ReadAllText(Path.Combine(b.Game, @"config\app.ini")) == "[ui]\nscale=3  ; default" &&
                File.ReadAllText(Path.Combine(b.Game, @"config\local.properties")) == "volume=2\nstyle=new" &&
                File.ReadAllText(Path.Combine(b.Game, @"config\multi.cfg")).Contains("xyz"), "INI, properties and Forge list");
            Check(File.ReadAllText(Path.Combine(b.Game, @"config\user.json")) == "{\"version\":2,\"a\":{\"x\":[2,false]}}", "nested JSON, array and version preservation");
            Check(File.ReadAllText(Path.Combine(b.Game, @"config\add.cfg")) == "I:x=1\nI:y=2" &&
                File.ReadAllText(Path.Combine(b.Game, @"config\conflict.cfg")) == "I:x=4" &&
                GameInstance.Open(b.Game).Version == b.Version, "incompatible and conflicting files skipped");
            Check(preview().Count == 0, "idempotent configuration merge");
            Directory.Move(cache, cache + "-offline");
            Migration.Apply(Migration.PreviewRollback(b, id, Quiet), Quiet);
            Check(File.ReadAllText(cfg) == targetText && !Directory.Exists(Path.Combine(b.Game, @"saves\World")), "mixed rollback works even after cache removal");
        }
    }
}
