using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

[assembly: AssemblyTitle("GTNH 客户端迁移")]
[assembly: AssemblyProduct("GTNH Client Migrator")]
[assembly: AssemblyDescription("GT New Horizons 跨目录客户端迁移与回滚工具")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace GtnhMigrator
{
    internal static class Program
    {
        [STAThread]
        static int Main()
        {
            try
            {
                var app = new Application();
                var controller = new MainWindow();
                return app.Run(controller.View);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.GetBaseException().Message, "GTNH 客户端迁移", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }
    }

    internal sealed partial class MainWindow
    {
        internal readonly Window View;
        readonly TextBox source, target;
        readonly TextBlock backupInfo, backupText, status, note;
        readonly Button primary, recheck, details;
        readonly Border toast;
        readonly ProgressBar toastProgress;
        AnimationClock toastClock;
        bool rollback, busy, settingsOpen;
        CancellationTokenSource previewStop;
        bool downloadMissing = true;
        Plan preview;
        string backupId, oldOriginal = "", newOriginal = "";

        T Get<T>(string name) where T : FrameworkElement { return (T)View.FindName(name); }
        Button Button(string name) { return Get<Button>(name); }
        TextBlock Label(string name) { return Get<TextBlock>(name); }

        public MainWindow()
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var input = assembly.GetManifestResourceStream("Main.xaml"))
                View = (Window)XamlReader.Load(input);
            using (var icon = assembly.GetManifestResourceStream("GTNH.ico"))
            {
                var images = new IconBitmapDecoder(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames;
                View.Icon = images.First(x => x.PixelWidth == 32);
                Get<Image>("Logo").Source = images.First(x => x.PixelWidth == 128);
            }
            View.Height = Math.Min(View.Height, SystemParameters.WorkArea.Height);
            View.Width = Math.Min(View.Width, SystemParameters.WorkArea.Width);
            source = Get<TextBox>("Source");
            target = Get<TextBox>("Target");
            status = Label("Status");
            note = Label("Note");
            backupInfo = Label("BackupInfo");
            backupText = Label("BackupText");
            primary = Button("Primary");
            recheck = Button("Recheck");
            details = Button("Details");
            toast = Get<Border>("Toast");
            toastProgress = Get<ProgressBar>("ToastProgress");
            toast.MouseEnter += (s, e) => { if (toastClock != null) toastClock.Controller.Pause(); };
            toast.MouseLeave += (s, e) => { if (toastClock != null) toastClock.Controller.Resume(); };
            Button("DismissToast").Click += (s, e) => HideToast();
            View.Closed += (s, e) => HideToast();

            Connect(source);
            Connect(target);
            ConnectSettings();
            ConnectPreview();
            Label("AppVersion").Text = "GTNH Client Migrator   v" + assembly.GetName().Version.ToString(3);
            Button("MoveMode").Click += (s, e) => Navigate(false);
            Button("UndoMode").Click += (s, e) => Navigate(true);
            Button("Swap").Click += (s, e) => {
                if (source.Text == target.Text && oldOriginal == newOriginal) return;
                string original = oldOriginal;
                oldOriginal = newOriginal;
                newOriginal = original;
                string previous = source.Text;
                source.Text = target.Text;
                target.Text = previous;
                ResetPlan();
                ShowToast("已交换来源和目标");
            };
            Button("BackupPicker").Click += (s, e) => PickBackup();
            Button("Refresh").Click += (s, e) => PickBackup();
            primary.Click += (s, e) => {
                if (preview != null && preview.Count > 0) Confirm();
                else if (rollback && backupId == null) PickBackup();
                else Preview();
            };
            recheck.Click += (s, e) => Preview();
            details.Click += (s, e) => ShowDetails();
            View.Closing += (s, e) => { if (busy) e.Cancel = true; };
            SetMode(false);
        }

        void Connect(TextBox box)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(360) };
            timer.Tick += async (s, e) => {
                if (busy) return;
                timer.Stop();
                string path = box.Text;
                if (String.IsNullOrWhiteSpace(path)) return;
                try
                {
                    bool restore = rollback && box == target;
                    var game = await Task.Run(() => restore ? GameInstance.OpenForRollback(path) : GameInstance.Open(path));
                    if (box.Text == path) Describe(box, game);
                }
                catch (ServerDirectoryException)
                {
                    if (box.Text == path && !busy) Label(box.Name + "Info").Text = "检测到服务端目录，请重新选择客户端实例。";
                }
                catch (Exception)
                {
                    if (box.Text == path && !busy)
                        Label(box.Name + "Info").Text = "未识别到单个 GTNH 实例。按 Enter 检查目录或选择子实例。";
                }
            };
            box.TextChanged += (s, e) => {
                timer.Stop();
                if (box == target) ResetBackup();
                Hint(box);
                ResetPlan();
                if (!String.IsNullOrWhiteSpace(box.Text)) timer.Start();
            };
            box.KeyDown += (s, e) => {
                if (e.Key == Key.Enter) { e.Handled = true; CheckFolder(box); }
            };
            ConnectDrop(box, CheckFolder);
            Button(box.Name + "Browse").Click += (s, e) => Browse(box);
            Button(box.Name + "Picker").Click += (s, e) => FindPrism(box);
            Hint(box);
        }

        static void ConnectDrop(TextBox box, Action<TextBox> check = null)
        {
            box.PreviewDragOver += (s, e) => {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            box.PreviewDrop += (s, e) => {
                e.Handled = true;
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null || files.Length != 1) return;
                box.Text = files[0];
                if (check != null) check(box);
            };
        }

        void Hint(TextBox box)
        {
            var text = Label(box.Name + "Info");
            text.ClearValue(FrameworkElement.ToolTipProperty);
            text.Foreground = (Brush)View.Resources["Hint"];
            text.Text = !String.IsNullOrWhiteSpace(box.Text) ? "正在识别目录…" :
                box == source ? "可选 Prism 实例、.minecraft 或 versions 下的版本目录。" :
                rollback ? "选择迁移时使用的目标目录，无需提供旧实例。" :
                "可选其他磁盘或启动器中的 GTNH 游戏目录。";
        }

        void Describe(TextBox box, GameInstance game)
        {
            var text = Label(box.Name + "Info");
            text.Foreground = (Brush)View.Resources["Teal"];
            string path = game.Game;
            if (path.Length > 60)
            {
                int separator = path.IndexOf('\\', path.Length - 55);
                if (separator > 0) path = Path.GetPathRoot(path) + "…" + path.Substring(separator);
            }
            text.Text = "GTNH " + game.Version + "   ·   " + path;
            text.ToolTip = game.Game;
        }

        void SetMode(bool undo)
        {
            HideToast();
            rollback = undo;
            Button("MoveMode").Tag = undo ? "Inactive" : "Active";
            Button("UndoMode").Tag = undo ? "Active" : "Inactive";
            foreach (string name in new[] { "Source", "SourceBrowse", "SourcePicker", "SourceInfo", "Swap" })
                Get<FrameworkElement>(name).Visibility = undo ? Visibility.Collapsed : Visibility.Visible;
            foreach (string name in new[] { "BackupPicker", "BackupText", "BackupInfo", "Refresh" })
                Get<FrameworkElement>(name).Visibility = undo ? Visibility.Visible : Visibility.Collapsed;
            foreach (string name in new[] { "Target", "TargetBrowse", "TargetPicker" })
                Grid.SetRow(Get<FrameworkElement>(name), undo ? 0 : 2);
            Grid.SetRow(Label("TargetInfo"), undo ? 1 : 3);
            target.Tag = undo ? "粘贴需要回滚的游戏目录，或拖入文件夹" : "粘贴新版游戏目录，或拖入文件夹";
            Label("FirstLabel").Text = undo ? "目标实例" : "来源实例";
            Label("SecondLabel").Text = undo ? "迁移备份" : "目标实例";
            Label("TableTitle").Text = undo ? "回滚内容" : "迁移内容";
            Get<CheckBox>("IncludeWorlds").Visibility = undo ? Visibility.Collapsed : Visibility.Visible;
            Label("AddTitle").Text = undo ? "撤销新增" : "新增";
            Label("ReplaceTitle").Text = undo ? "还原" : "覆盖";
            Label("SameTitle").Text = undo ? "无需还原" : "不变";
            if (String.IsNullOrWhiteSpace(target.Text)) Hint(target);
            ResetBackup();
            ResetPlan();
        }

        void ResetBackup()
        {
            backupId = null;
            backupText.Text = "选择迁移备份";
            backupInfo.Text = "从目标实例的 .gtnh-migration 目录读取历史备份。";
        }

        void ResetPlan()
        {
            preview = null;
            ShowInstances();
            ShowRows(null);
            SetStatus("", "");
            UpdateButtons();
        }

        void HideToast()
        {
            if (toastClock != null)
            {
                toastClock.Controller.Remove();
                toastClock = null;
            }
            toast.Visibility = Visibility.Collapsed;
            toastProgress.ApplyAnimationClock(RangeBase.ValueProperty, null);
            toast.BeginAnimation(UIElement.OpacityProperty, null);
            toast.RenderTransform.BeginAnimation(TranslateTransform.YProperty, null);
        }

        void ShowToast(string message)
        {
            bool opening = toast.Visibility != Visibility.Visible;
            HideToast();
            Label("ToastMessage").Text = message;
            toast.Visibility = Visibility.Visible;
            if (opening && View.IsVisible && SystemParameters.ClientAreaAnimation)
            {
                var rise = new DoubleAnimation(9, 0, TimeSpan.FromMilliseconds(170)) {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                };
                toast.RenderTransform.BeginAnimation(TranslateTransform.YProperty, rise);
            }

            // The bar itself controls dismissal. A replaced notification cannot close its successor.
            var clock = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(5)).CreateClock();
            toastClock = clock;
            clock.Completed += (s, e) => {
                if (toastClock != clock) return;
                if (!SystemParameters.ClientAreaAnimation) { HideToast(); return; }
                var duration = TimeSpan.FromMilliseconds(160);
                var fade = new DoubleAnimation(1, 0, duration);
                fade.Completed += (sender, args) => { if (toastClock == clock) HideToast(); };
                toast.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 10, duration));
                toast.BeginAnimation(UIElement.OpacityProperty, fade);
            };
            toastProgress.ApplyAnimationClock(RangeBase.ValueProperty, clock);
            if (toast.IsMouseOver) clock.Controller.Pause();
        }

        // Operational status is also used for confirmation and must outlive a notification.
        void SetStatus(string title, string caption)
        {
            if (title.Length > 0) HideToast();
            Button("ShowReplacements").Visibility = Label("StorageSummary").Visibility = Visibility.Collapsed;
            note.ClearValue(TextBlock.ForegroundProperty);
            Get<System.Windows.Shapes.Path>("StatusIcon").Stroke = (Brush)View.Resources["Teal"];
            Get<DockPanel>("WorkStatus").Visibility = title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            status.Text = title;
            note.Text = caption;
        }

        void UpdateButtons()
        {
            bool hasPlan = preview != null;
            bool ready = hasPlan && preview.Count > 0;
            bool path = !String.IsNullOrWhiteSpace(target.Text);
            details.Visibility = hasPlan && preview.Files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            recheck.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            primary.IsEnabled = !busy && path && (rollback || !String.IsNullOrWhiteSpace(source.Text)) &&
                !(ready && preview.InsufficientSpace);
            Button("CancelPreview").Visibility = previewStop == null ? Visibility.Collapsed : Visibility.Visible;
            Button("BackupPicker").IsEnabled = Button("Refresh").IsEnabled = path;
            Label("PrimaryText").Text = busy ? "处理中" :
                ready ? (rollback ? "开始回滚" : "开始迁移") :
                hasPlan ? "重新预览" : rollback ? (backupId == null ? "选择备份" : "预览回滚") : "预览迁移";
        }

        void SetBusy(bool active)
        {
            busy = active;
            if (active) HideToast();
            Get<Grid>("Inputs").IsEnabled = !active;
            Get<Border>("SummaryCard").IsEnabled = Get<Grid>("PreviewTable").IsEnabled = !active;
            Button("ShowReplacements").IsEnabled = !active;
            Get<StackPanel>("Navigation").IsEnabled = !active;
            recheck.IsEnabled = details.IsEnabled = !active;
            Get<ProgressBar>("Progress").Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            UpdateButtons();
        }

        // Keep hashing, disk discovery and file operations off the UI thread.
        async void Run(Func<Task> task)
        {
            if (busy) return;
            SetBusy(true);
            try { await task(); }
            catch (OperationCanceledException)
            {
                ResetPlan();
                ShowToast("已取消预览");
            }
            catch (Exception ex)
            {
                ResetPlan();
                SetStatus("操作已停止", ex.Message.Split('\n')[0]);
                MessageBox.Show(View, ex.Message, "GTNH 客户端迁移", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { SetBusy(false); }
        }

        Action<string> Reporter()
        {
            var timer = Stopwatch.StartNew();
            var request = previewStop;
            var progress = new Progress<string>(line => {
                if (busy && previewStop == request && (request == null || !request.IsCancellationRequested)) note.Text = line;
            });
            return line => {
                // A network request can start within the first 90 ms and take seconds.
                if (timer.ElapsedMilliseconds < 90 && !line.StartsWith("配置库", StringComparison.Ordinal)) return;
                timer.Restart();
                ((IProgress<string>)progress).Report(line);
            };
        }

        void Browse(TextBox box)
        {
            Run(async () => {
                string path = FolderPicker.Select(View, box == source ? "选择来源实例或游戏目录" : "选择目标实例或游戏目录", box.Text);
                if (path == null) return;
                box.Text = path;
                await Resolve(box);
            });
        }

        void CheckFolder(TextBox box)
        {
            Run(async () => { await Resolve(box); });
        }

        // A folder may refer to one game, a Prism data directory or a launcher collection.
        async Task<GameInstance> Resolve(TextBox box, CancellationToken token = default(CancellationToken))
        {
            string path = box.Text;
            var match = await Task.Run(() => {
                try { return Tuple.Create(rollback && box == target ? GameInstance.OpenForRollback(path) :
                    GameInstance.Open(path), (List<GameInstance>)null); }
                catch (ServerDirectoryException) { throw; }
                catch (IOException)
                {
                    token.ThrowIfCancellationRequested();
                    var found = Discovery.FindUnder(path, false, token);
                    if (found.Count == 0) throw;
                    return Tuple.Create((GameInstance)null, found);
                }
            }, token);
            token.ThrowIfCancellationRequested();
            if (match.Item1 != null)
            {
                Describe(box, match.Item1);
                return match.Item1;
            }
            Label(box.Name + "Info").Text = "找到 " + match.Item2.Count + " 个实例，按 Enter 重新选择。";
            InstanceMenu(box, match.Item2);
            return null;
        }

        void FindPrism(TextBox box)
        {
            Run(async () => {
                string previous = status.Text, caption = note.Text;
                SetStatus("正在查找 Prism 实例…", "也可以直接浏览或粘贴游戏目录。");
                var found = await Task.Run(() => Discovery.FindInstalled());
                SetStatus(previous, caption);
                InstanceMenu(box, found);
            });
        }

        ContextMenu MenuFor(FrameworkElement anchor)
        {
            return new ContextMenu {
                PlacementTarget = anchor, Placement = PlacementMode.Bottom, MaxHeight = 410,
                MaxWidth = Math.Min(740, View.ActualWidth - 40), MinWidth = 300,
                FontFamily = View.FontFamily, FontSize = 14, Padding = new Thickness(3, 5, 3, 5)
            };
        }

        void InstanceMenu(TextBox box, List<GameInstance> found)
        {
            var menu = MenuFor(box);
            if (found.Count == 0)
                menu.Items.Add(new MenuItem { Header = "未自动找到 Prism 实例，请手动选择", IsEnabled = false });
            foreach (var instance in found)
            {
                var caption = new StackPanel { Margin = new Thickness(2, 4, 12, 4) };
                caption.Children.Add(new TextBlock { Text = instance.Name + "   ·   GTNH " + instance.Version, FontWeight = FontWeights.SemiBold });
                caption.Children.Add(new TextBlock { Text = instance.Game, FontSize = 12, Foreground = (Brush)View.Resources["Hint"],
                    TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = menu.MaxWidth - 75 });
                var item = new MenuItem { Header = caption, ToolTip = instance.Game };
                item.Click += (s, e) => { box.Text = instance.Game; Describe(box, instance); };
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var choose = new MenuItem { Header = "浏览其他目录…" };
            choose.Click += (s, e) => Browse(box);
            menu.Items.Add(choose);
            menu.IsOpen = true;
        }

        void PickBackup()
        {
            Run(async () => {
                ResetBackup();
                ResetPlan();
                var game = await Resolve(target);
                if (game == null) return;
                string[] ids = await Task.Run(() => Migration.Backups(game));
                backupInfo.Text = game.BackupRoot;
                if (ids.Length == 0)
                {
                    SetStatus("此实例没有可用的迁移备份", game.BackupRoot);
                    return;
                }
                var menu = MenuFor(Button("BackupPicker"));
                foreach (string id in ids)
                {
                    string date = id.Substring(0, 4) + "-" + id.Substring(4, 2) + "-" + id.Substring(6, 2)
                        + "   " + id.Substring(9, 2) + ":" + id.Substring(11, 2) + ":" + id.Substring(13, 2);
                    string text = date + "     ·     " + id.Substring(16);
                    var item = new MenuItem { Header = text, ToolTip = id, Padding = new Thickness(12, 7, 12, 7) };
                    item.Click += (s, e) => {
                        backupId = id;
                        backupText.Text = text;
                        backupInfo.Text = Path.Combine(game.BackupRoot, id);
                        ResetPlan();
                    };
                    menu.Items.Add(item);
                }
                menu.IsOpen = true;
            });
        }

        void ConnectSettings()
        {
            // Keep both sections in reach on short displays, without shrinking text or controls.
            Get<ScrollViewer>("SettingsPage").SizeChanged += (s, e) => {
                bool compact = e.NewSize.Height < 540;
                Get<StackPanel>("SettingsBody").Margin = compact ? new Thickness(24, 10, 24, 10) : new Thickness(24, 19, 24, 18);
                Get<DockPanel>("SettingsTitle").Margin = new Thickness(1, 0, 0, compact ? 7 : 15);
                Get<Border>("OriginalHeader").Height = Get<Border>("LibraryHeader").Height = compact ? 43 : 55;
                Get<StackPanel>("OriginalFields").Margin = compact ? new Thickness(23, 10, 23, 10) : new Thickness(23, 18, 23, 21);
                Get<DockPanel>("LibraryFields").Margin = compact ? new Thickness(23, 10, 23, 10) : new Thickness(23, 17, 23, 19);
            };
            Button("SettingsMode").Click += (s, e) => ToggleSettings();
            var downloads = Get<CheckBox>("DownloadMissing");
            downloads.Checked += (s, e) => {
                if (settingsOpen) ShowToast("已开启按需下载");
            };
            downloads.Unchecked += (s, e) => {
                if (settingsOpen) ShowToast("已关闭按需下载");
            };
            View.PreviewKeyDown += (s, e) => {
                if (settingsOpen && e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Navigate(rollback);
                }
            };
            Button("Auto").Click += (s, e) => {
                if (Get<TextBox>("OldPath").Text.Length == 0 && Get<TextBox>("NewPath").Text.Length == 0) return;
                Get<TextBox>("OldPath").Clear();
                Get<TextBox>("NewPath").Clear();
                ShowToast("已恢复自动查找原包");
            };
            foreach (var side in new[] { "Old", "New" })
            {
                var input = Get<TextBox>(side + "Path");
                Button(side + "Zip").Click += (s, e) => {
                    var picker = new Microsoft.Win32.OpenFileDialog {
                        Title = "选择未修改的 GTNH 客户端原包", Filter = "客户端压缩包 (*.zip)|*.zip", CheckFileExists = true
                    };
                    if (picker.ShowDialog(View) == true) input.Text = picker.FileName;
                };
                Button(side + "Folder").Click += (s, e) => {
                    try
                    {
                        string dir = FolderPicker.Select(View, "选择独立的原版客户端目录", input.Text);
                        if (dir != null) input.Text = dir;
                    }
                    catch (Exception ex) { MessageBox.Show(View, ex.Message, "目录选择失败"); }
                };
                ConnectDrop(input);
            }
        }

        void ToggleSettings()
        {
            if (busy) return;
            if (settingsOpen) { Navigate(rollback); return; }
            Get<TextBox>("OldPath").Text = oldOriginal;
            Get<TextBox>("NewPath").Text = newOriginal;
            Get<CheckBox>("DownloadMissing").IsChecked = downloadMissing;
            ShowSettings(true);
            Get<ScrollViewer>("SettingsPage").ScrollToTop();
        }

        void ShowSettings(bool open)
        {
            HideToast();
            settingsOpen = open;
            Get<ScrollViewer>("SettingsPage").Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            Get<ScrollViewer>("WorkPage").Visibility = Get<Border>("WorkFooter").Visibility =
                open ? Visibility.Collapsed : Visibility.Visible;
            Button("SettingsMode").Tag = open ? "Active" : "Inactive";
            Button(rollback ? "UndoMode" : "MoveMode").Tag = open ? "Inactive" : "Active";
        }

        void Navigate(bool undo)
        {
            if (busy) return;
            if (settingsOpen)
            {
                string older = Get<TextBox>("OldPath").Text.Trim();
                string newer = Get<TextBox>("NewPath").Text.Trim();
                bool download = Get<CheckBox>("DownloadMissing").IsChecked == true;
                bool changed = older != oldOriginal || newer != newOriginal || download != downloadMissing;
                oldOriginal = older;
                newOriginal = newer;
                downloadMissing = download;
                ShowSettings(false);
                // Only the migration plan depends on the original configurations.
                if (changed && !rollback && !undo)
                {
                    bool hadPreview = preview != null;
                    ResetPlan();
                    if (hadPreview) ShowToast("设置已更改，请重新预览迁移");
                }
                Button(undo ? "UndoMode" : "MoveMode").Focus();
            }
            if (rollback != undo) SetMode(undo);
        }

        void Preview()
        {
            Run(async () => {
                using (var stop = new CancellationTokenSource())
                {
                    previewStop = stop;
                    Button("CancelPreview").IsEnabled = true;
                    try
                    {
                        ResetPlan();
                        SetStatus(rollback ? "正在校验备份…" : "正在比较文件…", "预览期间不会写入游戏目录。");
                        var from = rollback ? null : await Resolve(source, stop.Token);
                        if (!rollback && from == null) { ResetPlan(); return; }
                        var to = await Resolve(target, stop.Token);
                        if (to == null) { ResetPlan(); return; }
                        var report = Reporter();
                        var options = new PreviewOptions {
                            OldOriginal = oldOriginal, NewOriginal = newOriginal, DownloadMissing = downloadMissing,
                            IncludeWorlds = Get<CheckBox>("IncludeWorlds").IsChecked == true, Token = stop.Token
                        };
                        var plan = await Task.Run(() => rollback ?
                            Migration.PreviewUndo(to, backupId, report, stop.Token) :
                            Migration.PreviewWithOptions(from, to, report, options), stop.Token);
                        stop.Token.ThrowIfCancellationRequested();
                        ShowPreview(plan);
                    }
                    finally { previewStop = null; }
                }
            });
        }

        void CancelPreview()
        {
            if (previewStop == null || previewStop.IsCancellationRequested) return;
            Button("CancelPreview").IsEnabled = false;
            SetStatus("正在取消预览…", "正在结束当前读取。");
            previewStop.Cancel();
        }

        internal void ShowPreview(Plan plan)
        {
            preview = plan;
            ShowInstances();
            ShowRows(plan);
            string title = plan.Count == 0 ? (rollback ? "已回滚，无需再次还原" :
                plan.Skipped > 0 || plan.SettingsWarning != null ? "无需写入，部分内容已跳过" : "没有需要迁移的文件") :
                (rollback ? "将撤销新增 " + plan.Adds + " 项，还原 " + plan.Replaces + " 项" :
                String.Format("新增 {0:N0} 个文件，覆盖 {1:N0} 个", plan.Adds, plan.Replaces));
            SetStatus(title, rollback ? (plan.Count == 0 ? "可更换目录或重新预览。" : "请核对目标目录，并在继续前关闭 Minecraft。") :
                plan.Replaces > 0 ? "覆盖前将自动备份" : plan.Count > 0 ? "不覆盖已有文件" : "可更换目录或重新预览。");
            ShowCosts(plan);
            UpdateButtons();
        }

        void Confirm()
        {
            var plan = preview;
            string title = rollback ? "确认回滚" : "确认迁移";
            string message = (rollback ? "备份编号  " + plan.BackupId : "来源  GTNH " + plan.Source.Version + "\n" + plan.Source.Game)
                + "\n\n目标  GTNH " + plan.Target.Version + "\n" + plan.Target.Game
                + "\n\n" + status.Text + "。\n" + (rollback ? "将撤销新增文件，迁入的世界会移回备份目录。" :
                    Label("StorageSummary").Text + "\n" + plan.SettingsStatus + "。" +
                    (plan.IncludeWorlds ? "" : "\n本次不迁移单人世界及对应的地图和路标。") +
                    MapWarning(plan) + "\n备份保存在目标的 .gtnh-migration 文件夹。")
                + (plan.RenamedWorlds.Count == 0 ? "" : "\n\n同名世界将另存 " + plan.RenamedWorlds.Count + " 份。\n" +
                    String.Join("\n", plan.RenamedWorlds.Take(4)))
                + "\n\n请确认已关闭 Minecraft。是否继续？";
            if (MessageBox.Show(View, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            Run(async () => {
                SetStatus(rollback ? "正在回滚…" : "正在迁移…", "请勿启动游戏或关闭程序。");
                var report = Reporter();
                string backup = await Task.Run(() => Migration.Apply(plan, report));
                ResetPlan();
                if (rollback) ResetBackup();
                string result = (rollback ? "回滚完成，已还原或撤销 " : "迁移完成，已复制 ") + plan.Count + " 个文件";
                SetStatus(result, "备份位置  " + backup);
                MessageBox.Show(View, result + "。\n\n备份位置\n" + backup, "GTNH 客户端迁移", MessageBoxButton.OK, MessageBoxImage.Information);
            });
        }

        static readonly string[] Icons = {
            "M2,5 H6 M10,5 H20 M2,12 H12 M16,12 H20 M2,19 H6 M10,19 H20 M6,5 A2,2 0 1 0 10,5 A2,2 0 1 0 6,5 M12,12 A2,2 0 1 0 16,12 A2,2 0 1 0 12,12 M6,19 A2,2 0 1 0 10,19 A2,2 0 1 0 6,19",
            "M2,3 H20 V10 H2 Z M2,14 H20 V21 H2 Z M5,6.5 H7 M5,17.5 H7",
            "M2,5 L8,2 15,5 21,2 V18 L15,21 8,18 2,21 Z M8,2 V18 M15,5 V21",
            "M2,9 L6,3 H17 L21,9 11.5,21 Z M2,9 H21 M6,3 L9,9 11.5,21 14,9 17,3",
            "M9,5 A3,3 0 1 0 15,5 A3,3 0 1 0 9,5 M1,18 A3,3 0 1 0 7,18 A3,3 0 1 0 1,18 M17,18 A3,3 0 1 0 23,18 A3,3 0 1 0 17,18 M6,15 L10,8 M14,8 L18,15 M7,18 H17",
            "M2,3 Q7,2 11,5 Q15,2 20,3 V19 Q15,18 11,21 Q7,18 2,19 Z M11,5 V21",
            "M2,6 L11,1 20,6 V16 L11,21 2,16 Z M2,6 L11,11 20,6 M11,11 V21",
            "M2,2 H19 V20 H2 Z M6,7 H10 M6,11 H15 M6,15 H13"
        };

        void ShowRows(Plan plan)
        {
            Get<ItemsControl>("Rows").ItemsSource = Scope.All.Select((scope, i) => {
                var files = plan == null ? null : plan.Files.Where(x => x.Category == scope.Label).ToList();
                bool uncheckedSettings = scope.Label == PackSettings.Label && !rollback && plan != null && plan.SettingsSources == null;
                Func<string, string> count = action => {
                    if (uncheckedSettings) return "";
                    int n = files == null ? 0 : files.Count(x => x.Action == action);
                    return n == 0 ? "—" : n.ToString("N0");
                };
                string locations = String.Join("、", scope.Files.Concat(scope.Folders));
                string summary = scope.Folders.Length > 1 ? Path.GetDirectoryName(scope.Folders[0]) : locations;
                string worldCount = "";
                if (scope.Label == Worlds.Label)
                {
                    summary = "saves";
                    locations = "同名存档有差异时另存，不合并区块。";
                    if (!rollback && !(plan != null ? plan.IncludeWorlds : Get<CheckBox>("IncludeWorlds").IsChecked == true))
                    {
                        worldCount = "本次不迁移";
                        locations = "已排除单人世界及对应的地图和路标，多人地图仍会比对。";
                    }
                    else if (plan != null)
                    {
                        var worlds = Worlds.Groups(files).Select(x => x.Key).ToArray();
                        worldCount = worlds.Length + " 个世界" +
                            (plan.RenamedWorlds.Count > 0 ? " · " + plan.RenamedWorlds.Count + " 个另存" : "");
                        locations = worlds.Length == 0 ? "没有单人世界" : String.Join("\n", worlds);
                    }
                }
                if (scope.Label == WorldMaps.Label && plan != null) locations += MapWarning(plan);
                if (scope.Label == PackSettings.Label)
                {
                    summary = "config";
                    locations = rollback ? "还原被合并的配置文件" :
                        plan == null ? "点击顶部齿轮，在设置中指定原包或更改下载选项。" :
                        (plan.SettingsSources ?? plan.SettingsStatus);
                }
                return new {
                    Title = scope.Label, Icon = Icons[i], WorldCount = worldCount,
                    RowBackground = uncheckedSettings ? "#FFF8EF" : "Transparent",
                    Corners = new CornerRadius(0, 0, uncheckedSettings ? 11 : 0, uncheckedSettings ? 11 : 0),
                    WarningVisibility = uncheckedSettings ? Visibility.Visible : Visibility.Collapsed,
                    Warning = uncheckedSettings ? "已跳过，" + (plan.SettingsWarning ?? "原包不可用") : "",
                    Badge = files != null && files.Any(f => f.Action == "Replace") ? "#FFF0D8" : "Transparent",
                    Locations = locations, Summary = summary,
                    Divider = new Thickness(0, 0, 0, i == Scope.All.Length - 1 ? 0 : 1),
                    Add = count("Add"), Replace = count("Replace"), Same = count("Unchanged"), Skip = count("Skip")
                };
            }).ToList();
        }

        void ShowDetails(bool replacements = false)
        {
            if (preview == null) return;
            var dialog = new Window {
                Title = rollback ? "回滚文件明细" : "迁移文件明细", Owner = View,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = Math.Min(850, View.ActualWidth - 25), Height = Math.Min(560, View.ActualHeight - 25),
                MinWidth = 560, MinHeight = 320, FontFamily = View.FontFamily, FontSize = 14, Icon = View.Icon,
                Content = FileList(replacements), ShowInTaskbar = false, UseLayoutRounding = true
            };
            dialog.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) dialog.Close(); };
            dialog.ShowDialog();
        }

        internal FrameworkElement FileList(bool replacements = false)
        {
            var pane = (FrameworkElement)((DataTemplate)View.Resources["FilesPane"]).LoadContent();
            var list = (DataGrid)pane.FindName("Files");
            var search = (TextBox)pane.FindName("Search");
            var only = (CheckBox)pane.FindName("ChangesOnly");
            var replaced = (CheckBox)pane.FindName("ReplacementsOnly");
            replaced.Content = rollback ? "只看还原项" : "只看覆盖项";
            replaced.IsChecked = replacements;
            var total = (TextBlock)pane.FindName("FileCount");
            var files = preview.Files.OrderBy(x => x.Writes ? 0 : x.Action == "Skip" ? 1 : 2).Select(x => new {
                Action = x.Action == "Add" ? (rollback ? "撤销新增" : "新增") :
                         x.Action == "Replace" ? (rollback ? "还原" : x.Category == PackSettings.Label ? "合并并备份" : "覆盖并备份") :
                         x.Action == "Skip" ? "跳过" : (rollback ? "无需还原" : "不变"),
                Path = x.Path, Changed = x.Writes, Replaced = x.Action == "Replace", Note = x.Note ?? ""
            }).ToList();
            Action filter = () => {
                string term = search.Text.Trim();
                string normalized = term.Replace('/', '\\');
                bool changes = only.IsChecked == true;
                bool replace = replaced.IsChecked == true;
                var shown = files.Where(x => (!changes || x.Changed) && (!replace || x.Replaced) &&
                    (x.Path.IndexOf(normalized, StringComparison.OrdinalIgnoreCase) >= 0 ||
                     x.Note.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                list.ItemsSource = shown;
                total.Text = shown.Count + " / " + files.Count + " 个文件";
            };
            filter();
            search.TextChanged += (s, e) => filter();
            only.Click += (s, e) => { if (only.IsChecked == true) replaced.IsChecked = false; filter(); };
            replaced.Click += (s, e) => { if (replaced.IsChecked == true) only.IsChecked = false; filter(); };
            return pane;
        }
    }
}
