using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace GtnhMigrator
{
    internal sealed class Scope
    {
        public readonly string Label;
        public readonly string[] Files, Folders;

        Scope(string label, string files, params string[] folders)
        {
            Label = label;
            Files = files.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            Folders = folders;
        }

        public static readonly Scope[] All = {
            new Scope("游戏选项与按键", "options.txt|optionsnf.txt"),
            new Scope("服务器列表", "servers.dat"),
            new Scope("JourneyMap 地图与路标", "", @"journeymap\config", @"journeymap\data", @"journeymap\icon"),
            new Scope("VisualProspecting 矿脉", "", "visualprospecting"),
            new Scope("TCNodeTracker 神秘节点", "", "TCNodeTracker"),
            new Scope("NEI 全局数据", "", @"saves\NEI\global"),
            new Scope(Worlds.Label, ""),
            new Scope(PackSettings.Label, "")
        };

        public static bool IsMod(string path)
        {
            return Regex.IsMatch(path, @"\.(jar|litemod)(?:\.disabled)?\z", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(path, @"\\(?:mods|coremods|nestedmods)\\", RegexOptions.IgnoreCase);
        }

        public static string CategoryFor(string path, bool extended)
        {
            if (!String.IsNullOrEmpty(path) && !IsMod(path))
            {
                foreach (var scope in All)
                {
                    if (scope.Files.Contains(path, Paths.Compare)) return scope.Label;
                    if (scope.Folders.Any(x => path.StartsWith(x + "\\", StringComparison.OrdinalIgnoreCase)))
                        return scope.Label;
                }
                if (extended && Worlds.IsWorldFile(path)) return Worlds.Label;
                if (extended && PackSettings.IsSetting(path)) return PackSettings.Label;
            }
            throw new IOException("备份包含迁移范围以外的路径。\n" + path);
        }

        public static IEnumerable<string> Walk(string game, string folder)
        {
            string path = Paths.Child(game, folder);
            if (!Paths.Attributes(path).HasValue) yield break;
            if (!Paths.IsDirectory(path)) throw new IOException("数据目录被同名文件占用。\n" + path);
            foreach (string item in Directory.EnumerateFileSystemEntries(path))
            {
                var name = Path.GetFileName(item);
                Paths.ValidatePart(name);
                string relative = Path.Combine(folder, name);
                if (Paths.IsDirectory(item))
                {
                    foreach (var nested in Walk(game, relative)) yield return nested;
                }
                else yield return relative;
            }
        }

        public IEnumerable<string> Enumerate(string game)
        {
            foreach (string file in Files)
                if (Paths.IsFile(Paths.Child(game, file))) yield return file;
            foreach (string dir in Folders)
                foreach (string file in Walk(game, dir)) if (!IsMod(file)) yield return file;
        }
    }

    // Field names and empty hashes match the original BAT manifest.
    [DataContract]
    internal sealed class Change
    {
        [DataMember(IsRequired = true)] public string Path;
        [DataMember(IsRequired = true)] public string Before;
        [DataMember(IsRequired = true)] public string After;
        [DataMember] public string Category;
        [DataMember] public string Action;
        // Preview-only information. Never trust content or source paths from a manifest.
        public string SourcePath, SourceHash, Note;
        public byte[] Merged;
        public bool Writes { get { return Action == "Add" || Action == "Replace"; } }
    }

    [DataContract]
    internal sealed class Manifest
    {
        [DataMember(EmitDefaultValue = false)] public int Format;
        [DataMember(IsRequired = true)] public string Target;
        [DataMember] public string Game;
        [DataMember] public string Source;
        [DataMember(IsRequired = true)] public List<Change> Files;
    }

    internal sealed class Plan
    {
        public GameInstance Source, Target;
        public string BackupId, ManifestHash;
        public readonly List<Change> Files = new List<Change>();
        public readonly List<string> RenamedWorlds = new List<string>();
        public string SettingsStatus, SettingsSources;
        public int Skipped { get { return Files.Count(f => f.Action == "Skip"); } }
        public bool IsRollback { get { return BackupId != null; } }
        public int Adds { get { return Files.Count(f => f.Action == "Add"); } }
        public int Replaces { get { return Files.Count(f => f.Action == "Replace"); } }
        public int Count { get { return Adds + Replaces; } }
    }

    internal static class Migration
    {
        static readonly Regex ValidId = new Regex(@"\A[0-9]{8}-[0-9]{6}-[a-f0-9]{8}\z");
        static readonly Regex Digest = new Regex(@"\A[0-9A-F]{64}\z");
        static DataContractJsonSerializer Serializer()
        {
            return new DataContractJsonSerializer(typeof(Manifest),
                new DataContractJsonSerializerSettings { MaxItemsInObjectGraph = Int32.MaxValue });
        }

        internal static string Hash(Stream input)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
        }

        internal static string Hash(string file)
        {
            if (!Paths.IsFile(file)) return "";
            using (var stream = File.OpenRead(file)) return Hash(stream);
        }

        static void Verify(string file, string expected, string message)
        {
            if (Hash(file) != expected) throw new IOException(message + "\n" + file);
        }

        static T WithTarget<T>(GameInstance target, Func<T> work)
        {
            // A BAT process and this EXE must not modify the same instance concurrently.
            string key = Hash(new MemoryStream(Encoding.UTF8.GetBytes(target.Root.ToUpperInvariant())));
            using (var mutex = new Mutex(false, @"Local\GTNH-Client-Migrate-" + key))
            {
                bool locked;
                try { locked = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { locked = true; }
                if (!locked) throw new IOException("另一个迁移任务正在使用目标目录。");
                try
                {
                    target.Recheck();
                    return work();
                }
                finally { mutex.ReleaseMutex(); }
            }
        }

        public static Plan Preview(GameInstance source, GameInstance target, Action<string> report,
            string oldOriginal = null, string newOriginal = null, bool downloadMissing = false,
            ConfigLibrary library = null)
        {
            if (source.Overlaps(target) || target.Overlaps(source))
                throw new IOException("来源和目标重叠，请分别选择两个独立的 GTNH 游戏目录。");
            return WithTarget(target, () => {
                source.Recheck();
                var plan = new Plan { Source = source, Target = target };
                foreach (var scope in Scope.All)
                    foreach (var relative in scope.Enumerate(source.Game))
                    {
                        report("正在比较 " + (plan.Files.Count + 1) + " · " + relative);
                        string after = Hash(Paths.Child(source.Game, relative));
                        if (after == "") throw new IOException("来源文件已移除。\n" + relative);
                        string before = Hash(Paths.Child(target.Game, relative));
                        plan.Files.Add(new Change {
                            Path = relative, Category = scope.Label, Before = before, After = after,
                            Action = before == after ? "Unchanged" : before == "" ? "Add" : "Replace"
                        });
                    }
                Worlds.Preview(plan, report);
                PackSettings.Preview(plan, oldOriginal, newOriginal, report, downloadMissing, library ?? new ConfigLibrary());
                return plan;
            });
        }

        public static string[] Backups(GameInstance target)
        {
            string root = target.BackupRoot;
            if (!Paths.IsDirectory(root)) return new string[0];
            return Directory.GetDirectories(root)
                .Where(x => ValidId.IsMatch(Path.GetFileName(x)) && Paths.IsDirectory(x) &&
                    Paths.IsFile(Paths.Child(x, "manifest.json")))
                .Select(Path.GetFileName).OrderByDescending(x => x, StringComparer.Ordinal).ToArray();
        }

        static string Backup(GameInstance target, string id)
        {
            if (id == null || !ValidId.IsMatch(id)) throw new IOException("请选择有效的备份编号。");
            return Paths.Child(target.BackupRoot, id);
        }

        public static Plan PreviewRollback(GameInstance target, string id, Action<string> report)
        {
            return WithTarget(target, () => ReadRollback(target, id, report));
        }

        static Plan ReadRollback(GameInstance target, string id, Action<string> report)
        {
            string backup = Backup(target, id);
            var plan = new Plan { Target = target, BackupId = id };
            Manifest data;
            using (var stream = File.OpenRead(Paths.Child(backup, "manifest.json")))
            {
                plan.ManifestHash = Hash(stream);
                stream.Position = 0;
                // Windows PowerShell 5.1 writes a UTF-8 BOM.
                if (stream.ReadByte() != 0xEF || stream.ReadByte() != 0xBB || stream.ReadByte() != 0xBF)
                    stream.Position = 0;
                data = (Manifest)Serializer().ReadObject(stream);
            }
            if (data == null || data.Files == null || !Paths.Compare.Equals(data.Target, target.Root) ||
                (data.Game != null && !Paths.Compare.Equals(data.Game, target.Game)))
                throw new IOException("这份备份不属于当前目标目录，或缺少迁移清单。");
            var names = new HashSet<string>(Paths.Compare);
            foreach (var file in data.Files)
            {
                if (file == null || file.Before == null || !Digest.IsMatch(file.After ?? "") ||
                    (file.Before != "" && !Digest.IsMatch(file.Before)) || !names.Add(file.Path))
                    throw new IOException("备份清单中有无效或重复的记录。");
                file.Category = Scope.CategoryFor(file.Path, data.Format == 2);
                if (file.Category == PackSettings.Label && file.Before == "")
                    throw new IOException("配置备份缺少原件记录。\n" + file.Path);
                report("正在检查备份 " + (plan.Files.Count + 1) + " / " + data.Files.Count);
                file.Action = NeedsRestore(file, target, backup) ?
                    (file.Before == "" ? "Add" : "Replace") : "Unchanged";
                plan.Files.Add(file);
            }
            Worlds.ValidateRollback(target, backup, plan.Files);
            return plan;
        }

        static bool NeedsRestore(Change file, GameInstance target, string backup)
        {
            string current = Hash(Paths.Child(target.Game, file.Path));
            if (current == file.Before) return false;
            if (current != file.After)
                throw new IOException("迁移后这个文件已被改动，已停止回滚以保留更改。\n" + file.Path);
            if (file.Before != "")
                Verify(Paths.Child(backup, @"before\" + file.Path), file.Before, "备份文件缺失或损坏。");
            return true;
        }

        static void Stage(string from, string to, string expected)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            File.Copy(from, to, false);
            Verify(to, expected, "文件内容已变化，请重新预览。");
        }

        static void Restore(GameInstance target, string backup, IList<Change> files, Action<string> report)
        {
            Worlds.Revert(target, backup, files, report);
            files = files.Where(f => f.Category != Worlds.Label).ToList();
            for (int i = 0; i < files.Count; i++)
            {
                var file = files[i];
                report("正在回滚 " + (i + 1) + " / " + files.Count + " · " + file.Path);
                string dest = Paths.Child(target.Game, file.Path);
                if (file.Before == "")
                {
                    Verify(dest, file.After, "目标文件已变化，已停止回滚。");
                    File.Delete(dest);
                }
                else
                {
                    string temp = Paths.Child(backup, Guid.NewGuid().ToString("N") + ".tmp");
                    try
                    {
                        Stage(Paths.Child(backup, @"before\" + file.Path), temp, file.Before);
                        Verify(dest, file.After, "目标文件已变化，已停止回滚。");
                        File.Replace(temp, dest, null, true);
                    }
                    finally { File.Delete(temp); }
                }
            }
        }

        public static string Apply(Plan plan, Action<string> report)
        {
            if (plan.Count == 0) throw new IOException("没有需要处理的文件。");
            return WithTarget(plan.Target, () => {
                if (plan.IsRollback)
                {
                    var check = ReadRollback(plan.Target, plan.BackupId, report);
                    if (check.ManifestHash != plan.ManifestHash ||
                        !check.Files.Select(f => f.Action).SequenceEqual(plan.Files.Select(f => f.Action)))
                        throw new IOException("备份或目标文件发生变化，请重新预览。");
                    string backup = Backup(plan.Target, plan.BackupId);
                    Restore(plan.Target, backup, check.Files.Where(f => f.Writes).ToList(), report);
                    return backup;
                }
                return CopyPlan(plan, report);
            });
        }

        static string CopyPlan(Plan plan, Action<string> report)
        {
            plan.Source.Recheck();
            var changes = plan.Files.Where(f => f.Writes).OrderBy(f => f.Category == Worlds.Label).ToList();
            Worlds.ValidateTargets(plan, changes, false);
            string id = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string backup = Backup(plan.Target, id);
            if (Paths.Attributes(backup).HasValue) throw new IOException("备份编号冲突，请重试。");
            Directory.CreateDirectory(backup);

            // Stage every byte on the target volume. No game files change before the
            // complete, BAT-compatible recovery manifest has been flushed and published.
            string manifest = Paths.Child(backup, "manifest.json");
            try
            {
                for (int i = 0; i < changes.Count; i++)
                {
                    var file = changes[i];
                    report("正在备份 " + (i + 1) + " / " + changes.Count + " · " + file.Path);
                    string source = Paths.Child(plan.Source.Game, file.SourcePath ?? file.Path);
                    string staged = Paths.Child(backup, @"incoming\" + file.Path);
                    if (file.Merged == null) Stage(source, staged, file.After);
                    else
                    {
                        Verify(source, file.SourceHash, "来源配置已变化，请重新预览。");
                        Directory.CreateDirectory(Path.GetDirectoryName(staged));
                        using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write))
                            output.Write(file.Merged, 0, file.Merged.Length);
                        Verify(staged, file.After, "暂存的配置文件校验失败。");
                    }
                    if (file.Before != "")
                        Stage(Paths.Child(plan.Target.Game, file.Path),
                            Paths.Child(backup, @"before\" + file.Path), file.Before);
                }
                Worlds.ValidateTargets(plan, changes, true);
                using (var output = new FileStream(manifest + ".tmp", FileMode.CreateNew, FileAccess.Write))
                {
                    output.Write(new byte[] { 0xEF, 0xBB, 0xBF }, 0, 3);
                    Serializer().WriteObject(output, new Manifest {
                        Format = changes.Any(x => x.Category == Worlds.Label || x.Category == PackSettings.Label) ? 2 : 0,
                        Target = plan.Target.Root, Game = plan.Target.Game, Source = plan.Source.Game, Files = changes
                    });
                    output.Flush(true);
                }
                File.Move(manifest + ".tmp", manifest);
            }
            catch
            {
                DiscardStaging(backup, changes, true);
                throw;
            }

            var applied = new List<Change>();
            try
            {
                foreach (var file in changes.Where(x => x.Category != Worlds.Label))
                {
                    report("正在迁移 " + (applied.Count + 1) + " / " + changes.Count + " · " + file.Path);
                    string dest = Paths.Child(plan.Target.Game, file.Path);
                    string staged = Paths.Child(backup, @"incoming\" + file.Path);
                    Verify(staged, file.After, "暂存文件已变化，已停止迁移。");
                    Verify(dest, file.Before, "目标文件已变化，请重新预览。");
                    if (file.Before == "")
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        File.Move(staged, dest);
                    }
                    else File.Replace(staged, dest, null, true);
                    applied.Add(file);
                }
                Worlds.Install(plan, changes, backup, applied, report);
                return backup;
            }
            catch (Exception error)
            {
                try { Restore(plan.Target, backup, applied, report); }
                catch (Exception recovery)
                {
                    throw new IOException(error.Message + "\n自动回滚未完成。请检查备份。\n" + backup + "\n" + recovery.Message, error);
                }
                throw new IOException(error.Message + "\n本次已写入的文件均已撤销。", error);
            }
            finally { DiscardStaging(backup, changes, false, applied.Count); }
        }

        // Remove only files in this operation's private staging paths, never an
        // arbitrary directory tree. Once published, before/ and manifest stay intact.
        static void DiscardStaging(string backup, List<Change> changes, bool unpublished, int installed = 0)
        {
            try
            {
                var dirs = new HashSet<string>(Paths.Compare);
                foreach (string folder in unpublished ? new[] { "incoming", "before" } : new[] { "incoming" })
                    for (int i = 0; i < changes.Count; i++)
                    {
                        string relative = folder + "\\" + changes[i].Path;
                        string path = i < installed ? Path.Combine(backup, relative) : Paths.Child(backup, relative);
                        if (i >= installed && Paths.IsFile(path)) File.Delete(path);
                        string parent = Path.GetDirectoryName(path);
                        while (!Paths.Compare.Equals(parent, backup) && dirs.Add(parent))
                            parent = Path.GetDirectoryName(parent);
                    }
                foreach (var dir in dirs.OrderByDescending(x => x.Length))
                    if (Paths.IsDirectory(dir)) Directory.Delete(dir, false);
                if (unpublished)
                {
                    File.Delete(Paths.Child(backup, "manifest.json.tmp"));
                    Directory.Delete(backup, false);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
