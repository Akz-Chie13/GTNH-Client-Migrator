using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace GtnhMigrator
{
    // JourneyMap's multiplayer and shared files use the normal merge policy.
    // A single-player map belongs to one specific save, including its waypoints.
    internal static class WorldMaps
    {
        public const string Label = "JourneyMap 地图与路标";
        public const string Folder = @"journeymap\data\sp";

        static bool Occupied(string game, string folder, CancellationToken token)
        {
            string path = Paths.Child(game, folder);
            return Paths.Attributes(path).HasValue &&
                (!Paths.IsDirectory(path) || Scope.Walk(game, folder, token).Any());
        }

        public static void Preview(Plan plan, Action<string> report, CancellationToken token)
        {
            string parent = Paths.Child(plan.Source.Game, Folder);
            if (!Paths.IsDirectory(parent)) return;
            var existing = new HashSet<string>(Worlds.Groups(plan.Files).Where(g => !g.First().Writes)
                .Select(g => Path.GetFileName(g.Key)), Paths.Compare);
            foreach (var item in Directory.EnumerateFileSystemEntries(parent))
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(item);
                string root = Path.Combine(Folder, name);
                var files = new List<Change>();
                try
                {
                    string dest;
                    bool known = plan.WorldNames.TryGetValue(name, out dest);
                    string reason = !known ? "找不到同名来源存档，无法确认地图归属" : null;
                    if (!Paths.IsDirectory(item))
                    {
                        plan.Files.Add(new Change { Category = Label, Path = root, Action = "Skip", Note = "无法确认单人地图归属" });
                        continue;
                    }
                    string mapped = Path.Combine(Folder, dest ?? name);
                    if (known && !existing.Contains(dest) && Occupied(plan.Target.Game, mapped, token))
                        reason = "目标已有独立的地图数据，已保留整份地图";
                    foreach (string path in Scope.Walk(plan.Source.Game, root, token))
                    {
                        if (Scope.IsMod(path)) continue;
                        var change = new Change { Category = Label, Path = mapped + path.Substring(root.Length),
                            SourcePath = path, Note = mapped == root ? null : "随存档另存，来源为 " + root };
                        files.Add(change);
                        if (reason != null) continue;
                        report("正在比较单人地图 · " + path);
                        change.After = Migration.Hash(Paths.Child(plan.Source.Game, path), token, out change.IncomingBytes);
                        if (change.After == "") throw new IOException("来源地图文件已移除");
                        change.Before = Migration.Hash(Paths.Child(plan.Target.Game, change.Path), token, out change.OriginalBytes);
                        if (change.Before != "" && change.Before != change.After)
                            reason = "同名地图或路标内容不同，已保留目标整份地图";
                        change.Action = change.Before == "" ? "Add" : "Unchanged";
                    }
                    if (reason != null)
                        foreach (var file in files) { file.Action = "Skip"; file.Note = reason; }
                    plan.Files.AddRange(files);
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                    plan.Files.Add(new Change { Category = Label, Path = root, Action = "Skip",
                        Note = "单人地图无法安全比对，已整组跳过 · " + ex.Message.Split('\n')[0] });
                }
            }
        }

        public static void ValidateTargets(Plan plan, List<Change> changes)
        {
            var maps = new HashSet<string>(changes.Where(f => f.Category == Label && f.SourcePath != null)
                .Select(f => f.Path.Split('\\')[3]), Paths.Compare);
            if (maps.Count == 0) return;
            foreach (var world in Worlds.Groups(plan.Files))
            {
                var name = Path.GetFileName(world.Key);
                if (!maps.Contains(name)) continue;
                if (world.First().Writes ? Occupied(plan.Target.Game, Path.Combine(Folder, name), CancellationToken.None) :
                    !Worlds.MatchesExisting(plan.Target.Game, world.Key, world.ToList()))
                    throw new IOException("目标世界或单人地图已变化，请重新预览。\n" + name);
            }
            // A map set is all-or-nothing, even when only a subset of its
            // files was missing at preview time and will be staged for writing.
            foreach (var file in plan.Files.Where(f => f.Category == Label && f.SourcePath != null &&
                f.Action == "Unchanged" && maps.Contains(f.Path.Split('\\')[3])))
            {
                Migration.Verify(Paths.Child(plan.Target.Game, file.Path), file.Before, "目标单人地图已变化，请重新预览。");
                Migration.Verify(Paths.Child(plan.Source.Game, file.SourcePath), file.After, "来源单人地图已变化，请重新预览。");
            }
        }
    }
}
