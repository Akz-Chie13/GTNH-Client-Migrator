using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace GtnhMigrator
{
    // The configuration library only supplies bounded ZIPs rooted at config/.
    internal sealed class OriginalConfig : IDisposable
    {
        const string Marker = @"config\DreamCoreMod.properties";
        const string Legacy = @"config\GTNewHorizons\dreamcraft.cfg";
        const int Limit = 4 * 1024 * 1024;
        readonly Dictionary<string, ZipArchiveEntry> entries =
            new Dictionary<string, ZipArchiveEntry>(Paths.Compare);
        ZipArchive zip;

        public static OriginalConfig Open(string path, string version, Plan plan)
        {
            var pack = new OriginalConfig();
            try
            {
                pack.zip = ZipFile.OpenRead(path);
                if (pack.zip.Entries.Count > 4096) throw new InvalidDataException("配置库压缩包条目异常。");
                long size = 0;
                bool notice = false, hasSettings = false;
                foreach (var entry in pack.zip.Entries)
                {
                    plan.PreviewToken.ThrowIfCancellationRequested();
                    if (entry.Length > Limit || (size += entry.Length) > 64L * 1024 * 1024)
                        throw new InvalidDataException("配置库解压大小超过限制。");
                    string name = entry.FullName.Replace('/', '\\');
                    foreach (var part in name.Split('\\')) Paths.ValidatePart(part);
                    if (name == "NOTICE.txt" && !notice) { notice = true; continue; }
                    if (PackSettings.IsSetting(name)) hasSettings = true;
                    else if (!Paths.Compare.Equals(name, Marker) && !Paths.Compare.Equals(name, Legacy))
                        throw new InvalidDataException("配置库含有不允许的文件。");
                    if (pack.entries.ContainsKey(name)) throw new InvalidDataException("配置包内有重名文件。");
                    pack.entries.Add(name, entry);
                }
                if (!hasSettings) throw new InvalidDataException("配置库中没有可用的设置文件。");
                string detected = pack.Property(Marker, "displayedModpackVersion");
                string legacy = pack.Property(Legacy, "S:ModPackVersion");
                if ((detected ?? legacy) != version || (legacy != null && legacy != version))
                    throw new InvalidDataException("配置包版本不符，需要 GTNH " + version + "。");
                return pack;
            }
            catch { pack.Dispose(); throw; }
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
            ZipArchiveEntry entry;
            if (!entries.TryGetValue(relative, out entry)) return null;
            using (var input = entry.Open()) return ReadBounded(input, entry.Length);
        }

        // Read every payload before publishing a download or reusing a cached ZIP.
        public static void ValidateLibraryZip(string path, string version, Plan plan)
        {
            using (var pack = Open(path, version, plan))
                foreach (var item in pack.zip.Entries)
                {
                    plan.PreviewToken.ThrowIfCancellationRequested();
                    using (var stream = item.Open()) ReadBounded(stream, item.Length);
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
