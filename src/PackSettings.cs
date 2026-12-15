using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace GtnhMigrator
{
    internal static class PackSettings
    {
        public const string Label = "整合包设置";
        static readonly HashSet<string> Types = new HashSet<string>(
            new[] { ".cfg", ".config", ".properties", ".ini", ".json", ".toml" }, Paths.Compare);

        // Some GTNH config subtrees contain resource packs, quests, recipes and
        // definitions. They are pack content, not player preferences.
        static readonly HashSet<string> Content = new HashSet<string>(new[] {
            "txloader", "betterquesting", "guidenh", "amazingtrophies", "ThaumcraftMobAspects",
            "roguelike_dungeons", "BloodMagic", "ic2", "CustomMainMenu", "recipes", "scripts",
            "mods", "coremods", "nestedmods", "resources", "assets"
        }, Paths.Compare);
        static readonly HashSet<string> Metadata = new HashSet<string>(new[] {
            @"config\DreamCoreMod.properties", @"config\GTNewHorizons\dreamcraft.cfg",
            @"config\injectedDependencies.json"
        }, Paths.Compare);

        public static bool IsSetting(string relative)
        {
            if (!relative.StartsWith(@"config\", StringComparison.OrdinalIgnoreCase) ||
                !Types.Contains(Path.GetExtension(relative)) || Metadata.Contains(relative)) return false;
            string[] parts = relative.Split('\\');
            return !parts.Skip(1).Take(parts.Length - 2).Any(Content.Contains);
        }

        static IEnumerable<string> Candidates(string game, string folder, System.Threading.CancellationToken token)
        {
            string path = Paths.Child(game, folder);
            if (!Paths.IsDirectory(path)) yield break;
            foreach (string file in Directory.EnumerateFileSystemEntries(path))
            {
                token.ThrowIfCancellationRequested();
                string name = Path.GetFileName(file);
                if (Content.Contains(name)) continue;
                string relative = Path.Combine(folder, name);
                if (Paths.IsDirectory(file))
                {
                    foreach (string nested in Candidates(game, relative, token)) yield return nested;
                }
                else if (IsSetting(relative)) yield return relative;
            }
        }

        static string Hash(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes)) return Migration.Hash(stream);
        }

        static Change Compare(Plan plan, string path, OriginalConfig oldPack, OriginalConfig newPack)
        {
            var entry = new Change { Category = Label, Path = path, Action = "Skip" };
            try
            {
                byte[] oldDefault = oldPack.Read(path);
                byte[] newDefault = newPack.Read(path);
                if (oldDefault == null || newDefault == null)
                    throw new InvalidDataException("原版未提供此文件或新版已移除");
                byte[] from = OriginalConfig.ReadFile(Paths.Child(plan.Source.Game, path));
                byte[] to = OriginalConfig.ReadFile(Paths.Child(plan.Target.Game, path));
                if (from == null || to == null) throw new InvalidDataException("实例中缺少对应文件");
                if (from.SequenceEqual(oldDefault) || from.SequenceEqual(to))
                {
                    entry.Action = "Unchanged";
                    entry.Note = from.SequenceEqual(to) ? "内容相同" : "来源未修改，保留新版默认值";
                    return entry;
                }
                entry.Merged = SettingDocument.Merge(oldDefault, newDefault, from, to,
                    Paths.Compare.Equals(Path.GetExtension(path), ".json"), out entry.Note);
                if (entry.Merged == null) entry.Action = "Unchanged";
                else
                {
                    entry.Before = Hash(to);
                    entry.After = Hash(entry.Merged);
                    entry.SourceHash = Hash(from);
                    entry.IncomingBytes = entry.Merged.LongLength;
                    entry.OriginalBytes = to.LongLength;
                    entry.Action = "Replace";
                }
            }
            catch (InvalidDataException ex) { entry.Note = ex.Message; }
            catch (DecoderFallbackException) { entry.Note = "无法按 UTF-8 读取"; }
            catch (IOException ex) { entry.Note = ex.Message; }
            catch (UnauthorizedAccessException) { entry.Note = "无法读取配置文件"; }
            return entry;
        }

        public static void Preview(Plan plan, string older, string newer, Action<string> report,
            bool downloadMissing, ConfigLibrary library)
        {
            report("正在查找客户端原版配置");
            var entries = new List<Change>();
            try
            {
                if (String.IsNullOrWhiteSpace(older)) older = OriginalConfig.Find(plan.Source, plan);
                if (String.IsNullOrWhiteSpace(newer)) newer = OriginalConfig.Find(plan.Target, plan);
                if (plan.Source.Version == plan.Target.Version)
                {
                    older = older ?? newer;
                    newer = newer ?? older;
                }
                if (older == null || newer == null)
                {
                    string missingVersion = older == null && newer == null ? "新旧版本" :
                        older == null ? plan.Source.Version : plan.Target.Version;
                    plan.SettingsWarning = "缺少 " + missingVersion + " 原包";
                    library.Resolve(plan, ref older, ref newer, downloadMissing, report);
                }
                if (older == null || newer == null)
                {
                    string missing = older == null && newer == null ? "新旧版本" :
                        older == null ? plan.Source.Version : plan.Target.Version;
                    plan.SettingsWarning = "缺少 " + missing + " 原包";
                    plan.SettingsStatus = "未找到 " + missing + " 原包，已跳过设置";
                    return;
                }
                plan.SettingsWarning = null;
                using (var oldPack = OriginalConfig.Open(older, plan.Source.Version, plan))
                using (var newPack = OriginalConfig.Open(newer, plan.Target.Version, plan))
                {
                    foreach (var path in Candidates(plan.Source.Game, "config", plan.PreviewToken).OrderBy(x => x, Paths.Compare))
                    {
                        plan.PreviewToken.ThrowIfCancellationRequested();
                        report("正在比对原版配置 · " + path);
                        entries.Add(Compare(plan, path, oldPack, newPack));
                    }
                }
                plan.Files.AddRange(entries);
                plan.SettingsStatus = "已比对原版，合并 " + entries.Count(x => x.Writes) +
                    " 个，跳过 " + entries.Count(x => x.Action == "Skip") + " 个";
                plan.SettingsSources = "来源原包  " + older + "\n目标原包  " + newer;
            }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException ||
                      ex is ArgumentException || ex is NotSupportedException)) throw;
                plan.PreviewToken.ThrowIfCancellationRequested();
                if (plan.SettingsWarning == null) plan.SettingsWarning = "原包或配置无效";
                plan.SettingsStatus = "已跳过设置 · " + ex.Message.Split('\n')[0];
            }
        }
    }
}
