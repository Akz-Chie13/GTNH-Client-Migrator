using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace GtnhMigrator
{
    // Keep the migrated version of every ordinary file until the last operation
    // succeeds. Whole worlds always move as a directory, in either direction.
    internal static class Rollback
    {
        sealed class Step
        {
            public Change File;
            public string Folder, Temp, Parked;
            public List<Change> World;
            public int Count { get { return World == null ? 1 : World.Count; } }
            public string Name { get { return World == null ? File.Path : Folder; } }
            public bool Done;
        }

        public static void CheckAccess(GameInstance target, Change file)
        {
            string path = Paths.Child(target.Game, file.Path);
            try
            {
                var attr = Paths.Attributes(path);
                if (!attr.HasValue) throw new IOException("文件已移除。");
                if (file.Category != Worlds.Label && (attr.Value & FileAttributes.ReadOnly) != 0)
                    throw new IOException("文件带有只读属性。");
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                throw new IOException("无法撤销此文件。请关闭占用它的程序，检查只读属性和访问权限后重新预览。\n" +
                    file.Path + "\n" + ex.Message, ex);
            }
        }

        static void Undo(Step step, GameInstance target, string reverted)
        {
            if (step.World != null)
            {
                Worlds.MoveIntact(target.Game, reverted, step.Folder, step.World);
                step.Done = true;
                return;
            }
            Change file = step.File;
            string path = Paths.Child(target.Game, file.Path);
            CheckAccess(target, file);
            Migration.Verify(path, file.After, "目标文件已变化，已停止回滚。");
            if (file.Before == "") File.Move(path, step.Parked);
            else
            {
                Migration.Verify(step.Temp, file.Before, "暂存的原件已变化。");
                File.Replace(step.Temp, path, step.Parked, true);
            }
            step.Done = true;
            Migration.Verify(step.Parked, file.After, "撤销时文件出现外部修改，已保留现场副本。");
        }

        static void Compensate(Step step, GameInstance target, string reverted)
        {
            if (step.World != null)
                Worlds.MoveIntact(reverted, target.Game, step.Folder, step.World);
            else
            {
                var file = step.File;
                string path = Paths.Child(target.Game, file.Path);
                Migration.Verify(step.Parked, file.After, "中间副本已变化，保留供手动核对。");
                Migration.Verify(path, file.Before, "检测到其他程序写入，已保留外部改动。");
                if (file.Before == "") File.Move(step.Parked, path);
                else File.Replace(step.Parked, path, null, true);
            }
            step.Done = false;
        }

        static IOException Recover(Exception cause, List<Step> steps, GameInstance target, string backup,
            string work, string reverted, string current)
        {
            int completed = steps.Where(s => s.Done).Sum(s => s.Count);
            var errors = new List<string>();
            for (int i = steps.Count - 1; i >= 0; i--)
            {
                var step = steps[i];
                if (!step.Done) continue;
                try { Compensate(step, target, reverted); }
                catch (Exception ex) { errors.Add(step.Name + " · " + ex.Message); }
            }
            int remaining = steps.Where(s => s.Done).Sum(s => s.Count);
            string summary = "回滚中断 · " + current + "\n" + cause.Message +
                "\n中断前已完成 " + completed + " 项，已恢复到回滚前 " + (completed - remaining) +
                " 项，待回滚 " + steps.Where(s => !s.Done).Sum(s => s.Count) + " 项，需核对 " + remaining + " 项。" +
                "\n存档撤回位置  " + Path.Combine(reverted, "saves") +
                "\n请关闭游戏并解除占用或只读限制，选择备份 " + Path.GetFileName(backup) + " 重新预览回滚。";
            if (errors.Count > 0)
                summary += "\n部分改动无法自动恢复，请先保留并核对中间副本。\n" + work + "\n" + errors[0];
            try
            {
                string log = Paths.Child(backup, Path.GetFileName(work) + ".txt");
                using (var stream = new FileStream(log, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(stream, Encoding.UTF8))
                {
                    writer.WriteLine(summary);
                    foreach (var error in errors) writer.WriteLine(error);
                    foreach (var step in steps)
                        writer.WriteLine((step.Done ? "需核对  " : "待回滚  ") + step.Name +
                            (step.Done && step.Parked != null ? "  " + step.Parked : ""));
                }
                summary += "\n进度记录  " + log;
            }
            catch (IOException) { summary += "\n空间或路径异常，未能写入进度记录。"; }
            catch (UnauthorizedAccessException) { summary += "\n权限不足，未能写入进度记录。"; }
            return new IOException(summary, cause);
        }

        public static void Restore(GameInstance target, string backup, IList<Change> files, Action<string> report)
        {
            if (files.Count == 0) return;
            string work = Paths.Child(backup, "rollback-" + Guid.NewGuid().ToString("N"));
            string reverted = Paths.Child(backup, "reverted");
            var steps = files.Where(f => f.Category != Worlds.Label).Select((file, i) => new Step {
                File = file, Temp = Path.Combine(work, i + ".before"), Parked = Path.Combine(work, i + ".after")
            }).ToList();
            steps.AddRange(Worlds.Groups(files).Select(g => new Step { Folder = g.Key, World = g.ToList() }));

            string current = "准备原件";
            bool success = false;
            if (Paths.Attributes(work).HasValue) throw new IOException("回滚暂存目录冲突。");
            Directory.CreateDirectory(work);
            try
            {
                // Recheck all files before the first change, also for automatic
                // recovery of an interrupted migration that has no undo preview.
                foreach (var file in files)
                {
                    current = file.Path;
                    CheckAccess(target, file);
                }
                foreach (var step in steps.Where(s => s.World == null && s.File.Before != ""))
                {
                    current = step.Name;
                    Migration.Stage(Paths.Child(backup, @"before\" + step.Name), step.Temp, step.File.Before);
                }
                int completed = 0;
                foreach (var step in steps)
                {
                    current = step.Name;
                    report(step.World != null ? "正在撤回存档 " + step.Name :
                        "正在回滚 " + (completed + 1) + " / " + files.Count + " · " + step.Name);
                    Undo(step, target, reverted);
                    completed += step.Count;
                }
                success = true;
            }
            catch (Exception ex) { throw Recover(ex, steps, target, backup, work, reverted, current); }
            finally
            {
                // Never erase a failed compensation's parked data or an unknown file.
                foreach (var step in steps.Where(s => s.World == null))
                {
                    try
                    {
                        if (!Paths.IsDirectory(work)) break;
                        if (Paths.IsFile(step.Temp)) File.Delete(step.Temp);
                        if (success && Paths.IsFile(step.Parked) && Migration.Hash(step.Parked) == step.File.After)
                            File.Delete(step.Parked);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                try { if (Paths.IsDirectory(work)) Directory.Delete(work, false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
