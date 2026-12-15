using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace GtnhMigrator
{
    internal static partial class Tests
    {
        static string ReleaseJson(string version, byte[] file)
        {
            return "{\"tag_name\":\"v" + version + "\",\"prerelease\":false,\"draft\":false,\"assets\":[" +
                "{\"name\":\"GTNH-Client-Migrator.exe\",\"size\":" + file.Length + ",\"state\":\"uploaded\"," +
                "\"digest\":\"sha256:" + Digest(file) + "\",\"browser_download_url\":" +
                "\"https://github.com/Akz-Chie13/GTNH-Client-Migrator/releases/download/v" + version +
                "/GTNH-Client-Migrator.exe\"}]}";
        }

        static AppUpdate ReadUpdate(string json, Version installed)
        {
            return AppUpdate.Parse(Encoding.UTF8.GetBytes(json), installed);
        }

        static void RejectUpdate(Action action, string test)
        {
            try { action(); }
            catch (InvalidDataException) { Check(true, test); return; }
            catch (IOException) { Check(true, test); return; }
            throw new Exception("Accepted unexpected update: " + test);
        }

        static void TestUpdates()
        {
            var installed = new Version(1, 9, 0, 0);
            var data = new byte[] { 1, 2, 3, 4 };
            string json = ReleaseJson("1.10.0", data);
            var update = ReadUpdate(json, installed);
            Check(update.Version == new Version(1, 10, 0, 0) && update.Sha256 == Digest(data) &&
                update.Size == data.Length, "numeric release version, size and SHA-256");
            Check(ReadUpdate(json, update.Version) == null && ReadUpdate(json, new Version(2, 0, 0, 0)) == null,
                "never request the current release or a downgrade");
            Action<string, string> reject = (value, test) => RejectUpdate(() => ReadUpdate(value, installed), test);
            reject("{broken", "invalid release JSON");
            reject(json.Replace("1.10.0", "1.10.0-beta"), "unsupported tag");
            reject(json.Replace("1.10.0", "1.010.0"), "noncanonical version");
            reject(json.Replace("\"prerelease\":false", "\"prerelease\":true"), "prerelease");
            reject(json.Replace("\"draft\":false", "\"draft\":true"), "draft release");
            reject(json.Replace("github.com/", "github.com.example.org/"), "wrong release host");
            reject(json.Replace("Akz-Chie13", "another-owner"), "another GitHub repository");
            reject(json.Replace("download/v1", "download/v2"), "asset from another tag");
            reject(json.Replace("uploaded", "new"), "unfinished release asset");
            reject(json.Replace("sha256:", "md5:"), "missing SHA-256 metadata");
            reject(json.Replace("\"size\":4", "\"size\":20000000"), "oversized EXE");
            string asset = json.Split('[', ']')[1];
            reject(json.Replace("]}", "," + asset + "]}"), "ambiguous EXE asset");
            RejectUpdate(() => update.Verify(new byte[4]), "wrong EXE hash");
            RejectUpdate(() => update.Verify(new byte[2]), "truncated EXE");
            Check(AppUpdate.IsAssetRedirect(new Uri("https://release-assets.githubusercontent.com/a?signature=ok")) &&
                !AppUpdate.IsAssetRedirect(new Uri("https://release-assets.githubusercontent.com.example.org/a")) &&
                !AppUpdate.IsAssetRedirect(new Uri("https://user@objects.githubusercontent.com/a")) &&
                !AppUpdate.IsAssetRedirect(new Uri("http://objects.githubusercontent.com/a")) &&
                !AppUpdate.IsAssetRedirect(new Uri("https://objects.githubusercontent.com:8080/a")) &&
                !AppUpdate.IsAssetRedirect(new Uri("/relative", UriKind.Relative)), "restricted GitHub asset redirects");

            string settings = Path.Combine(root, "startup-preferences");
            Check(StartupCheck.Enabled(settings) && !Directory.Exists(settings), "no preferences written on startup");
            StartupCheck.Save(settings, false);
            Check(!StartupCheck.Enabled(settings), "startup opt-out persists");
            StartupCheck.Save(settings, true);
            Check(StartupCheck.Enabled(settings), "startup checks can be re-enabled");

            // Exercise the actual portable build against an isolated older assembly.
            string folder = Path.Combine(root, "单文件 更新");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "Old.cs"),
                "[assembly:System.Reflection.AssemblyVersion(\"1.0.0.0\")] class Old { " +
                "static void Main() { System.Console.WriteLine(\"ready\"); System.Console.ReadLine(); } }");
            var compiler = new ProcessStartInfo(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "csc.exe"),
                "/nologo /target:exe /out:GTNH-Client-Migrator.exe Old.cs") {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = folder
                };
            using (var process = Process.Start(compiler))
            {
                process.WaitForExit();
                if (process.ExitCode != 0) throw new Exception("Cannot compile update fixture.");
            }
            string target = Path.Combine(folder, "用户重命名的迁移工具.exe");
            File.Move(Path.Combine(folder, AppUpdate.FileName), target);
            byte[] old = File.ReadAllBytes(target);
            byte[] exe = File.ReadAllBytes(Path.Combine("build", AppUpdate.FileName));
            var from = new Version(1, 0, 0, 0);
            var release = ReadUpdate(ReleaseJson(AppUpdate.Current.ToString(3), exe), from);
            var mismatch = ReadUpdate(ReleaseJson("80.0.0", exe), from);
            int starts = 0;
            Action<string> start = path => {
                if (path != target || !File.ReadAllBytes(path).SequenceEqual(exe)) throw new Exception("Wrong restart image");
                starts++;
            };
            RejectUpdate(() => PortableInstaller.Replace(target, from, mismatch, exe, start), "EXE version differs from tag");
            byte[] wrong = File.ReadAllBytes(typeof(Tests).Assembly.Location);
            var wrongApp = ReadUpdate(ReleaseJson(AppUpdate.Current.ToString(3), wrong), from);
            RejectUpdate(() => PortableInstaller.Replace(target, from, wrongApp, wrong, start), "wrong assembly name");
            RejectUpdate(() => PortableInstaller.Replace(target, from, release, old, start), "corrupt staged update");
            using (File.OpenRead(target))
                RejectUpdate(() => PortableInstaller.Replace(target, from, release, exe, start), "in-use destination");
            Check(starts == 0 && File.ReadAllBytes(target).SequenceEqual(old), "failed checks leave the old app intact");
            // Keep the old executable mapped. A dormant .bak can be used directly in
            // File.Replace, while a real running EXE normally denies that write access.
            using (var running = Process.Start(new ProcessStartInfo(target) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
            }))
            {
                try
                {
                    Check(running.StandardOutput.ReadLine() == "ready", "old EXE is running during replacement");
                    RejectUpdate(() => PortableInstaller.Replace(target, from, release, exe, path => {
                        start(path); throw new InvalidOperationException("simulated restart failure");
                    }), "restart failure reported");
                    Check(!running.HasExited && File.ReadAllBytes(target).SequenceEqual(old),
                        "restore the previous binary while its process is still alive");
                }
                finally
                {
                    running.StandardInput.Close();
                    if (!running.WaitForExit(5000)) throw new Exception("Fixture did not exit.");
                }
            }
            Check(starts == 1 && File.ReadAllBytes(target).SequenceEqual(old) &&
                Directory.GetFiles(folder, "*.tmp").Length == 0, "automatic rollback after restart failure");
            string previous = target + ".v1.0.0.bak";
            Check(File.ReadAllBytes(previous).SequenceEqual(old), "a failed launch leaves a verified backup");
            PortableInstaller.Replace(target, from, release, exe, start);
            Check(starts == 2 && File.ReadAllBytes(target).SequenceEqual(exe) &&
                File.ReadAllBytes(previous).SequenceEqual(old) &&
                Directory.GetFiles(folder, "*.bak").Count(x => File.ReadAllBytes(x).SequenceEqual(old)) == 2 &&
                Directory.GetFiles(folder, "*.tmp").Length == 0, "atomic upgrade keeps original filename and old backups");
            RejectUpdate(() => PortableInstaller.Replace(target, from, release, exe, start), "reject stale second window");
        }

        static void TestUpdateView(MainWindow ui)
        {
            var view = ui.View;
            var check = (Button)view.FindName("UpdateAction");
            var state = (TextBlock)view.FindName("UpdateStatus");
            var dot = (FrameworkElement)view.FindName("UpdateDot");
            var toast = (Border)view.FindName("Toast");
            var library = (CheckBox)view.FindName("DownloadMissing");
            bool? before = library.IsChecked;
            ui.CheckForUpdate(t => { throw new IOException("offline"); }, true).GetAwaiter().GetResult();
            Check(check.IsEnabled && state.Text.Contains("失败") && toast.Visibility == Visibility.Collapsed,
                "offline startup check is quiet, manual retry available");
            ui.CheckForUpdate(t => Task.FromResult<AppUpdate>(null), false).GetAwaiter().GetResult();
            Check(state.Text == "已是最新版本" && dot.Visibility == Visibility.Collapsed, "manual check reports current version");
            var found = ReadUpdate(ReleaseJson("85.0.1", new byte[100]), AppUpdate.Current);
            ui.CheckForUpdate(t => Task.FromResult(found), true).GetAwaiter().GetResult();
            Check((string)check.Content == "下载并安装" && state.Text.Contains("85.0.1") &&
                dot.Visibility == Visibility.Visible && toast.Visibility == Visibility.Collapsed &&
                library.IsChecked == before, "new release waits for consent and preserves configuration choice");
            Render(view, "settings-available", 799, 510);
            Check(state.TranslatePoint(new Point(state.ActualWidth, 0), check).X < 0 &&
                check.TranslatePoint(new Point(check.ActualWidth, 0), (FrameworkElement)view.Content).X < 799,
                "update action and version fit minimum width");
            ui.CheckForUpdate(t => Task.FromResult<AppUpdate>(null), false).GetAwaiter().GetResult();
        }
    }
}
