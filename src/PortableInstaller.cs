using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

namespace GtnhMigrator
{
    // Use the running EXE's own location. No downloaded commands, helper scripts or elevation.
    internal static class PortableInstaller
    {
        const string ReadyVariable = "GTNH_MIGRATOR_UPDATE_READY";
        const string Prefix = @"Local\GTNH-Client-Migrator-";

        internal static void Install(AppUpdate update, byte[] data)
        {
            Replace(typeof(PortableInstaller).Assembly.Location, AppUpdate.Current, update, data,
                path => Restart(path, update.Version));
        }

        static void CheckImage(string path, Version expected)
        {
            if (!Paths.IsFile(path)) throw new IOException("找不到应用程序文件。");
            var name = AssemblyName.GetAssemblyName(path);
            if (name.Name != Path.GetFileNameWithoutExtension(AppUpdate.FileName) || name.Version != expected ||
                FileVersionInfo.GetVersionInfo(path).FileVersion != expected.ToString())
                throw new InvalidDataException("应用名称或版本不符，已停止更新。");
        }

        internal static void Replace(string target, Version current, AppUpdate update, byte[] data, Action<string> start)
        {
            if (update.Version <= current) throw new InvalidDataException("只允许安装更新的正式版。");
            update.Verify(data);
            string folder = Path.GetDirectoryName(target);
            if (!Paths.Compare.Equals(Paths.DirectoryPath(folder), folder) ||
                !Paths.Compare.Equals(Path.GetExtension(target), ".exe"))
                throw new IOException("请将 EXE 放在可写的本地文件夹中。");

            using (var gate = new Mutex(false, Prefix + "Install"))
            {
                try { if (!gate.WaitOne(0)) throw new IOException("另一个窗口正在安装更新。"); }
                catch (AbandonedMutexException) { /* We now own the mutex. Recheck all files below. */ }
                try
                {
                    CheckImage(target, current);
                    string oldHash = Migration.Hash(target);
                    string temporary = Paths.Child(folder, ".gtnh-" + Guid.NewGuid().ToString("N") + ".tmp");
                    string backup = target + ".v" + current.ToString(3) + ".bak";
                    if (Paths.Attributes(backup).HasValue)
                        backup = target + "." + Guid.NewGuid().ToString("N") + ".bak";
                    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        try { file.Write(data, 0, data.Length); file.Flush(true); }
                        catch { file.Close(); File.Delete(temporary); throw; }
                    }
                    try
                    {
                        CheckImage(temporary, update.Version);
                        if (!Matches(temporary, update.Sha256) || !Matches(target, oldHash) || Paths.Attributes(backup).HasValue)
                            throw new IOException("文件在更新期间发生变化，请重新检查。");
                        File.Replace(temporary, target, backup);
                        // Keep the verified image locked until the new window has rendered.
                        using (var image = File.OpenRead(target))
                        {
                            if (!String.Equals(Migration.Hash(image), update.Sha256, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("替换后的 EXE 校验失败。");
                            start(target);
                        }
                    }
                    catch (Exception error)
                    {
                        if (Paths.IsFile(backup))
                        {
                            try
                            {
                                if (!Matches(backup, oldHash)) throw new IOException("旧版备份校验失败。");
                                // The old executable is still mapped by this process. Windows may
                                // refuse to open that .bak for the write access ReplaceFile needs.
                                // Restore through a fresh verified copy, leaving the backup intact.
                                if (!Matches(target, oldHash))
                                {
                                    if (Paths.IsFile(target) && !Matches(target, update.Sha256))
                                        throw new IOException("应用文件已被其他程序改动。");
                                    File.Copy(backup, temporary);
                                    if (!Matches(temporary, oldHash)) throw new IOException("旧版副本校验失败。");
                                    if (Paths.IsFile(target)) File.Replace(temporary, target, null);
                                    else File.Move(temporary, target);
                                }
                                if (!Matches(target, oldHash)) throw new IOException("恢复后校验失败。");
                            }
                            catch (Exception restore)
                            {
                                throw new IOException("无法自动恢复，请检查旧版备份\n" + backup + "\n" + restore.Message, error);
                            }
                            throw new IOException("更新未完成，已恢复旧版。\n" + error.Message, error);
                        }
                        throw;
                    }
                    finally { if (Paths.IsFile(temporary)) File.Delete(temporary); }
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        static bool Matches(string file, string sha)
        {
            return String.Equals(Migration.Hash(file), sha, StringComparison.OrdinalIgnoreCase);
        }

        static void Restart(string path, Version version)
        {
            string id = Guid.NewGuid().ToString("N");
            using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Prefix + version + "-" + id))
            {
                var launch = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path) };
                launch.EnvironmentVariables[ReadyVariable] = id;
                using (var next = Process.Start(launch))
                {
                    var elapsed = Stopwatch.StartNew();
                    while (!ready.WaitOne(100))
                        if (next == null || next.HasExited || elapsed.Elapsed.TotalSeconds >= 30)
                            throw new IOException("新版窗口未能正常启动。");
                }
            }
        }

        internal static bool SignalReady()
        {
            string id = Environment.GetEnvironmentVariable(ReadyVariable);
            if (String.IsNullOrEmpty(id)) return false;
            Environment.SetEnvironmentVariable(ReadyVariable, null);
            Guid parsed;
            EventWaitHandle ready;
            if (!Guid.TryParseExact(id, "N", out parsed) ||
                !EventWaitHandle.TryOpenExisting(Prefix + AppUpdate.Current + "-" + id, out ready))
                throw new IOException("更新会话已结束。");
            using (ready) ready.Set();
            return true;
        }
    }
}
