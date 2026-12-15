using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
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
            Check(plan.SettingsSources != null && plan.Replaces == 1 && plan.Adds == 1 &&
                requests.SequenceEqual(new[] { "index.json", first, second }) &&
                File.ReadAllText(target) == "B:tips=true" && !Directory.Exists(b.BackupRoot),
                "one index, two immutable packs, normal comparison without game writes");
            requests.Clear();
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
            string local = Path.Combine(root, "original.zip");
            File.WriteAllBytes(local, oldPack);
            var hybrid = new ConfigLibrary(Path.Combine(root, "Library-Hybrid"), fixture);
            Check(Migration.Preview(a, b, Quiet, local, null, true, hybrid).SettingsSources.Contains(local) &&
                requests.SequenceEqual(new[] { "index.json", second }), "manual local original and one download");
            requests.Clear();
            File.WriteAllBytes(Path.Combine(root, "GTNH-" + newer + "-Config.zip"), newPack);
            Check(Migration.Preview(a, b, Quiet, local, null, true, library).SettingsSources.Contains("-Config.zip") &&
                requests.Count == 0, "auto-discovered ZIP takes priority over cache");
            string broken = Put(root, "GTNH-" + newer + "-Config.zip", "partial download");
            Check(preview(false).Replaces == 1 && requests.Count == 0, "broken automatic ZIP does not hide valid cache");
            Check(Migration.Preview(a, b, Quiet, local, broken, true, library).SettingsSources == null &&
                requests.Count == 0, "explicit invalid original is never silently substituted");
            File.Delete(broken);

            string rejected = Path.Combine(root, "Library-Rejected");
            Action<Func<Uri, int, byte[]>, string> reject = (fetch, reason) => {
                var result = Migration.Preview(a, same, Quiet, null, null, true, new ConfigLibrary(rejected, fetch));
                Check(result.SettingsSources == null && !String.IsNullOrEmpty(result.SettingsStatus) &&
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
            badPack(TestPack(older, "config/../test.cfg"), "unsafe path");
            badPack(TestPack(older, "config/TEST.cfg"), "case collision");
            badPack(new byte[20], "malformed ZIP");

            var partial = new ConfigLibrary(Path.Combine(root, "Library-Partial"), (uri, limit) => {
                if (uri.AbsoluteUri.EndsWith(second)) throw new HttpRequestException();
                return fixture(uri, limit);
            });
            Check(Migration.Preview(a, b, Quiet, null, null, true, partial).SettingsSources == null &&
                Migration.Preview(a, same, Quiet, null, null, false, partial).Replaces == 1,
                "second download failure preserves the verified first version without partial merge");
        }
    }
}
