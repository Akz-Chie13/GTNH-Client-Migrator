using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace GtnhMigrator
{
    internal static partial class Tests
    {
        static string root;
        static readonly Action<string> Quiet = s => { };
        static int passed;

        static void Check(bool ok, string description)
        {
            if (!ok) throw new Exception("FAIL: " + description);
            Console.WriteLine("PASS: " + description);
            passed++;
        }

        static void Blocked(Action test, string description)
        {
            try { test(); }
            catch (IOException) { Check(true, description); return; }
            throw new Exception("Did not block: " + description);
        }

        static string Put(string dir, string relative, string contents)
        {
            string path = Path.Combine(dir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, contents, Encoding.UTF8);
            return path;
        }

        static GameInstance Make(string folder, string version, bool prism, bool legacy)
        {
            string path = Path.Combine(root, folder);
            if (prism) Put(path, "instance.cfg", "name=GTNH " + version);
            string game = prism ? Path.Combine(path, legacy ? "minecraft" : ".minecraft") : path;
            if (legacy) Put(game, @"config\GTNewHorizons\dreamcraft.cfg", "general {\n    S:ModPackVersion=" + version + "\n}");
            else Put(game, @"config\DreamCoreMod.properties", "# GTNH\n displayedModpackVersion = " + version);
            return GameInstance.Open(path);
        }

        static void Legacy(GameInstance source, GameInstance target, string id)
        {
            var psi = new ProcessStartInfo("powershell.exe", @"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File tests\Legacy.ps1") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            };
            psi.EnvironmentVariables["TEST_SOURCE"] = source.Root;
            psi.EnvironmentVariables["TEST_TARGET"] = target.Root;
            psi.EnvironmentVariables["TEST_BACKUP"] = id ?? "";
            using (var process = Process.Start(psi))
            {
                var log = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new Exception("Legacy engine failed: " + log);
            }
        }

        static void Run()
        {
            var source = Make(@"Prism 便携版\自定义实例\GTNH 2.9.0", "2.9.0", true, false);
            var target = Make(@"其他启动器\.minecraft\versions\GTNH 2.9.1", "2.9.1", false, true);
            var old = Make(@"MultiMC\instances\GTNH 2.8", "2.8", true, true);
            string prism = Path.Combine(root, "Prism 便携版");
            Put(prism, "prismlauncher.cfg", "InstanceDir=自定义实例");
            Check(Discovery.FindUnder(prism).Single().Game == source.Game, "custom Prism InstanceDir");
            Check(Discovery.FindUnder(Path.Combine(root, "其他启动器")).Single().Game == target.Game, "isolated versions folder");
            Check(GameInstance.Open(source.Game).Root == source.Root && GameInstance.Open(old.Game).Root == old.Root,
                "Prism game path and root share a backup location");
            Check(GameInstance.Open("\"" + target.Game + "\\\"").Version == "2.9.1", "quoted direct game path and legacy version");
            var plain = Make(@"游戏\.minecraft", "2.9.0", false, false);
            Check(GameInstance.Open(Path.Combine(root, "游戏")).Root == plain.Game, "non-Prism .minecraft without instance.cfg");
            Blocked(() => GameInstance.Open(root), "unknown directory rejected");
            Blocked(() => Migration.Preview(source, GameInstance.Open(source.Game), Quiet), "same instance via two paths");
            var nested = Make(@"游戏\.minecraft\journeymap\data\child", "2.9.1", false, false);
            Blocked(() => Migration.Preview(plain, nested, Quiet), "overlapping game data");
            var shared = Make(@"共享目录\.minecraft", "2.9.0", false, false);
            var isolated = Make(@"共享目录\.minecraft\versions\GTNH 2.9.1", "2.9.1", false, false);
            string sharedFile = Put(shared.Game, "options.txt", "shared");
            string privateFile = Put(isolated.Game, "options.txt", "isolated");
            string sharedId = Path.GetFileName(Migration.Apply(Migration.Preview(shared, isolated, Quiet), Quiet));
            Check(File.ReadAllText(privateFile) == "shared", "shared .minecraft to isolated versions directory");
            Migration.Apply(Migration.PreviewRollback(isolated, sharedId, Quiet), Quiet);
            Check(File.ReadAllText(privateFile) == "isolated" && File.ReadAllText(sharedFile) == "shared",
                "rollback isolated version without affecting the shared game");
            Check(Migration.Preview(isolated, shared, Quiet).Replaces == 1, "isolated to shared comparison");
            string blocker = Put(isolated.Game, "journeymap", "a file in place of a folder");
            Put(shared.Game, @"journeymap\config\settings", "preferences");
            Blocked(() => Migration.Preview(shared, isolated, Quiet), "file blocking a required folder");
            Check(File.Exists(blocker), "preserve conflicting files");
            Check(Migration.Preview(source, target, Quiet).Files.Count == 0, "empty source");
            string options = Put(source.Game, "options.txt", "new");
            Put(source.Game, "optionsnf.txt", "nf");
            Put(source.Game, "servers.dat", "unchanged");
            Put(source.Game, @"journeymap\data\mp\地图 [主服]\w.json", "waypoint");
            Put(source.Game, @"journeymap\config\a", "config");
            Put(source.Game, @"journeymap\icon\b", "icon");
            Put(source.Game, @"visualprospecting\data", "ore");
            Put(source.Game, @"TCNodeTracker\nodes", "nodes");
            Put(source.Game, @"saves\NEI\global\bookmarks.ini", "recipe");
            Put(source.Game, @"saves\not-a-world\unrelated.txt", "do not copy");
            Put(source.Game, @"mods\ignored.jar", "do not copy");
            string dest = Put(target.Game, "options.txt", "original");
            Put(target.Game, "servers.dat", "unchanged");
            string local = Put(target.Game, @"journeymap\data\local", "private");
            var plan = Migration.Preview(source, target, Quiet);
            Check(plan.Files.Count == 9 && plan.Adds == 7 && plan.Replaces == 1, "full BAT allowlist and SHA-256 comparison");
            Check(!Directory.Exists(target.BackupRoot) && File.ReadAllText(dest) == "original", "preview does not write");
            File.WriteAllText(options, "modified");
            Blocked(() => Migration.Apply(plan, Quiet), "source edited after preview");
            File.WriteAllText(options, "new", Encoding.UTF8);
            File.WriteAllText(dest, "modified");
            Blocked(() => Migration.Apply(plan, Quiet), "destination edited after preview");
            File.WriteAllText(dest, "original", Encoding.UTF8);
            Check(Migration.Backups(target).Length == 0, "staging failures do not publish backups");
            string backup = Migration.Apply(plan, Quiet);
            string id = Path.GetFileName(backup);
            string added = Path.Combine(target.Game, "optionsnf.txt");
            Check(Migration.Backups(target).Single() == id && File.ReadAllText(dest) == "new" &&
                File.ReadAllText(added) == "nf" && File.ReadAllText(local) == "private", "cross-launcher migration, backup and merge");
            Check(!File.Exists(Path.Combine(target.Game, @"saves\not-a-world\unrelated.txt")) &&
                !Directory.Exists(Path.Combine(target.Game, "mods")), "non-world save folders and mods excluded");
            Check(Migration.Preview(source, target, Quiet).Count == 0, "idempotent second scan");
            var undo = Migration.PreviewRollback(target, id, Quiet);
            File.WriteAllText(added, "edited");
            Blocked(() => Migration.Apply(undo, Quiet), "post-preview edit blocks entire rollback");
            Check(File.ReadAllText(dest) == "new", "no partial restore on a conflict");
            File.WriteAllText(added, "nf", Encoding.UTF8);
            string before = Path.Combine(backup, @"before\options.txt");
            File.WriteAllText(before, "damaged");
            Blocked(() => Migration.PreviewRollback(target, id, Quiet), "damaged backup");
            File.WriteAllText(before, "original", Encoding.UTF8);
            string manifest = Path.Combine(backup, "manifest.json");
            string json = File.ReadAllText(manifest);
            File.WriteAllText(manifest, json.Replace("optionsnf.txt", @"journeymap\\data\\..\\..\\no.txt"));
            Blocked(() => Migration.PreviewRollback(target, id, Quiet), "traversal in a manifest");
            File.WriteAllText(manifest, json.Replace("optionsnf.txt", "bad.txt"));
            Blocked(() => Migration.PreviewRollback(target, id, Quiet), "out-of-scope manifest");
            File.WriteAllText(manifest, json, Encoding.UTF8);
            Migration.Apply(undo, Quiet);
            Check(!File.Exists(added) && File.ReadAllText(dest) == "original" && File.ReadAllText(local) == "private",
                "rollback restores originals and removes additions");
            Check(Migration.PreviewRollback(target, id, Quiet).Count == 0, "repeat rollback is a no-op");
            Blocked(() => Migration.Apply(plan, s => {
                if (s.StartsWith("正在迁移 2 /")) File.WriteAllText(added, "created by another process");
            }), "late conflict during write");
            Check(File.ReadAllText(dest) == "original" && File.ReadAllText(added) == "created by another process",
                "automatic undo preserves outside edits");

            var other = Make(@"其他目录\instances\兼容测试", "2.8", true, false);
            Put(other.Game, "options.txt", "old version");
            string newId = Path.GetFileName(Migration.Apply(Migration.Preview(source, other, Quiet), Quiet));
            Legacy(source, other, newId);
            Check(File.ReadAllText(Path.Combine(other.Game, "options.txt")) == "old version" &&
                !File.Exists(Path.Combine(other.Game, "optionsnf.txt")), "BAT can roll back EXE migration");
            Put(old.Game, "options.txt", "from legacy");
            Legacy(old, other, null);
            string oldId = Migration.Backups(other).Single(x => x != newId);
            Migration.Apply(Migration.PreviewRollback(other, oldId, Quiet), Quiet);
            Check(File.ReadAllText(Path.Combine(other.Game, "options.txt")) == "old version", "EXE can roll back BAT migration");

            TestOtherVolume(source);
            TestWorlds();
            TestSettings();
            TestLibrary();
            TestUpdates();
            TestAcceptance();
            Put(source.Game, @"saves\测试世界\level.dat", "level");
            Put(source.Game, @"saves\测试世界\region\r.0.0.mca", "region");
            TestWindow(source, target);
        }

        static void TestOtherVolume(GameInstance source)
        {
            string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
            string sibling = Path.Combine(temp, "GTNH-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var target = Make(sibling, "2.9.1", false, false);
                var original = Put(target.Game, "servers.dat", "local");
                string deep = @"journeymap\data\mp\" + new string('x', 85) + @"\DIM0\day\images\1,2,3.png";
                Put(source.Game, deep, "sample tile");
                string backup = Migration.Apply(Migration.Preview(source, target, Quiet), Quiet);
                Check(File.ReadAllText(Path.Combine(target.Game, deep)) == "sample tile" &&
                    File.ReadAllText(original) == "unchanged", "copy to temporary drive with long map paths (" +
                    Path.GetPathRoot(source.Game) + " -> " + Path.GetPathRoot(target.Game) + ")");
                var undo = Migration.PreviewRollback(target, Path.GetFileName(backup), Quiet);
                Migration.Apply(undo, Quiet);
                Check(!File.Exists(Path.Combine(target.Game, deep)) && File.ReadAllText(original) == "local",
                    "restore from target volume");
            }
            finally
            {
                if (Directory.Exists(sibling) && Path.GetDirectoryName(Path.GetFullPath(sibling)) == temp)
                    Directory.Delete(sibling, true);
            }
        }

        static partial void TestWindow(GameInstance source, GameInstance target);

        [STAThread]
        static int Main()
        {
            string parent = Path.GetFullPath(Path.Combine("build", "test-data"));
            root = Path.Combine(parent, Guid.NewGuid().ToString("N"));
            try
            {
                Run();
                Console.WriteLine("{0} checks passed.", passed);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally
            {
                if (Directory.Exists(root) && Path.GetDirectoryName(Path.GetFullPath(root)) == parent)
                    Directory.Delete(root, true);
            }
        }
    }
}
