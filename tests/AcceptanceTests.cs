using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace GtnhMigrator
{
    internal static partial class Tests
    {
        static void TestAcceptance()
        {
            TestWorldMaps();
            TestUndoRecovery();
            TestJsonIdentity();
            TestClientBoundary();
            TestPreviewOptions();
        }

        static void TestWorldMaps()
        {
            var a = Make("Map-Old", "10.1", false, false);
            var b = Make("Map-New", "10.2", false, false);
            const string level = @"saves\World\level.dat";
            const string tile = @"journeymap\data\sp\World\DIM0\day\0,0.png";
            const string point = @"journeymap\data\sp\World\waypoints\home.json";
            const string mp = @"journeymap\data\mp\World\waypoints\home.json";
            const string name = "World (迁移 2)";
            Put(a.Game, level, "a");
            Put(a.Game, tile, "map a");
            Put(a.Game, point, "home a");
            Put(a.Game, mp, "server a");
            string original = Put(b.Game, level, "b");
            string oldMap = Put(b.Game, tile, "map b");
            string oldPoint = Put(b.Game, point, "home b");
            string online = Put(b.Game, mp, "server b");
            string previous = Put(b.Game, @"saves\World (迁移)\level.dat", "unrelated");
            string newTile = Path.Combine(b.Game, tile.Replace("World", name));
            string newPoint = Path.Combine(b.Game, point.Replace("World", name));
            var plan = Migration.Preview(a, b, Quiet);
            Check(plan.WorldNames["World"] == name && plan.RenamedWorlds.Count == 1 &&
                plan.Files.Single(f => f.SourcePath == tile).Path == tile.Replace("World", name) &&
                plan.Files.Single(f => f.SourcePath == point).Action == "Add", "numbered save and both single-player map paths agree");
            string id = Path.GetFileName(Migration.Apply(plan, Quiet));
            Check(File.ReadAllText(original) == "b" && File.ReadAllText(previous) == "unrelated" &&
                File.ReadAllText(oldMap) == "map b" && File.ReadAllText(oldPoint) == "home b" &&
                File.ReadAllText(newTile) == "map a" && File.ReadAllText(newPoint) == "home a" &&
                File.ReadAllText(online) == "server a", "keep original save, tiles and waypoints while normal multiplayer merge still works");
            Check(Migration.Preview(a, b, Quiet).Count == 0, "repeat preview reuses the matching numbered map and save");
            string temp = Put(b.Game, @"saves\" + name + @"\session.lock", "new session");
            Put(a.Game, @"saves\World\session.lock", "other session");
            Check(Migration.Preview(a, b, Quiet).Count == 0, "ignore different temporary locks only for duplicate detection");
            Blocked(() => Migration.PreviewRollback(b, id, Quiet), "new session.lock still blocks rollback of an imported world");
            File.Delete(temp);
            var undo = Migration.PreviewRollback(b, id, Quiet);
            Migration.Apply(undo, Quiet);
            Check(!File.Exists(newTile) && !File.Exists(newPoint) && File.ReadAllText(oldMap) == "map b" &&
                File.ReadAllText(oldPoint) == "home b" && File.ReadAllText(online) == "server b",
                "rollback affects only the remapped files and restores multiplayer content");
            var next = Migration.Preview(a, b, Quiet);
            Check(next.Adds == 3 && next.Replaces == 1, "empty map directories after rollback do not block retry");
            string late = Put(b.Game, @"journeymap\data\sp\" + name + @"\other.png", "late");
            Blocked(() => Migration.Apply(next, Quiet), "late independent single-player map blocks writing the whole plan");
            Check(File.ReadAllText(late) == "late" && File.ReadAllText(online) == "server b", "late map conflict leaves all files alone");
            var protectedMap = Migration.Preview(a, b, Quiet);
            Check(protectedMap.Files.Count(f => f.Action == "Skip" && f.Note.Contains("地图")) == 2,
                "pre-existing map without the new world is skipped with a reason");
            Put(a.Game, @"journeymap\data\sp\unknown\waypoints\a.json", "orphan");
            Check(Migration.Preview(a, b, Quiet).Files.Any(f => f.Action == "Skip" && f.Note.Contains("归属")),
                "unknown single-player folder cannot be guessed from its name");

            var other = Make("Map-Same", "10.2", false, false);
            Put(other.Game, level, "a");
            Put(other.Game, @"saves\World\session.lock", "one more lock");
            string played = Put(other.Game, point, "player edit");
            var same = Migration.Preview(a, other, Quiet);
            Check(same.Files.Where(f => f.Category == Worlds.Label).All(f => !f.Writes) &&
                same.Files.Single(f => f.SourcePath == point).Action == "Skip" &&
                same.Files.Single(f => f.SourcePath == tile).Action == "Skip" &&
                File.ReadAllText(played) == "player edit", "map conflict protects the whole set for the matching world");
            File.Delete(played);
            string initiallySame = Put(other.Game, tile, "map a");
            var partial = Migration.Preview(a, other, Quiet);
            File.WriteAllText(initiallySame, "a new tile");
            Blocked(() => Migration.Apply(partial, Quiet), "edits to an unchanged map tile prevent mixing a new waypoint into that map");
            Check(!File.Exists(played) && !Directory.Exists(other.BackupRoot), "detect partial map conflict before any writes");
            File.Delete(initiallySame);
            var later = Migration.Preview(a, other, Quiet);
            Put(other.Game, level, "different world now");
            Blocked(() => Migration.Apply(later, Quiet), "recheck association before adding maps to a matching target save");
        }

        static void TestUndoRecovery()
        {
            var a = Make("Recovery-Old", "10.1", false, false);
            var b = Make("Recovery-New", "10.2", false, false);
            Put(a.Game, "options.txt", "personal");
            Put(a.Game, "optionsnf.txt", "new addition");
            Put(a.Game, "servers.dat", "servers");
            Put(a.Game, @"saves\A\level.dat", "world A");
            Put(a.Game, @"saves\B\level.dat", "world B");
            string opt = Put(b.Game, "options.txt", "default");
            string added = Path.Combine(b.Game, "optionsnf.txt");
            string servers = Path.Combine(b.Game, "servers.dat");
            string world = Path.Combine(b.Game, @"saves\A\level.dat");
            string backup = Migration.Apply(Migration.Preview(a, b, Quiet), Quiet);
            string id = Path.GetFileName(backup);
            string reverted = Path.Combine(backup, @"reverted\saves\A\level.dat");
            Func<bool> intact = () => File.ReadAllText(opt) == "personal" && File.ReadAllText(added) == "new addition" &&
                File.ReadAllText(servers) == "servers" && File.ReadAllText(world) == "world A" && !File.Exists(reverted);
            var undo = Migration.PreviewRollback(b, id, Quiet);
            File.SetAttributes(added, FileAttributes.ReadOnly);
            try
            {
                Blocked(() => Migration.PreviewRollback(b, id, Quiet), "read-only addition fails rollback preview");
                Blocked(() => Migration.Apply(undo, Quiet), "late read-only restriction fails revalidation before any writes");
                Check(intact(), "read-only preflight leaves both worlds and files in place");
            }
            finally { File.SetAttributes(added, FileAttributes.Normal); }
            using (File.Open(servers, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Blocked(() => Migration.PreviewRollback(b, id, Quiet), "a shared read handle prevents undo");
                Check(intact(), "shared read preflight leaves all files in place");
            }
            FileStream late = null;
            try
            {
                Blocked(() => Migration.Apply(undo, s => {
                    if (s.StartsWith("正在回滚 ") && s.EndsWith("servers.dat"))
                        late = File.Open(servers, FileMode.Open, FileAccess.Read, FileShare.Read);
                }), "detect a newly acquired lock midway through undo");
                Check(late != null && intact(), "compensate an overwritten and a newly added file on late failure");
            }
            finally { if (late != null) late.Dispose(); }
            bool firstMoved = false;
            try
            {
                Migration.Apply(undo, s => {
                    if (s == @"正在撤回存档 saves\B")
                    {
                        firstMoved = File.Exists(reverted);
                        throw new IOException("simulated interruption");
                    }
                });
                throw new Exception("expected world rollback interruption");
            }
            catch (IOException error)
            {
                Check(firstMoved && intact() && error.Message.Contains("已完成 4 项") && error.Message.Contains("待回滚 5 项") &&
                    error.Message.Contains("重新预览") && error.Message.Contains(@"reverted\saves") &&
                    Directory.GetFiles(backup, "rollback-*.txt").Length == 2, "restore first world, show recovery counts and record progress");
            }
            Check(Migration.PreviewRollback(b, id, Quiet).Count == 5, "failed undo can be previewed again in full");
            late = null;
            try
            {
                Blocked(() => Migration.Apply(undo, s => {
                    if (s == @"正在撤回存档 saves\A")
                        late = File.Open(world, FileMode.Open, FileAccess.Read, FileShare.Read);
                }), "detect a newly opened level.dat just before moving its world");
                Check(late != null && intact(), "world access failure restores the ordinary files");
            }
            finally { if (late != null) late.Dispose(); }
            Migration.Apply(Migration.PreviewRollback(b, id, Quiet), Quiet);
            Check(File.ReadAllText(opt) == "default" && !File.Exists(added) && !File.Exists(servers) &&
                File.Exists(reverted) && !File.Exists(world) && Migration.PreviewRollback(b, id, Quiet).Count == 0 &&
                Directory.GetDirectories(backup, "rollback-*").Length == 0, "successful retry cleans private scratch files and preserves reverted worlds");

            var c = Make("Recovery-External", "10.3", false, false);
            var protectedFile = Put(c.Game, "options.txt", "untouched");
            string interrupted = Migration.Apply(Migration.Preview(a, c, Quiet), Quiet);
            string interruptedId = Path.GetFileName(interrupted);
            try
            {
                Migration.Apply(Migration.PreviewRollback(c, interruptedId, Quiet), s => {
                    if (s.StartsWith("正在回滚 2 /"))
                    {
                        File.WriteAllText(protectedFile, "external");
                        throw new IOException("simulated mid-undo edit");
                    }
                });
                throw new Exception("expected interrupted compensation");
            }
            catch (IOException ex)
            {
                string scratch = Directory.GetDirectories(interrupted, "rollback-*").Single();
                Check(ex.Message.Contains("需核对 1 项") && File.ReadAllText(protectedFile) == "external" &&
                    File.ReadAllText(Directory.GetFiles(scratch, "*.after").Single()) == "personal",
                    "failed compensation protects external edits and the retained migrated copy");
            }
            Blocked(() => Migration.PreviewRollback(c, interruptedId, Quiet), "retry does not overwrite a concurrent external edit");
        }

        static string JsonMerge(string oldBase, string newBase, string from, string to, out string note)
        {
            var u = Encoding.UTF8;
            var output = SettingDocument.Merge(u.GetBytes(oldBase), u.GetBytes(newBase),
                u.GetBytes(from), u.GetBytes(to), true, out note);
            return output == null ? to : u.GetString(output);
        }

        static void TestJsonIdentity()
        {
            const string a = "{\"id\":\"A\",\"n\":1}";
            const string b = "{\"id\":\"B\",\"n\":1}";
            const string before = "[" + a + "," + b + "]";
            const string reversed = "[" + b + "," + a + "]";
            string updatedA = a.Replace(":1", ":2");
            string editedB = b.Replace(":1", ":4");
            string note;
            Check(JsonMerge(before, reversed, "[" + updatedA + "," + b + "]", reversed, out note) ==
                "[" + b + "," + updatedA + "]", "match JSON objects by id after an upstream reorder");
            Check(JsonMerge(before, before, "[" + b + "," + updatedA + "]", "[" + editedB + "," + a + "]", out note) ==
                "[" + editedB + "," + updatedA + "]", "independent reordering in source and target preserves target changes");
            string customA = a.Replace(":1", ":5");
            Check(JsonMerge(before, reversed, "[" + updatedA + "," + editedB + "]", "[" + b + "," + customA + "]", out note) ==
                "[" + editedB + "," + customA + "]" && note.Contains("保留目标"), "a conflicting id keeps the target value while a sibling merges");
            const string duplicate = "[" + a + "," + a + "]";
            string container = "{\"unrelated\":1,\"items\":" + duplicate + "}";
            string edited = container.Replace(":1", ":3");
            Check(JsonMerge(container, container, edited, container, out note) == container.Replace("unrelated\":1", "unrelated\":3") &&
                note.Contains("对象数组"), "skip an ambiguous array but merge independent fields with a diagnostic");
            foreach (var reference in new[] { duplicate, "[{\"n\":1},{\"n\":1}]", "[{\"id\":\"\",\"n\":1}]" })
            {
                try
                {
                    JsonMerge(reference, reference, reference.Replace(":1", ":3"), reference, out note);
                    throw new Exception("Did not reject ambiguous array");
                }
                catch (InvalidDataException ex) { Check(ex.Message.Contains("对象数组"), "missing, empty or duplicate identity has a clear skip reason"); }
            }
            const string nested = "{\"rows\":[{\"id\":2,\"items\":[{\"uuid\":\"z\",\"n\":1},{\"uuid\":\"y\",\"n\":5}]}]}";
            const string reordered = "{\"rows\":[{\"id\":2,\"items\":[{\"uuid\":\"y\",\"n\":5},{\"uuid\":\"z\",\"n\":1}]}]}";
            Check(JsonMerge(nested, reordered, nested.Replace(":1", ":9"), reordered, out note) == reordered.Replace(":1", ":9"),
                "nested integer id and uuid matching preserves format and order");
            try
            {
                JsonMerge(before, reversed, duplicate.Replace(":1", ":3"), reversed, out note);
                throw new Exception("Did not reject duplicate source identities");
            }
            catch (InvalidDataException ex) { Check(ex.Message.Contains("对象数组"), "source cannot substitute an identity"); }
            try
            {
                string changed = container.Replace("\"n\":1", "\"flag\":true");
                JsonMerge(container, changed, edited, changed, out note);
                throw new Exception("An ambiguous array hid a structural change");
            }
            catch (InvalidDataException ex) { Check(ex.Message.Contains("层级"), "a hidden schema change invalidates the whole configuration"); }
            try
            {
                const string original = "[{\"id\":1,\"uuid\":\"x\",\"n\":1},{\"id\":2,\"uuid\":\"y\",\"n\":1}]";
                string swapped = original.Replace("\"x\"", "\"temp\"").Replace("\"y\"", "\"x\"").Replace("\"temp\"", "\"y\"");
                JsonMerge(original, swapped, original.Replace("\"n\":1", "\"n\":2"), swapped, out note);
                throw new Exception("Conflicting identity fields must not match");
            }
            catch (InvalidDataException ex) { Check(ex.Message.Contains("对象数组"), "disagreeing id and uuid associations are skipped"); }
        }

        static void TestClientBoundary()
        {
            var client = Make("Server-Client", "10.1", false, false);
            var server = Make("Server-Marked", "10.2", true, false);
            Put(client.Game, "options.txt", "client");
            Put(server.Game, "options.txt", "old");
            var plan = Migration.Preview(client, server, Quiet);
            string id = Path.GetFileName(Migration.Apply(plan, Quiet));
            Put(server.Game, "server.properties", "level-name=world");
            Put(server.Game, "eula.txt", "eula=false");
            Put(server.Game, "startserver-java9.bat", "");
            Blocked(() => GameInstance.Open(server.Root), "server markers block Prism root misselection");
            Blocked(() => GameInstance.Open(server.Game), "server markers block direct game path");
            Blocked(() => Migration.Preview(client, server, Quiet), "engine rechecks a server even with an old instance object");
            Blocked(() => Migration.Preview(server, client, Quiet), "server is not used as source");
            Blocked(() => Migration.Apply(plan, Quiet), "a client that became a server cannot accept a stale plan");
            var recover = GameInstance.OpenForRollback(server.Root);
            Check(Migration.Backups(recover).Single() == id, "existing backup on a newly recognized server is accessible");
            Migration.Apply(Migration.PreviewRollback(recover, id, Quiet), Quiet);
            Check(File.ReadAllText(Path.Combine(server.Game, "options.txt")) == "old", "old server-side mistake can still be rolled back");
            var marker = Make("Server-Single", "10.1", false, false);
            Put(marker.Game, "eula.txt", "one marker");
            Check(GameInstance.Open(marker.Game).Game == marker.Game, "one generic marker alone does not exclude a client");
            Put(marker.Game, "StartServer.sh", "");
            Blocked(() => GameInstance.Open(marker.Game), "launcher script plus server marker is blocked");
        }

        static void TestPreviewOptions()
        {
            var a = Make("Selection-A", "10.1", false, false);
            var b = Make("Selection-B", "10.2", false, false);
            var personal = Put(a.Game, "options.txt", "custom options");
            var old = Put(b.Game, "options.txt", "old");
            var online = Put(a.Game, @"journeymap\data\mp\r\map.png", "mp");
            var nei = Put(a.Game, @"saves\NEI\global\list", "nei");
            Put(a.Game, @"saves\World\level.dat", "world");
            Put(a.Game, @"journeymap\data\sp\World\map.png", "sp");
            var plan = Migration.PreviewWithOptions(a, b, Quiet, new PreviewOptions { IncludeWorlds = false });
            Check(!plan.IncludeWorlds && plan.Files.Count == 3 && !plan.Files.Any(x => x.Category == Worlds.Label ||
                x.Path.Contains(@"\sp\")), "exclude single-player worlds and their maps without dropping multiplayer or NEI");
            long expected = new[] { personal, online, nei }.Sum(path => new FileInfo(path).Length);
            Check(plan.WriteBytes == expected && plan.BackupBytes == new FileInfo(old).Length &&
                plan.RequiredBytes == expected + plan.BackupBytes && plan.AvailableBytes > 0 &&
                !plan.InsufficientSpace && Storage.Format(1536) == "1.5 KiB", "measure only changed bytes and original backup space on target disk");
            plan.WriteBytes = Int64.MaxValue / 2;
            Check(plan.InsufficientSpace, "preview flags insufficient space");
            Blocked(() => Migration.Apply(plan, Quiet), "space recheck rejects an oversized plan before any game writes");
            Check(!Directory.Exists(b.BackupRoot) && File.ReadAllText(old) == "old", "no backups or edits on failed space check");
            plan.WriteBytes = expected;
            var id = Path.GetFileName(Migration.Apply(plan, Quiet));
            Check(File.Exists(Path.Combine(b.Game, @"saves\NEI\global\list")) && !Directory.Exists(Path.Combine(b.Game, @"saves\World")) &&
                !Directory.Exists(Path.Combine(b.Game, @"journeymap\data\sp")), "world opt-out enforced in the actual migration");
            var next = Migration.PreviewWithOptions(a, b, Quiet, new PreviewOptions { IncludeWorlds = false });
            Check(next.RequiredBytes == 0 && next.Count == 0, "unchanged files do not contribute to required space");
            var undo = Migration.PreviewRollback(b, id, Quiet);
            Check(undo.WriteBytes == plan.BackupBytes && undo.BackupBytes == 0, "rollback estimates the staged originals");
            using (var stop = new CancellationTokenSource())
            {
                try
                {
                    Migration.PreviewWithOptions(a, b, line => { if (line.Contains("存档")) stop.Cancel(); },
                        new PreviewOptions { Token = stop.Token });
                    throw new Exception("preview did not cancel");
                }
                catch (OperationCanceledException)
                {
                    Check(!Directory.Exists(Path.Combine(b.Game, @"saves\World")) && Migration.Backups(b).Single() == id,
                        "cancel world comparison without creating a partial plan or backup");
                }
                try
                {
                    Migration.PreviewUndo(b, id, Quiet, stop.Token);
                    throw new Exception("undo preview did not cancel");
                }
                catch (OperationCanceledException) { Check(true, "cancel rollback preview before changes"); }
            }
            Migration.Apply(undo, Quiet);
            Check(File.ReadAllText(old) == "old", "target lock released after preview cancellation");
            var c = Make("Cancel-Library-A", "73.2.0", false, false);
            var d = Make("Cancel-Library-B", "73.2.1", false, false);
            using (var cancel = new CancellationTokenSource())
            {
                var cache = Path.Combine(root, "partial-cache");
                var library = new ConfigLibrary(cache, (address, cap) => { cancel.Cancel(); return new byte[] { 1 }; });
                try
                {
                    Migration.PreviewWithOptions(c, d, Quiet, new PreviewOptions {
                        Token = cancel.Token, Library = library, DownloadMissing = true
                    });
                    throw new Exception("library cancellation was swallowed");
                }
                catch (OperationCanceledException) { Check(!Directory.Exists(cache), "cancel download without caching incomplete content"); }
            }
        }
    }
}
