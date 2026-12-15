using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace GtnhMigrator
{
    internal static class StartupCheck
    {
        internal static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GTNH-Client-Migrator"); }
        }

        const string Disabled = "startup-check.off";

        internal static bool Enabled(string folder)
        {
            return !Paths.IsDirectory(folder) || !Paths.Attributes(Paths.Child(folder, Disabled)).HasValue;
        }

        internal static void Save(string folder, bool enabled)
        {
            Directory.CreateDirectory(folder);
            Paths.DirectoryPath(folder);
            string path = Paths.Child(folder, Disabled);
            if (enabled)
            {
                if (Paths.IsFile(path))
                {
                    if (new FileInfo(path).Length != 0) throw new IOException("设置文件异常。");
                    File.Delete(path);
                }
            }
            else if (!Paths.IsFile(path))
                using (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        }
    }

    internal sealed partial class MainWindow
    {
        AppUpdate available;
        CancellationTokenSource checking, downloading;

        void ConnectUpdates()
        {
            var automatic = Get<CheckBox>("AutoCheck");
            automatic.Click += (s, e) => {
                bool enabled = automatic.IsChecked == true;
                try
                {
                    StartupCheck.Save(StartupCheck.Folder, enabled);
                    if (!enabled && checking != null) checking.Cancel();
                    ShowToast(enabled ? "已开启启动时检查更新" : "已关闭启动时检查更新");
                }
                catch (Exception)
                {
                    automatic.IsChecked = !enabled;
                    ShowToast("无法保存设置，请检查本地文件夹权限");
                }
            };
            Button("UpdateAction").Click += async (s, e) => {
                if (downloading != null) { downloading.Cancel(); return; }
                if (busy || checking != null) return;
                if (available == null) await CheckForUpdate(AppUpdate.Check, false);
                else await ConfirmUpdate(available);
            };
            View.Closed += (s, e) => { if (checking != null) checking.Cancel(); };
        }

        internal async void FirstRender(object sender, EventArgs e)
        {
            View.ContentRendered -= FirstRender;
            bool enabled;
            try { enabled = StartupCheck.Enabled(StartupCheck.Folder); }
            catch (Exception) { enabled = false; }
            Get<CheckBox>("AutoCheck").IsChecked = enabled;
            bool updated;
            try { updated = PortableInstaller.SignalReady(); }
            catch (Exception) { View.Close(); return; }
            if (updated)
            {
                Label("UpdateStatus").Text = "更新完成";
                ShowToast("已更新至 v" + AppUpdate.Current.ToString(3));
            }
            else if (enabled) await CheckForUpdate(AppUpdate.Check, true);
        }

        internal async Task CheckForUpdate(Func<CancellationToken, Task<AppUpdate>> check, bool automatic)
        {
            if (checking != null || busy) return;
            var action = Button("UpdateAction");
            var state = Label("UpdateStatus");
            var gear = Button("SettingsMode");
            action.IsEnabled = false;
            state.Text = "正在检查…";
            state.ToolTip = null;
            using (var stop = new CancellationTokenSource())
            {
                checking = stop;
                try
                {
                    var result = await check(stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    available = result;
                    if (available == null)
                    {
                        state.Text = "已是最新版本";
                        gear.ToolTip = "设置 · 配置库与应用更新";
                    }
                    else
                    {
                        state.Text = "可更新到 v" + result.Version.ToString(3);
                        state.ToolTip = "GitHub Releases · " + Storage.Format(result.Size) + "\nSHA-256  " + result.Sha256;
                        gear.ToolTip = "设置 · " + state.Text;
                        if (automatic && !busy && !settingsOpen && toast.Visibility != Visibility.Visible)
                            ShowToast("发现新版 v" + result.Version.ToString(3) + "，可在设置中安装");
                    }
                }
                catch (Exception ex)
                {
                    state.Text = stop.IsCancellationRequested ? "已取消检查" : "检查失败，请重试";
                    if (!stop.IsCancellationRequested)
                        state.ToolTip = ex is OperationCanceledException ? "连接 GitHub 超时。" : ex.Message;
                }
                finally
                {
                    checking = null;
                    action.IsEnabled = true;
                    action.Content = available == null ? "检查更新" : "下载并安装";
                    action.Tag = available == null ? null : "Install";
                    Get<FrameworkElement>("UpdateDot").Visibility = available == null ? Visibility.Collapsed : Visibility.Visible;
                }
            }
        }

        async Task ConfirmUpdate(AppUpdate update)
        {
            string version = "v" + update.Version.ToString(3);
            string prompt = "将迁移工具从 v" + AppUpdate.Current.ToString(3) + " 更新至 " + version +
                "（" + Storage.Format(update.Size) + "）。\n\n将从 GitHub 下载并校验 EXE，在原位置保留旧版 .bak 备份。" +
                "\n重启后需要重新选择目录和预览，不会改动游戏数据。\n\n现在安装并重启吗？";
            if (MessageBox.Show(View, prompt, "更新迁移工具", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            var action = Button("UpdateAction");
            var state = Label("UpdateStatus");
            var auto = Get<CheckBox>("AutoCheck");
            var library = Get<CheckBox>("DownloadMissing");
            SetBusy(true);
            auto.IsEnabled = library.IsEnabled = false;
            action.Content = "取消下载";
            state.Text = "正在下载 " + version;
            bool restarted = false;
            using (var stop = new CancellationTokenSource())
            {
                downloading = stop;
                try
                {
                    byte[] data = await update.Download(stop.Token);
                    stop.Token.ThrowIfCancellationRequested();
                    downloading = null;
                    action.Content = "正在安装";
                    action.IsEnabled = false;
                    state.Text = "正在校验并重启…";
                    await Task.Run(() => PortableInstaller.Install(update, data));
                    restarted = true;
                }
                catch (Exception ex)
                {
                    state.Text = "可更新到 " + version;
                    if (stop.IsCancellationRequested) ShowToast("已取消下载");
                    else MessageBox.Show(View, ex is OperationCanceledException ? "下载超时，请重试。" : ex.Message,
                        "未能更新迁移工具", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally
                {
                    downloading = null;
                    SetBusy(false);
                    action.IsEnabled = auto.IsEnabled = library.IsEnabled = true;
                    action.Content = "下载并安装";
                }
            }
            if (restarted) View.Close();
        }
    }
}
