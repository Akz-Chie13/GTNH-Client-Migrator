using System;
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
    // A release can name a version, never an arbitrary executable or download host.
    internal sealed class AppUpdate
    {
        const string Repository = "Akz-Chie13/GTNH-Client-Migrator";
        internal const string FileName = "GTNH-Client-Migrator.exe";
        internal const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
        internal const int MaxExe = 16 * 1024 * 1024;
        const int MaxMetadata = 1024 * 1024;

        [DataContract]
        sealed class Release
        {
            [DataMember(Name = "tag_name", IsRequired = true)] public string Tag { get; set; }
            [DataMember(Name = "draft", IsRequired = true)] public bool Draft { get; set; }
            [DataMember(Name = "prerelease", IsRequired = true)] public bool Prerelease { get; set; }
            [DataMember(Name = "assets", IsRequired = true)] public Asset[] Assets { get; set; }
        }

        [DataContract]
        sealed class Asset
        {
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "state")] public string State { get; set; }
            [DataMember(Name = "size")] public long Size { get; set; }
            [DataMember(Name = "digest")] public string Digest { get; set; }
            [DataMember(Name = "browser_download_url")] public string Url { get; set; }
        }

        internal readonly Version Version;
        internal readonly int Size;
        internal readonly string Sha256;
        readonly Uri assetUri;

        AppUpdate(Version version, Asset asset)
        {
            Version = version;
            Size = (int)asset.Size;
            Sha256 = asset.Digest.Substring(7);
            assetUri = new Uri(asset.Url);
        }

        internal static Version Current { get { return typeof(AppUpdate).Assembly.GetName().Version; } }

        internal static AppUpdate Parse(byte[] json, Version installed)
        {
            if (json == null || json.Length == 0 || json.Length > MaxMetadata)
                throw new InvalidDataException("更新信息大小异常。");
            Release release;
            try
            {
                using (var stream = new MemoryStream(json))
                    release = (Release)new DataContractJsonSerializer(typeof(Release)).ReadObject(stream);
            }
            catch (SerializationException ex) { throw new InvalidDataException("无法读取发布信息。", ex); }

            Version number;
            if (release == null || release.Draft || release.Prerelease ||
                !Regex.IsMatch(release.Tag ?? "", @"\Av[0-9]{1,4}\.[0-9]{1,4}\.[0-9]{1,4}\z") ||
                !System.Version.TryParse(release.Tag.Substring(1) + ".0", out number) ||
                release.Tag != "v" + number.ToString(3))
                throw new InvalidDataException("没有可识别的正式版。");
            if (number <= installed) return null;

            var files = (release.Assets ?? new Asset[0]).Where(x => x != null && x.Name == FileName).ToList();
            string expected = "https://github.com/" + Repository + "/releases/download/" + release.Tag + "/" + FileName;
            if (files.Count != 1 || files[0].State != "uploaded" || files[0].Url != expected ||
                files[0].Size < 1 || files[0].Size > MaxExe ||
                !Regex.IsMatch(files[0].Digest ?? "", @"\Asha256:[0-9a-f]{64}\z"))
                throw new InvalidDataException("正式版缺少可验证的 EXE，请稍后重试。");
            return new AppUpdate(number, files[0]);
        }

        internal static bool IsAssetRedirect(Uri next)
        {
            return next != null && next.IsAbsoluteUri && next.Scheme == Uri.UriSchemeHttps &&
                next.IsDefaultPort && String.IsNullOrEmpty(next.UserInfo) && String.IsNullOrEmpty(next.Fragment) &&
                (next.Host == "release-assets.githubusercontent.com" || next.Host == "objects.githubusercontent.com");
        }

        static async Task<byte[]> Request(Uri uri, int limit, bool asset, CancellationToken token)
        {
            using (var client = new HttpClient(new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false
            }))
            {
                client.Timeout = TimeSpan.FromSeconds(asset ? 45 : 12);
                client.MaxResponseContentBufferSize = limit;
                client.DefaultRequestHeaders.UserAgent.ParseAdd("GTNH-Client-Migrator/" + Current.ToString(3));
                if (!asset)
                {
                    client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                    client.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2026-03-10");
                }
                for (int hop = 0; ; hop++)
                {
                    using (var response = await client.GetAsync(uri, token).ConfigureAwait(false))
                    {
                        if (response.StatusCode == HttpStatusCode.OK)
                            return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        var next = response.Headers.Location;
                        if (asset && hop == 0 && (response.StatusCode == HttpStatusCode.Found ||
                            response.StatusCode == HttpStatusCode.TemporaryRedirect) && IsAssetRedirect(next))
                        {
                            uri = next;
                            continue;
                        }
                        throw new IOException("GitHub 请求失败（HTTP " + (int)response.StatusCode + "）。");
                    }
                }
            }
        }

        internal static async Task<AppUpdate> Check(CancellationToken token)
        {
            byte[] json = await Request(new Uri(Latest), MaxMetadata, false, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return Parse(json, Current);
        }

        internal async Task<byte[]> Download(CancellationToken token)
        {
            var exe = await Request(assetUri, Size, true, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Verify(exe);
            return exe;
        }

        internal void Verify(byte[] exe)
        {
            if (exe == null || exe.Length != Size) throw new InvalidDataException("更新文件大小不符。");
            using (var stream = new MemoryStream(exe))
                if (!String.Equals(Migration.Hash(stream), Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新文件 SHA-256 校验失败。");
        }
    }
}
