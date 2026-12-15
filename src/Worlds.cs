using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace GtnhMigrator
{
    // Treat each save as a unit. Never merge region files from different worlds.
    internal static class Worlds
    {
        public const string Label = "单人世界";
        const string Saves = "saves";

        public static bool IsWorldFile(string path)
        {
            string[] parts = path.Split('\\');
            return parts.Length >= 3 && Paths.Compare.Equals(parts[0], Saves) &&
                !Paths.Compare.Equals(parts[1], "NEI") && !Excluded(path);
        }

        static bool Excluded(string path)
        {
            return Paths.Compare.Equals(Path.GetFileName(path), "session.lock") ||
                Scope.IsMod(path);
        }

        static string Root(string path)
        {
            return path.Substring(0, path.IndexOf('\\', Saves.Length + 1));
        }

        static bool IsLevel(string path)
        {
            return Paths.Compare.Equals(path, "level.dat") || Paths.Compare.Equals(path, "level.dat_old");
        }

        static List<string> ListWorlds(string game, CancellationToken token)
        {
            string saves = Paths.Child(game, Saves);
            var dirs = new List<string>();
            if (Paths.IsDirectory(saves))
                foreach (var dir in Directory.EnumerateDirectories(saves))
                {
                    token.ThrowIfCancellationRequested();
                    string name = Path.GetFileName(dir);
                    Paths.ValidatePart(name);
                    if (Paths.Compare.Equals(name, "NEI") || !Paths.IsDirectory(dir)) continue;
                    if (Paths.IsFile(Paths.Child(dir, "level.dat")) || Paths.IsFile(Paths.Child(dir, "level.dat_old")))
                        dirs.Add(Path.Combine(Saves, name));
                }
            return dirs.OrderBy(x => x, Paths.Compare).ToList();
        }

        // During rollback, even a newly created file that was never in the preview
        // must prevent moving the world out of the target instance.
        enum Check { Source, Duplicate, Exact, Inventory }

        static bool Matches(string game, string folder, IList<Change> files, Check check,
            CancellationToken token = default(CancellationToken))
        {
            string world = Paths.Child(game, folder);
            if (!Paths.IsDirectory(world)) return false;
            var expected = files.ToDictionary(f => f.Path.Substring(Root(f.Path).Length + 1), Paths.Compare);
            foreach (var path in Scope.Walk(game, folder, token))
            {
                if (check == Check.Source && Excluded(path)) continue;
                if (check == Check.Duplicate && Paths.Compare.Equals(Path.GetFileName(path), "session.lock")) continue;
                string local = path.Substring(folder.Length + 1);
                Change file;
                if (!expected.TryGetValue(local, out file)) return false;
                if (check == Check.Exact)
                {
                    // A game may have opened a region after preflight. Require
                    // exclusive read access again just before moving the directory.
                    using (var input = File.Open(Paths.Child(game, path), FileMode.Open, FileAccess.Read, FileShare.None))
                        if (Migration.Hash(input) != file.After) return false;
                }
                else if (check != Check.Inventory)
                {
                    long length;
                    if (Migration.Hash(Paths.Child(game, path), token, out length) != file.After) return false;
                }
                expected.Remove(local);
            }
            return expected.Count == 0;
        }

        public static void Preview(Plan plan, Action<string> report, CancellationToken token)
        {
            var roots = ListWorlds(plan.Source.Game, token);
            var reserved = new HashSet<string>(roots, Paths.Compare);
            foreach (string root in roots)
            {
                var files = new List<Change>();
                foreach (string path in Scope.Walk(plan.Source.Game, root, token))
                {
                    if (Excluded(path)) continue;
                    report("正在比较存档 " + Path.GetFileName(root) + " · " + (files.Count + 1));
                    long length;
                    string hash = Migration.Hash(Paths.Child(plan.Source.Game, path), token, out length);
                    if (hash == "") throw new IOException("存档文件已移除，请关闭游戏并重新预览。\n" + path);
                    files.Add(new Change { Category = Label, Path = path, SourcePath = path, Before = "", After = hash,
                        IncomingBytes = length });
                }
                if (!files.Any(x => IsLevel(x.Path.Substring(root.Length + 1))))
                    throw new IOException("存档缺少 level.dat 或 level.dat_old。\n" + root);

                bool same = false;
                string dest = root;
                for (int index = 1; ; index++)
                {
                    token.ThrowIfCancellationRequested();
                    if (index > 1)
                    {
                        string suffix = index == 2 ? " (迁移)" : " (迁移 " + (index - 1) + ")";
                        dest = root + suffix;
                        if (reserved.Contains(dest)) continue;
                    }
                    string full = Paths.Child(plan.Target.Game, dest);
                    if (!Paths.Attributes(full).HasValue) break;
                    if (Matches(plan.Target.Game, dest, files, Check.Duplicate, token)) { same = true; break; }
                }
                reserved.Add(dest);
                plan.WorldNames.Add(Path.GetFileName(root), Path.GetFileName(dest));
                if (!same && dest != root) plan.RenamedWorlds.Add(root + " → " + dest);
                foreach (var file in files)
                {
                    file.Path = dest + file.SourcePath.Substring(root.Length);
                    file.Action = same ? "Unchanged" : "Add";
                    if (same) file.Before = file.After;
                    if (dest != root) file.Note = "目标同名，来源为 " + root;
                }
                plan.Files.AddRange(files);
            }
        }

        public static IEnumerable<IGrouping<string, Change>> Groups(IEnumerable<Change> files)
        {
            return files.Where(x => x.Category == Label).GroupBy(f => Root(f.Path), Paths.Compare);
        }

        public static void ValidateTargets(Plan plan, List<Change> changes, bool staged)
        {
            foreach (var group in Groups(changes))
            {
                string from = Root(group.First().SourcePath);
                if (Paths.Attributes(Paths.Child(plan.Target.Game, group.Key)).HasValue)
                    throw new IOException("目标存档目录已经存在，请重新预览。\n" + group.Key);
                if (staged && !Matches(plan.Source.Game, from, group.ToList(), Check.Source))
                    throw new IOException("来源存档在预览后发生变化，请关闭游戏并重新预览。\n" + from);
            }
        }

        public static void Install(Plan plan, List<Change> changes, string backup, List<Change> applied, Action<string> report)
        {
            foreach (var group in Groups(changes))
            {
                report("正在写入完整存档 " + group.Key);
                var staged = Paths.Child(backup, "incoming");
                if (!Matches(staged, group.Key, group.ToList(), Check.Exact))
                    throw new IOException("暂存的存档不完整。\n" + group.Key);
                Directory.CreateDirectory(Paths.Child(plan.Target.Game, Saves));
                Directory.Move(Paths.Child(staged, group.Key), Paths.Child(plan.Target.Game, group.Key));
                applied.AddRange(group);
            }
        }

        public static bool MatchesExisting(string game, string folder, IList<Change> files)
        {
            return Matches(game, folder, files, Check.Duplicate);
        }

        public static void ValidateRollback(GameInstance target, string backup, IEnumerable<Change> files,
            CancellationToken token = default(CancellationToken))
        {
            foreach (var group in Groups(files))
            {
                if (group.Any(x => x.Before != "") ||
                    !group.Any(x => IsLevel(x.Path.Substring(group.Key.Length + 1))))
                    throw new IOException("存档备份清单不完整或操作类型无效。\n" + group.Key);
                string folder = Paths.Child(target.Game, group.Key);
                if (!Paths.Attributes(folder).HasValue) continue;
                if (Paths.Attributes(Paths.Child(backup, @"reverted\" + group.Key)).HasValue ||
                    !Matches(target.Game, group.Key, group.ToList(), Check.Inventory, token))
                    throw new IOException("存档中有新增、缺失或改动的文件，已停止回滚。\n" + group.Key);
            }
        }

        public static void MoveIntact(string from, string to, string folder, IList<Change> files)
        {
            if (!Matches(from, folder, files, Check.Exact))
                throw new IOException("存档内容已变化，已停止回滚。\n" + folder);
            string dest = Paths.Child(to, folder);
            if (Paths.Attributes(dest).HasValue) throw new IOException("存档位置已被占用。\n" + dest);
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            Directory.Move(Paths.Child(from, folder), dest);
        }
    }
}
