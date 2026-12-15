using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GtnhMigrator
{
    // A preview needs at most one index and two immutable configuration archives.
    // URLs never come from a version string, a local path or an index's source URL.
    internal sealed class ConfigLibrary
    {
        internal const string BaseUrl =
            "https://raw.githubusercontent.com/Akz-Chie13/GTNH-Client-Migrator/config-library/";
        internal const string ContentsUrl =
            "https://api.github.com/repos/Akz-Chie13/GTNH-Client-Migrator/contents/";
        const int MaxIndex = 1024 * 1024, MaxArchive = 16 * 1024 * 1024;
        static readonly Regex Stable = new Regex(@"\A[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}\z");
        static readonly Regex Digest = new Regex(@"\A[a-f0-9]{64}\z");

        [DataContract]
        sealed class Catalog
        {
            [DataMember(Name = "schema", IsRequired = true)] public int Schema { get; set; }
            [DataMember(Name = "versions", IsRequired = true)] public List<Release> Versions { get; set; }
        }

        [DataContract]
        sealed class Release
        {
            [DataMember(Name = "version", IsRequired = true)] public string Version { get; set; }
            [DataMember(Name = "sha256", IsRequired = true)] public string Sha { get; set; }
            [DataMember(Name = "size", IsRequired = true)] public long Size { get; set; }
        }

        readonly string cache;
        readonly Func<Uri, int, byte[]> fetch;

        public ConfigLibrary() : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GTNH-Client-Migrator", "config-v1"), null) { }

        internal ConfigLibrary(string cacheRoot, Func<Uri, int, byte[]> transport)
        {
            cache = cacheRoot;
            fetch = transport;
        }

        static byte[] Download(Uri uri, int maxBytes, CancellationToken token)
        {
            using (var client = new HttpClient(new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
            }))
            {
                client.DefaultRequestHeaders.UserAgent.ParseAdd("GTNH-Client-Migrator/" +
                    typeof(ConfigLibrary).Assembly.GetName().Version.ToString(3));
                if (uri.Host == "api.github.com")
                {
                    client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github.raw+json");
                    client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2026-03-10");
                }
                client.Timeout = TimeSpan.FromSeconds(15);
                client.MaxResponseContentBufferSize = maxBytes;
                using (var response = client.GetAsync(uri, token).GetAwaiter().GetResult())
                {
                    int status = (int)response.StatusCode;
                    if (status == 404) throw new IOException("配置库尚未提供所需文件。");
                    if (status == 403 || status == 408 || status == 429 || status >= 500)
                        throw new IOException("配置库暂时不可用（HTTP " + status + "）。");
                    if (response.StatusCode != HttpStatusCode.OK)
                        throw new InvalidDataException("配置库请求失败（HTTP " + (int)response.StatusCode + "）。");
                    return response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                }
            }
        }

        byte[] Request(string relative, int maxBytes, CancellationToken token, bool api)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var uri = new Uri(api ? ContentsUrl + relative + "?ref=config-library" : BaseUrl + relative);
                byte[] data = fetch == null ? Download(uri, maxBytes, token) : fetch(uri, maxBytes);
                token.ThrowIfCancellationRequested();
                if (data == null || data.Length == 0 || data.Length > maxBytes)
                    throw new InvalidDataException("配置库返回的文件大小异常。");
                return data;
            }
            catch (HttpRequestException ex) { throw new IOException("无法连接配置库。", ex); }
            catch (TaskCanceledException ex)
            {
                token.ThrowIfCancellationRequested();
                throw new IOException("配置库请求超时。", ex);
            }
        }

        // The two HTTPS endpoints read the same public branch. Switch only on transport
        // failures, once per file, and prefer the working endpoint for this preview.
        Func<string, int, byte[]> Requests(CancellationToken token, Action<string> report)
        {
            bool api = false;
            return (path, limit) => {
                try { return Request(path, limit, token, api); }
                catch (IOException)
                {
                    token.ThrowIfCancellationRequested();
                    api = !api;
                    report(api ? "配置库 · 正在通过 GitHub API 重试" : "配置库 · 正在通过 GitHub 原始文件地址重试");
                    return Request(path, limit, token, api);
                }
            };
        }

        static Dictionary<string, Release> Index(Func<string, int, byte[]> request, CancellationToken token)
        {
            Catalog catalog;
            try
            {
                using (var stream = new MemoryStream(request("index.json", MaxIndex)))
                    catalog = (Catalog)new DataContractJsonSerializer(typeof(Catalog)).ReadObject(stream);
            }
            catch (SerializationException ex) { throw new InvalidDataException("配置库索引格式错误。", ex); }
            if (catalog == null || catalog.Schema != 1 || catalog.Versions == null)
                throw new InvalidDataException("配置库索引版本不受支持。");
            var releases = new Dictionary<string, Release>(StringComparer.Ordinal);
            foreach (var item in catalog.Versions)
            {
                token.ThrowIfCancellationRequested();
                if (item == null || !Stable.IsMatch(item.Version ?? "") || !Digest.IsMatch(item.Sha ?? "") ||
                    item.Size <= 0 || item.Size > MaxArchive || releases.ContainsKey(item.Version))
                    throw new InvalidDataException("配置库索引包含无效或重复记录。");
                releases.Add(item.Version, item);
            }
            return releases;
        }

        static bool ValidFile(string path, string sha, string version, Plan plan)
        {
            try
            {
                long length;
                if (!Paths.IsFile(path) || new FileInfo(path).Length > MaxArchive ||
                    !String.Equals(Migration.Hash(path, plan.PreviewToken, out length), sha, StringComparison.OrdinalIgnoreCase)) return false;
                OriginalConfig.ValidateLibraryZip(path, version, plan);
                return true;
            }
            catch (IOException) { return false; }
            catch (InvalidDataException) { return false; }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
        }

        string Cached(string version, Plan plan)
        {
            if (!Paths.IsDirectory(cache)) return null;
            string prefix = version + "-";
            foreach (string file in Directory.EnumerateFiles(cache, prefix + "*.zip"))
            {
                plan.PreviewToken.ThrowIfCancellationRequested();
                string name = Path.GetFileNameWithoutExtension(file);
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string hash = name.Substring(prefix.Length);
                if (Digest.IsMatch(hash) && ValidFile(file, hash, version, plan)) return file;
            }
            return null;
        }

        string Acquire(Release item, Plan plan, Func<string, int, byte[]> request)
        {
            byte[] bytes = request("packs/" + item.Sha + ".zip", (int)item.Size);
            if (bytes.LongLength != item.Size) throw new InvalidDataException("配置包长度与索引不符。");
            using (var data = new MemoryStream(bytes))
                if (!String.Equals(Migration.Hash(data), item.Sha, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("配置包 SHA-256 校验失败。");

            Directory.CreateDirectory(cache);
            Paths.DirectoryPath(cache);
            string final = Paths.Child(cache, item.Version + "-" + item.Sha + ".zip");
            string temp = Paths.Child(cache, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    stream.Write(bytes, 0, bytes.Length);
                OriginalConfig.ValidateLibraryZip(temp, item.Version, plan);
                plan.PreviewToken.ThrowIfCancellationRequested();
                try
                {
                    if (Paths.IsFile(final)) File.Replace(temp, final, null, true);
                    else File.Move(temp, final);
                }
                catch (IOException)
                {
                    // Another instance may have cached the same immutable release first.
                    if (!ValidFile(final, item.Sha, item.Version, plan)) throw;
                }
                return final;
            }
            finally { File.Delete(temp); }
        }

        public void Resolve(Plan plan, out string older, out string newer, bool allowNetwork, Action<string> report)
        {
            string from = plan.Source.Version, to = plan.Target.Version;
            var versions = new[] { from, to }.Distinct().ToArray();
            if (versions.Any(v => !Stable.IsMatch(v)))
            {
                plan.LibraryStatus = "版本暂不支持";
                plan.SettingsWarning = "配置库暂不支持此版本";
                throw new InvalidDataException(plan.SettingsWarning);
            }
            var found = new Dictionary<string, string>();
            plan.LibraryStatus = "缓存不可用";
            foreach (string version in versions)
            {
                plan.PreviewToken.ThrowIfCancellationRequested();
                string file = Cached(version, plan);
                if (file != null) found.Add(version, file);
            }
            var missing = versions.Where(v => !found.ContainsKey(v)).ToArray();
            plan.LibraryStatus = missing.Length == 0 ? "已使用缓存" : "缺少缓存";
            if (allowNetwork && missing.Length > 0)
            {
                report("配置库 · 正在查询版本索引");
                plan.SettingsWarning = "配置库暂不可用";
                plan.LibraryStatus = "未能读取配置库索引";
                var request = Requests(plan.PreviewToken, report);
                var catalog = Index(request, plan.PreviewToken);
                foreach (string version in missing)
                    if (!catalog.ContainsKey(version))
                    {
                        plan.LibraryStatus = "未收录 " + version;
                        plan.SettingsWarning = "配置库未收录 GTNH " + version;
                        throw new InvalidDataException(plan.SettingsWarning);
                    }
                foreach (string version in missing)
                {
                    plan.LibraryStatus = version + " 下载或校验失败";
                    plan.SettingsWarning = "未能获取 " + version + " 配置";
                    report("配置库 · 正在下载并校验 GTNH " + version + " 原版设置");
                    found.Add(version, Acquire(catalog[version], plan, request));
                }
                plan.LibraryStatus = "已下载并校验 " + missing.Length + " 个配置包";
                plan.SettingsWarning = null;
            }
            found.TryGetValue(from, out older);
            found.TryGetValue(to, out newer);
        }
    }
}
