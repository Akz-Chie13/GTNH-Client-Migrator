using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GtnhMigrator
{
    // Never follow links inside the migration tree, including missing / broken links.
    internal static class Paths
    {
        public static readonly StringComparer Compare = StringComparer.OrdinalIgnoreCase;
        static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();
        static readonly Regex Device = new Regex(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]|CONIN\$|CONOUT\$) *(?:\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static FileAttributes? Attributes(string path)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("为避免跟随链接，请直接使用实际目录。\n" + path);
            return attributes;
        }

        public static bool IsDirectory(string path)
        {
            var attr = Attributes(path);
            return attr.HasValue && (attr.Value & FileAttributes.Directory) != 0;
        }

        public static bool IsFile(string path)
        {
            var attr = Attributes(path);
            if (!attr.HasValue) return false;
            if ((attr.Value & FileAttributes.Directory) != 0)
                throw new IOException("需要文件，但发现同名文件夹。\n" + path);
            return true;
        }

        public static void ValidatePart(string part)
        {
            if (String.IsNullOrEmpty(part) || part.EndsWith(".", StringComparison.Ordinal) ||
                part.EndsWith(" ", StringComparison.Ordinal) ||
                part.IndexOfAny(InvalidChars) >= 0 || Device.IsMatch(part))
                throw new IOException("路径包含无效的文件名。\n" + part);
        }

        // Relative names may come from an old, user-editable backup manifest.
        public static string Child(string root, string relative)
        {
            var path = root;
            var parts = relative.Split('\\');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                ValidatePart(part);
                path = Path.Combine(path, part);
                var attributes = Attributes(path);
                if (i < parts.Length - 1 && attributes.HasValue && (attributes.Value & FileAttributes.Directory) == 0)
                    throw new IOException("文件占用了所需的目录位置。\n" + path);
            }
            return path;
        }

        public static string DirectoryPath(string value)
        {
            string input = Environment.ExpandEnvironmentVariables((value ?? "").Trim().Trim('"')).Replace('/', '\\');
            if (!Regex.IsMatch(input, @"^(?:[A-Za-z]:\\|\\\\[^\\?.][^\\]*\\[^\\]+)"))
                throw new IOException("请填写完整的游戏目录路径。");
            string full = Path.GetFullPath(input);
            string root = Path.GetPathRoot(full);
            string tail = full.Substring(root.Length).TrimEnd('\\');
            string path = tail.Length == 0 ? root : Child(root, tail);
            if (!IsDirectory(path)) throw new IOException("找不到文件夹。\n" + path);
            return path;
        }

        public static bool Contains(string parent, string child)
        {
            return Compare.Equals(parent, child) ||
                child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }
    }

    internal sealed class GameInstance
    {
        // For Prism, Root is the instance folder, even if the user chose .minecraft.
        // For other launchers the actual game folder owns the backup and the lock.
        public readonly string Root, Game, Version;
        public string Name
        {
            get
            {
                string name = Path.GetFileName(Root);
                if (Paths.Compare.Equals(name, ".minecraft") || Paths.Compare.Equals(name, "minecraft"))
                {
                    string parent = Path.GetFileName(Path.GetDirectoryName(Root));
                    if (!String.IsNullOrEmpty(parent)) return parent;
                }
                return name;
            }
        }
        public string BackupRoot { get { return Paths.Child(Root, ".gtnh-migration"); } }

        GameInstance(string root, string game, string version)
        {
            Root = root;
            Game = game;
            Version = version;
        }

        public static string ReadProperty(string path, string key)
        {
            if (!Paths.IsFile(path)) return null;
            var pattern = new Regex(@"^\s*" + Regex.Escape(key) + @"\s*=\s*(.+?)\s*$");
            foreach (string line in File.ReadLines(path))
            {
                Match match = pattern.Match(line);
                if (match.Success && !String.IsNullOrWhiteSpace(match.Groups[1].Value))
                    return match.Groups[1].Value.Trim();
            }
            return null;
        }

        static GameInstance Detect(string game)
        {
            if (!Paths.IsDirectory(game)) return null;
            var version = ReadProperty(Paths.Child(game, @"config\DreamCoreMod.properties"), "displayedModpackVersion")
                ?? ReadProperty(Paths.Child(game, @"config\GTNewHorizons\dreamcraft.cfg"), "S:ModPackVersion");
            if (version == null) return null;
            var dir = new DirectoryInfo(game);
            bool prism = dir.Parent != null &&
                (Paths.Compare.Equals(dir.Name, ".minecraft") || Paths.Compare.Equals(dir.Name, "minecraft")) &&
                Paths.IsFile(Paths.Child(dir.Parent.FullName, "instance.cfg"));
            return new GameInstance(prism ? dir.Parent.FullName : game, game, version);
        }

        public static GameInstance Open(string path)
        {
            var instance = OpenForRollback(path);
            instance.RequireClient();
            return instance;
        }

        // Older releases allowed selecting a server. Its existing backups must
        // remain recoverable, even though it can no longer receive migrations.
        public static GameInstance OpenForRollback(string path)
        {
            string root = Paths.DirectoryPath(path);
            var direct = Detect(root);
            if (direct != null) return direct;
            var dot = Detect(Paths.Child(root, ".minecraft"));
            var plain = Detect(Paths.Child(root, "minecraft"));
            if (dot != null && plain != null)
                throw new IOException("找到两个游戏目录，请直接选择 .minecraft 或 minecraft。");
            if (dot != null || plain != null) return dot ?? plain;
            throw new IOException("未找到 GTNH 版本信息。请选择含有 config 的游戏目录。启用版本隔离时，请选择 versions 下对应的版本文件夹。\n" + root);
        }

        public void RequireClient()
        {
            bool properties = Paths.IsFile(Paths.Child(Game, "server.properties"));
            bool eula = Paths.IsFile(Paths.Child(Game, "eula.txt"));
            if (!properties && !eula) return;
            if ((properties && eula) || Directory.EnumerateFiles(Game, "startserver*").Any(p =>
                new[] { ".bat", ".cmd", ".sh", ".ps1" }.Contains(Path.GetExtension(p), Paths.Compare)))
                throw new ServerDirectoryException(Game);
        }

        public void Recheck(bool rollback = false)
        {
            var current = rollback ? OpenForRollback(Game) : Open(Game);
            if (!Paths.Compare.Equals(Root, current.Root) || !Paths.Compare.Equals(Game, current.Game) || Version != current.Version)
                throw new IOException("游戏目录或版本已变化，请重新预览。\n" + Game);
        }

        public bool Overlaps(GameInstance other)
        {
            if (!Paths.Contains(Root, other.Root)) return false;
            // Launchers with version isolation keep independent games below the
            // shared game's versions/ directory, outside all migrated folders.
            string versions = Path.Combine(Game, "versions");
            return Paths.Compare.Equals(versions, other.Root) || !Paths.Contains(versions, other.Root);
        }
    }

    internal sealed class ServerDirectoryException : IOException
    {
        public ServerDirectoryException(string path)
            : base("检测到服务端目录，请重新选择 GTNH 客户端实例。旧备份可在「备份回滚」中恢复。\n" + path) { }
    }

    internal static class Discovery
    {
        static readonly string AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        static string Setting(string key, string name)
        {
            try { return Registry.GetValue(@"HKEY_CURRENT_USER\" + key, name, null) as string; }
            catch (UnauthorizedAccessException) { return null; }
            catch (System.Security.SecurityException) { return null; }
            catch (IOException) { return null; }
        }

        static string[] Children(string root)
        {
            try { if (Paths.IsDirectory(root)) return Directory.GetDirectories(root); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return new string[0];
        }

        static IEnumerable<string> Portable(string folder, int depth)
        {
            if (Path.GetFileName(folder).StartsWith("PrismLauncher", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(Path.Combine(folder, "prismlauncher.exe")) || File.Exists(Path.Combine(folder, "portable.txt")))
                yield return folder;
            if (depth > 0)
                foreach (var child in Children(folder))
                    foreach (var candidate in Portable(child, depth - 1)) yield return candidate;
        }

        static IEnumerable<string> Locations()
        {
            yield return AppDomain.CurrentDomain.BaseDirectory;
            yield return Path.Combine(AppData, "PrismLauncher");
            yield return Path.Combine(LocalData, "PrismLauncher");
            yield return Path.Combine(LocalData, "Programs", "PrismLauncher");
            yield return Path.Combine(Profile, "PrismLauncher");
            yield return Setting(@"Software\PrismLauncher", "InstallDir");
            string downloads = Setting(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
                "{374DE290-123F-4565-9164-39C4925E467B}") ?? Path.Combine(Profile, "Downloads");
            foreach (var root in Portable(downloads, 2)) yield return root;
            foreach (var drive in DriveInfo.GetDrives())
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                    foreach (var root in Portable(drive.RootDirectory.FullName, 1)) yield return root;
        }

        static string Collection(string root)
        {
            var configured = GameInstance.ReadProperty(Paths.Child(root, "prismlauncher.cfg"), "InstanceDir");
            if (configured != null)
            {
                string dir = Environment.ExpandEnvironmentVariables(configured.Trim('"'));
                string resolved = Path.GetFullPath(Path.Combine(root, dir));
                if (Directory.Exists(resolved)) return Paths.DirectoryPath(resolved);
            }
            foreach (string sub in new[] { "instances", "versions", @".minecraft\versions" })
            {
                var path = Paths.Child(root, sub);
                if (Paths.IsDirectory(path)) return path;
            }
            if (File.Exists(Path.Combine(root, "prismlauncher.exe")) && !File.Exists(Path.Combine(root, "portable.txt")))
            {
                string data = Path.Combine(AppData, "PrismLauncher");
                if (!Paths.Compare.Equals(root, data) && Directory.Exists(data)) return Collection(Paths.DirectoryPath(data));
            }
            return root;
        }

        // A manually chosen collection can also be a launcher's versions folder.
        public static List<GameInstance> FindUnder(string input, bool prismOnly = false,
            System.Threading.CancellationToken token = default(System.Threading.CancellationToken))
        {
            var result = new List<GameInstance>();
            string folder = Collection(Paths.DirectoryPath(input));
            foreach (var child in Children(folder).OrderBy(x => x, Paths.Compare))
            {
                token.ThrowIfCancellationRequested();
                if (prismOnly && !File.Exists(Path.Combine(child, "instance.cfg"))) continue;
                try { result.Add(GameInstance.Open(child)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return result;
        }

        public static List<GameInstance> FindInstalled()
        {
            var found = new List<GameInstance>();
            foreach (var root in Locations().Where(x => !String.IsNullOrWhiteSpace(x)).Distinct(Paths.Compare))
            {
                try
                {
                    if (Directory.Exists(root)) found.AddRange(FindUnder(root, true));
                }
                catch (IOException) { }
                catch (ArgumentException) { }
                catch (UnauthorizedAccessException) { }
            }
            return found.GroupBy(x => x.Game, Paths.Compare).Select(g => g.First()).ToList();
        }
    }
}
