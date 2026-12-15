using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GtnhMigrator
{
    internal static partial class Tests
    {
        static byte[] TestPack(string version, string extra = null)
        {
            using (var data = new MemoryStream())
            {
                using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
                {
                    Action<string, string> write = (name, content) => {
                        using (var output = new StreamWriter(zip.CreateEntry(name).Open()))
                            output.Write(content);
                    };
                    write("NOTICE.txt", "Test fixture");
                    write("config/DreamCoreMod.properties", "displayedModpackVersion=" + version);
                    write("config/test.cfg", "B:tips=true");
                    if (extra != null) write(extra, "invalid");
                }
                return data.ToArray();
            }
        }

        static string Digest(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes)) return Migration.Hash(stream).ToLowerInvariant();
        }

        static string Record(string version, byte[] pack)
        {
            return "{\"version\":\"" + version + "\",\"size\":" + pack.Length +
                ",\"sha256\":\"" + Digest(pack) + "\",\"source\":\"https://example.invalid/ignored\"}";
        }

        static byte[] Index(params string[] releases)
        {
            return Encoding.UTF8.GetBytes("{\"schema\":1,\"versions\":[" + String.Join(",", releases) + "]}");
        }

        static void TestLibrary()
        {
            const string older = "71.2.3", newer = "71.2.4", file = @"config\test.cfg";
            var a = Make("Library-A", older, false, false);
            var b = Make("Library-B", newer, false, false);
            var same = Make("Library-C", older, false, false);
            Put(a.Game, "options.txt", "personal");
            Put(a.Game, file, "B:tips=false");
            string target = Put(b.Game, file, "B:tips=true");
            Put(same.Game, file, "B:tips=true");
            var oldPack = TestPack(older);
            var newPack = TestPack(newer);
            var oldRecord = Record(older, oldPack);
            var index = Index(oldRecord, Record(newer, newPack));
            string first = "packs/" + Digest(oldPack) + ".zip", second = "packs/" + Digest(newPack) + ".zip";
            var requests = new List<string>();
            Func<Uri, int, byte[]> fixture = (uri, limit) => {
                string path = uri.AbsoluteUri.Substring(ConfigLibrary.BaseUrl.Length);
                requests.Add(path);
                if (uri.AbsoluteUri == ConfigLibrary.BaseUrl + path && uri.Scheme == "https")
                {
                    if (path == "index.json" && limit == 1048576) return index;
                    if (path == first && limit == oldPack.Length) return oldPack;
                    if (path == second && limit == newPack.Length) return newPack;
                }
                throw new Exception("Unexpected request " + uri);
            };
            string cache = Path.Combine(root, "Library-Cache");
            var library = new ConfigLibrary(cache, fixture);
            Func<bool, Plan> preview = enabled => Migration.Preview(a, b, Quiet, null, null, enabled, library);
            Check(preview(false).SettingsSources == null && requests.Count == 0 && !Directory.Exists(cache),
                "no requests or cache writes when disabled");
            var plan = preview(true);
            Check(plan.LibraryStatus == "已下载并校验 2 个配置包", "report verified download count");
            Check(plan.SettingsSources != null && plan.Replaces == 1 && plan.Adds == 1 &&
                requests.SequenceEqual(new[] { "index.json", first, second }) &&
                File.ReadAllText(target) == "B:tips=true" && !Directory.Exists(b.BackupRoot),
                "one index, two immutable packs, normal comparison without game writes");
            requests.Clear();
            Check(preview(false).LibraryStatus == "已使用缓存", "report cache-only previews");
            Check(preview(false).Replaces == 1 && preview(true).Replaces == 1 && requests.Count == 0,
                "offline and online reuse verified cache without polling");
            string cached = Directory.GetFiles(cache, older + "-*.zip").Single();
            File.WriteAllText(cached, "corrupt");
            Check(preview(false).SettingsSources == null && requests.Count == 0, "offline rejects damaged cache");
            Check(preview(true).Replaces == 1 && requests.SequenceEqual(new[] { "index.json", first }) &&
                File.ReadAllBytes(cached).SequenceEqual(oldPack), "only repair the corrupt release");
            requests.Clear();
            var single = new ConfigLibrary(Path.Combine(root, "Library-Same"), fixture);
            Check(Migration.Preview(a, same, Quiet, null, null, true, single).Replaces == 1 &&
                requests.SequenceEqual(new[] { "index.json", first }), "one archive for matching versions");
            requests.Clear();
            string oldZip = Path.Combine(root, "GT_New_Horizons_" + older + "_Java_17-26.zip");
            string newZip = Path.Combine(root, "GTNH-" + newer + "-Config.zip");
            File.WriteAllBytes(oldZip, oldPack);
            File.WriteAllBytes(newZip, newPack);
            var empty = new ConfigLibrary(Path.Combine(root, "Library-Empty"), fixture);
            var unstable = Make("Library-Beta", "71.2.4-beta", false, false);
            var unsupported = Migration.Preview(a, unstable, Quiet, downloadMissing: true, library: empty);
            Check(unsupported.SettingsWarning.Contains("暂不支持") && !unsupported.SettingsStatus.Contains("原包") &&
                unsupported.Files.Single().Path == "options.txt" && requests.Count == 0,
                "unsupported version skips settings without requesting an archive or contacting the library");
            var noPacks = Migration.Preview(a, b, Quiet, library: empty);
            Check(noPacks.SettingsSources == null && noPacks.Files.Single().Path == "options.txt" && requests.Count == 0,
                "standard client and configuration ZIP names near an instance are ignored");
            Check(Migration.Preview(a, b, Quiet, oldZip, newZip, false, empty).SettingsSources == null,
                "legacy ZIP arguments cannot bypass library-only migration");
            string backup = Migration.Apply(noPacks, Quiet);
            Check(File.ReadAllText(target) == "B:tips=true" && File.ReadAllText(Path.Combine(b.Game, "options.txt")) == "personal",
                "no library keeps target settings intact and migrates personal data");
            Migration.Apply(Migration.PreviewRollback(b, Path.GetFileName(backup), Quiet), Quiet);
            Check(Migration.Preview(a, b, Quiet, downloadMissing: true, library: single).Replaces == 1 &&
                requests.SequenceEqual(new[] { "index.json", second }), "fetch only the missing library version even with both local ZIPs present");
            requests.Clear();
            Check(preview(false).Replaces == 1 && requests.Count == 0, "both versions available offline in the library cache");

            string rejected = Path.Combine(root, "Library-Rejected");
            Action<Func<Uri, int, byte[]>, string> reject = (fetch, reason) => {
                var result = Migration.Preview(a, same, Quiet, null, null, true, new ConfigLibrary(rejected, fetch));
                Check(result.SettingsSources == null && !String.IsNullOrEmpty(result.SettingsStatus) &&
                    !String.IsNullOrEmpty(result.SettingsWarning) && !result.SettingsStatus.Contains("原包") &&
                    !result.SettingsStatus.Contains("手动") &&
                    result.Files.Single().Path == "options.txt" &&
                    (!Directory.Exists(rejected) || Directory.GetFiles(rejected).Length == 0),
                    reason + " skips only settings and leaves no unverified files");
            };
            reject((u, n) => { throw new HttpRequestException(); }, "network failure");
            reject((u, n) => { throw new TaskCanceledException(); }, "timeout");
            reject((u, n) => Encoding.UTF8.GetBytes("{broken"), "broken JSON");
            reject((u, n) => Encoding.UTF8.GetBytes("{\"schema\":2,\"versions\":[]}"), "unknown schema");
            reject((u, n) => new byte[n + 1], "oversize index");
            reject((u, n) => Index(oldRecord, oldRecord), "duplicate version");
            reject((u, n) => Index(oldRecord.Replace(Digest(oldPack), "../untrusted")), "invalid digest");
            reject((u, n) => Index(), "missing version");
            reject((u, n) => u.AbsoluteUri.EndsWith("index.json") ? index : new byte[n - 1], "truncated pack");
            reject((u, n) => u.AbsoluteUri.EndsWith("index.json") ? index : new byte[n], "wrong SHA-256");
            Action<byte[], string> badPack = (bad, reason) => reject((u, n) =>
                u.AbsoluteUri.EndsWith("index.json") ? Index(Record(older, bad)) : bad, reason);
            badPack(newPack, "wrong version marker");
            badPack(TestPack(older, "mods/test.jar"), "unexpected content");
            badPack(TestPack(older, "server.properties"), "server marker");
            badPack(TestPack(older, ".minecraft/config/client.cfg"), "nested full-client content");
            badPack(TestPack(older, "config/../test.cfg"), "unsafe path");
            badPack(TestPack(older, "config/TEST.cfg"), "case collision");
            badPack(new byte[20], "malformed ZIP");

            var partial = new ConfigLibrary(Path.Combine(root, "Library-Partial"), (uri, limit) => {
                if (uri.AbsolutePath.EndsWith(second)) throw new HttpRequestException();
                return fixture(uri, limit);
            });
            Check(Migration.Preview(a, b, Quiet, null, null, true, partial).SettingsSources == null &&
                Migration.Preview(a, same, Quiet, null, null, false, partial).Replaces == 1,
                "second download failure preserves the verified first version without partial merge");

            Func<string, string> api = path => ConfigLibrary.ContentsUrl + path + "?ref=config-library";
            var attempts = new List<string>();
            var reports = new List<string>();
            var fallback = new ConfigLibrary(Path.Combine(root, "Fallback-Pack"), (uri, limit) => {
                attempts.Add(uri.AbsoluteUri);
                if (uri.AbsoluteUri == ConfigLibrary.BaseUrl + "index.json") return index;
                if (uri.AbsoluteUri == ConfigLibrary.BaseUrl + first) throw new TaskCanceledException();
                if (uri.AbsoluteUri == api(first) && limit == oldPack.Length) return oldPack;
                if (uri.AbsoluteUri == api(second) && limit == newPack.Length) return newPack;
                throw new Exception("Unexpected retry: " + uri);
            });
            var retried = Migration.Preview(a, b, reports.Add, null, null, true, fallback);
            Check(retried.Replaces == 1 && attempts.SequenceEqual(new[] {
                ConfigLibrary.BaseUrl + "index.json", ConfigLibrary.BaseUrl + first, api(first), api(second)
            }) && reports.Any(line => line.Contains("GitHub API")), "retry one timed-out pack, then use the working host");
            Check(Migration.Preview(a, b, Quiet, null, null, false, fallback).Replaces == 1 && attempts.Count == 4,
                "fallback downloads are verified and reused offline");
            attempts.Clear();
            var alternate = new ConfigLibrary(Path.Combine(root, "Fallback-Index"), (uri, limit) => {
                attempts.Add(uri.AbsoluteUri);
                if (uri.AbsoluteUri == ConfigLibrary.BaseUrl + "index.json") throw new HttpRequestException();
                if (uri.AbsoluteUri == api("index.json")) return index;
                if (uri.AbsoluteUri == api(first)) throw new IOException("rate limited");
                if (uri.AbsoluteUri == ConfigLibrary.BaseUrl + first) return oldPack;
                throw new Exception("Unexpected index fallback: " + uri);
            });
            Check(Migration.Preview(a, same, Quiet, null, null, true, alternate).Replaces == 1 &&
                attempts.SequenceEqual(new[] { ConfigLibrary.BaseUrl + "index.json", api("index.json"),
                    api(first), ConfigLibrary.BaseUrl + first }), "both endpoints can recover without another index request");
            int count = 0;
            reject((u, n) => { count++; throw new HttpRequestException(); }, "both hosts offline");
            Check(count == 2, "never retry indefinitely");
            count = 0;
            reject((u, n) => { count++; return count == 1 ? index : new byte[n]; }, "no retry on a bad hash");
            Check(count == 2, "invalid payload cannot trigger alternate download");
            count = 0;
            reject((u, n) => {
                count++;
                if (u.Host != "api.github.com") throw new HttpRequestException();
                return u.AbsoluteUri == api("index.json") ? index : new byte[n];
            }, "fallback hash mismatch");
            Check(count == 3, "bad fallback package stops before caching or changing endpoint");
            using (var cancel = new CancellationTokenSource())
            {
                count = 0;
                var stopped = new ConfigLibrary(rejected, (u, n) => {
                    count++; cancel.Cancel(); throw new TaskCanceledException();
                });
                try
                {
                    Migration.PreviewWithOptions(a, b, Quiet, new PreviewOptions {
                        Library = stopped, Token = cancel.Token, DownloadMissing = true
                    });
                    throw new Exception("Cancellation treated as a timeout");
                }
                catch (OperationCanceledException) { Check(count == 1, "no fallback after user cancellation"); }
            }
        }
    }
}
