using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace GtnhMigrator
{
    // A separate, unmodified client archive or clean game folder is required for
    // each version. No active game directory is used as an implicit baseline.
    internal sealed class OriginalConfig : IDisposable
    {
        const string Marker = @"config\DreamCoreMod.properties";
        const string Legacy = @"config\GTNewHorizons\dreamcraft.cfg";
        const int Limit = 4 * 1024 * 1024;
        readonly Dictionary<string, ZipArchiveEntry> entries =
            new Dictionary<string, ZipArchiveEntry>(Paths.Compare);
        ZipArchive zip;
        string game;

        static IEnumerable<string> Locations(GameInstance instance)
        {
            string exe = AppDomain.CurrentDomain.BaseDirectory;
            yield return exe;
            yield return Path.Combine(exe, "originals");
            yield return Path.GetFullPath(Path.Combine(exe, "..", "originals"));
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            var parent = Directory.GetParent(instance.Root);
            if (parent != null) yield return parent.FullName;
            if (parent != null && parent.Parent != null) yield return parent.Parent.FullName;
        }

        public static string Find(GameInstance instance, Plan plan)
        {
            var pattern = new Regex(@"^(?:GT_New_Horizons_" + Regex.Escape(instance.Version) +
                @"_Java_[0-9-]+|GTNH-" + Regex.Escape(instance.Version) + @"-Config)\.zip$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (var dir in Locations(instance).Distinct(Paths.Compare))
            {
                plan.PreviewToken.ThrowIfCancellationRequested();
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    var files = Directory.EnumerateFiles(dir, "*.zip").Where(f => {
                        plan.PreviewToken.ThrowIfCancellationRequested();
                        return pattern.IsMatch(Path.GetFileName(f));
                    })
                        .OrderByDescending(f => f.IndexOf("_Java_17", StringComparison.OrdinalIgnoreCase) >= 0);
                    // A partial download must not hide another local copy or a valid cache.
                    foreach (var file in files)
                    {
                        try
                        {
                            if (!Paths.IsFile(file)) continue;
                            using (Open(file, instance.Version, plan)) return file;
                        }
                        catch (InvalidDataException) { }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        catch (ArgumentException) { }
                        catch (NotSupportedException) { }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return null;
        }

        public static OriginalConfig Open(string path, string version, Plan plan)
        {
            var result = new OriginalConfig();
            try
            {
                path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                if (Directory.Exists(path))
                {
                    string dir = Paths.DirectoryPath(path);
                    if (Paths.Compare.Equals(Path.GetFileName(dir), "config")) dir = Path.GetDirectoryName(dir);
                    result.game = GameInstance.Open(dir).Game;
                    if (Paths.Compare.Equals(result.game, plan.Source.Game) || Paths.Compare.Equals(result.game, plan.Target.Game))
                        throw new InvalidDataException("请使用独立的原版目录，不能用正在迁移的实例作原版。");
                    if (File.Exists(Path.Combine(result.game, "server.properties")))
                        throw new InvalidDataException("请选择客户端原包，不能用服务端目录。");
                }
                else
                {
                    if (!File.Exists(path)) throw new InvalidDataException("找不到 GTNH " + version + " 的原包。");
                    result.LoadArchive(path, plan.PreviewToken);
                }
                string detected = result.Property(Marker, "displayedModpackVersion");
                string legacy = result.Property(Legacy, "S:ModPackVersion");
                if ((detected ?? legacy) != version || (legacy != null && legacy != version))
                    throw new InvalidDataException("原包版本不符，需要 GTNH " + version + "。");
                return result;
            }
            catch { result.Dispose(); throw; }
        }

        void LoadArchive(string path, System.Threading.CancellationToken token)
        {
            zip = ZipFile.OpenRead(path);
            var prefixes = new HashSet<string>(Paths.Compare);
            foreach (var item in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                var name = item.FullName.Replace('/', '\\');
                foreach (string suffix in new[] { Marker, Legacy })
                    if (Paths.Compare.Equals(name, suffix) || name.EndsWith("\\" + suffix, StringComparison.OrdinalIgnoreCase))
                        prefixes.Add(name.Substring(0, name.Length - suffix.Length));
            }
            if (prefixes.Count != 1) throw new InvalidDataException("原包中没有唯一的 GTNH 配置目录。");
            string prefix = prefixes.First();
            foreach (var item in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                var name = item.FullName.Replace('/', '\\');
                if (Paths.Compare.Equals(name, prefix + "server.properties") || Paths.Compare.Equals(name, prefix + "eula.txt"))
                    throw new InvalidDataException("请选择客户端 ZIP，不能用服务端包。");
                if (!name.StartsWith(prefix + @"config\", StringComparison.OrdinalIgnoreCase)) continue;
                string relative = name.Substring(prefix.Length);
                if (!Paths.Compare.Equals(relative, Marker) && !Paths.Compare.Equals(relative, Legacy) &&
                    !PackSettings.IsSetting(relative)) continue;
                if (entries.ContainsKey(relative)) throw new InvalidDataException("原包内有重名配置文件。");
                entries.Add(relative, item);
            }
        }

        string Property(string file, string key)
        {
            byte[] bytes = Read(file);
            if (bytes == null) return null;
            string text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            var match = Regex.Match(text, @"(?m)^\s*" + Regex.Escape(key) + @"\s*=\s*([^\r\n]+)");
            return match.Success ? match.Groups[1].Value.Trim() : null;
        }

        public static byte[] ReadFile(string path)
        {
            if (!Paths.IsFile(path)) return null;
            using (var input = File.OpenRead(path)) return ReadBounded(input, input.Length);
        }

        public byte[] Read(string relative)
        {
            if (game != null) return ReadFile(Paths.Child(game, relative));
            ZipArchiveEntry entry;
            if (!entries.TryGetValue(relative, out entry)) return null;
            using (var input = entry.Open()) return ReadBounded(input, entry.Length);
        }

        // Remote data must be a compact, config-only archive. Never extract it
        // into a game, and do not admit arbitrary entries into the cache.
        public static void ValidateLibraryZip(string path, string version, Plan plan)
        {
            using (var pack = Open(path, version, plan))
            {
                if (pack.zip == null || pack.zip.Entries.Count > 4096 || pack.entries.Count == 0)
                    throw new InvalidDataException("配置库压缩包条目异常。");
                long size = 0;
                bool notice = false, hasSettings = false;
                foreach (var item in pack.zip.Entries)
                {
                    plan.PreviewToken.ThrowIfCancellationRequested();
                    if (item.Length > Limit || (size += item.Length) > 64L * 1024 * 1024)
                        throw new InvalidDataException("配置库解压大小超过限制。");
                    string name = item.FullName.Replace('/', '\\');
                    foreach (var part in name.Split('\\')) Paths.ValidatePart(part);
                    if (name == "NOTICE.txt" && !notice) notice = true;
                    else
                    {
                        if (!pack.entries.ContainsKey(name))
                            throw new InvalidDataException("配置库含有不允许的文件。");
                        if (PackSettings.IsSetting(name)) hasSettings = true;
                    }
                    using (var stream = item.Open()) ReadBounded(stream, item.Length);
                }
                if (!hasSettings) throw new InvalidDataException("配置库中没有可用的设置文件。");
            }
        }

        static byte[] ReadBounded(Stream input, long size)
        {
            if (size < 0 || size > Limit) throw new InvalidDataException("配置文件超过 4 MiB。");
            byte[] data = new byte[(int)size];
            int offset = 0;
            while (offset < data.Length)
            {
                int read = input.Read(data, offset, data.Length - offset);
                if (read == 0) throw new InvalidDataException("配置文件不完整。");
                offset += read;
            }
            if (input.ReadByte() != -1) throw new InvalidDataException("配置文件长度异常。");
            return data;
        }

        public void Dispose() { if (zip != null) zip.Dispose(); }
    }
}
