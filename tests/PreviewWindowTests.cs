using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace GtnhMigrator
{
    internal static partial class Tests
    {
        static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T) yield return (T)child;
                foreach (var match in Descendants<T>(child)) yield return match;
            }
        }

        static void WaitForPreview(Window view)
        {
            var progress = (ProgressBar)view.FindName("Progress");
            var timer = Stopwatch.StartNew();
            while (progress.Visibility == Visibility.Visible && timer.ElapsedMilliseconds < 12000)
            {
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
                Thread.Sleep(5);
            }
            if (progress.Visibility == Visibility.Visible) throw new Exception("Preview did not complete");
        }

        // A populated example independent of local originals, real saves, drive sizes and the network.
        static Plan ExamplePreview(bool withSettings)
        {
            var plan = new Plan {
                Source = Make(@"样例\instances\齿轮镇生存", "2.9.0", true, false),
                Target = Make(@"样例\instances\齿轮镇升级测试", "2.9.1", true, false),
                WriteBytes = 1589137900, BackupBytes = 7899, AvailableBytes = 122322488900
            };
            plan.RenamedWorlds.Add(@"saves\齿轮镇 → saves\齿轮镇 (迁移)");
            Action<int, string, int, string> fill = (index, action, count, prefix) => {
                for (int i = 0; i < count; i++)
                    plan.Files.Add(new Change { Category = Scope.All[index].Label, Action = action, Path = prefix + i + ".dat" });
            };
            foreach (string file in Scope.All[0].Files)
                plan.Files.Add(new Change { Category = Scope.All[0].Label, Action = "Replace", Path = file });
            plan.Files.Add(new Change { Category = Scope.All[1].Label, Action = "Unchanged", Path = "servers.dat" });
            fill(2, "Add", 1248, @"journeymap\data\mp\服务器\");
            fill(2, "Unchanged", 361, @"journeymap\data\mp\测试\");
            fill(3, "Add", 12, @"visualprospecting\");
            fill(5, "Add", 3, @"saves\NEI\global\新增");
            fill(5, "Unchanged", 2, @"saves\NEI\global\原有");
            fill(6, "Add", 862, @"saves\齿轮镇 (迁移)\");
            fill(6, "Unchanged", 56, @"saves\测试世界\");
            if (withSettings)
            {
                plan.LibraryStatus = "已使用缓存";
                plan.SettingsStatus = "已比对原版，合并 2 个，跳过 0 个";
                plan.SettingsSources = "配置库 · GTNH " + plan.Source.Version + " → " + plan.Target.Version +
                    "\n" + plan.SettingsStatus;
                for (int i = 0; i < 38; i++)
                    plan.Files.Add(new Change { Category = PackSettings.Label, Path = @"config\sample" + i + ".cfg",
                        Action = i < 2 ? "Replace" : "Unchanged" });
                plan.WriteBytes += 8192;
                plan.BackupBytes += 8192;
            }
            else
            {
                plan.SettingsWarning = "配置库暂不可用";
                plan.SettingsStatus = "已跳过整合包设置 · " + plan.SettingsWarning;
                plan.LibraryStatus = "未能读取配置库索引";
            }
            return plan;
        }

        static void CheckPreviewLayout(Window view, string stage)
        {
            var page = (ScrollViewer)view.FindName("WorkPage");
            var card = (Border)view.FindName("SummaryCard");
            var reason = RowText(view, 7, "SkipReason");
            var storage = (TextBlock)view.FindName("StorageSummary");
            var body = (FrameworkElement)view.Content;
            var primary = (Button)view.FindName("Primary");
            Check(storage.TranslatePoint(new Point(0, storage.ActualHeight), body).Y <= body.ActualHeight &&
                primary.TranslatePoint(new Point(0, primary.ActualHeight), body).Y <= body.ActualHeight &&
                storage.ActualHeight > 0, "footer actions and space line inside window at " + stage);
            Check(card.Visibility == Visibility.Visible && ((Border)view.FindName("InputCard")).Visibility == Visibility.Collapsed &&
                page.ScrollableHeight < 1 && reason.ActualHeight > 0 &&
                reason.TranslatePoint(new Point(0, reason.ActualHeight), page).Y <= page.ActualHeight,
                "summary, all eight rows and library status fit " + stage);
            Check(Descendants<Button>(card).Count(b => b.ActualHeight > 0) == 2 &&
                Descendants<TextBlock>(card).Any(t => t.Text == "齿轮镇升级测试" && t.ActualWidth >= 100) &&
                Descendants<TextBlock>(card).Any(t => t.Text == "GTNH 2.9.0") &&
                Descendants<TextBlock>(card).Any(t => t.Text.Contains(@"…\instances\齿轮镇生存") &&
                    ((string)t.ToolTip).EndsWith(@"齿轮镇生存\.minecraft")), "named editable instances with path tooltips in " + stage);
            Check(reason.Text == "已跳过，配置库暂不可用" && reason.ActualWidth > 120 &&
                reason.TranslatePoint(new Point(reason.ActualWidth, 0), page).X <= page.ActualWidth &&
                RowText(view, 0, "ReplaceCount").Text == "2" && RowText(view, 1, "ReplaceCount").Text == "—" &&
                RowText(view, 6, "WorldCount").Text.Contains("1 个另存"), "library skip reason, replacements and renamed world in " + stage);
            Check(storage.Text.Contains("写入 1.48 GiB") && storage.Text.Contains("备份 7.71 KiB") &&
                storage.Text.Contains("目标盘可用") && storage.ActualWidth > 315 &&
                storage.TranslatePoint(new Point(storage.ActualWidth, 0), (Button)view.FindName("Recheck")).X <= 0,
                "write, backup and free bytes clear of actions in " + stage);
        }

        static void TestPreviewWindow(MainWindow ui, GameInstance from, GameInstance to)
        {
            var view = ui.View;
            var source = (TextBox)view.FindName("Source");
            var target = (TextBox)view.FindName("Target");
            var primary = (Button)view.FindName("Primary");
            var label = (TextBlock)view.FindName("PrimaryText");
            var selection = (CheckBox)view.FindName("IncludeWorlds");
            var stop = (Button)view.FindName("CancelPreview");
            var sample = ExamplePreview(true);
            source.Text = sample.Source.Game;
            target.Text = sample.Target.Game;
            ui.ShowPreview(sample);
            Render(view, "review-cached", 1004, 766);
            Check(RowText(view, 7, "Location").Text == "config" && RowText(view, 7, "ReplaceCount").Text == "2" &&
                RowText(view, 7, "SkipReason").Text == "" && sample.Replaces == 4 &&
                ((TextBlock)view.FindName("LibraryStatus")).Text == "上次预览 · 已使用缓存",
                "a cached comparison shows config counts and includes merges in the replacement total");
            sample = ExamplePreview(false);
            ui.ShowPreview(sample);
            Render(view, "review-preview", 1004, 766);
            CheckPreviewLayout(view, "standard preview");
            Render(view, "review-narrow", 799, 540);
            CheckPreviewLayout(view, "narrow preview");
            Render(view, "review-minimum", 799, 506);
            CheckPreviewLayout(view, "minimum preview");
            Check(primary.IsEnabled && selection.IsChecked == true && stop.Visibility == Visibility.Collapsed &&
                ((Button)view.FindName("ShowReplacements")).Visibility == Visibility.Visible,
                "worlds on by default, replacement link offered and cancel hidden after preview");
            var only = ui.FileList(true);
            var list = (DataGrid)only.FindName("Files");
            var filter = (CheckBox)only.FindName("ReplacementsOnly");
            Check(filter.IsChecked == true && list.Items.Count == 2, "replacement shortcut preselects only the two overwritten files");
            filter.IsChecked = false;
            filter.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(list.Items.Count == sample.Files.Count && sample.Count == 2127 && primary.IsEnabled,
                "clearing a display filter never changes selection or plan");
            var rows = (ItemsControl)view.FindName("Rows");
            var item = (ContentPresenter)rows.ItemContainerGenerator.ContainerFromIndex(7);
            Check(!Descendants<Button>(item).Any(), "a missing configuration never prompts manual import from preview");
            Click(view, "SettingsMode");
            CheckPage(view, "SettingsMode");
            Check(((TextBlock)view.FindName("AppVersion")).Text.EndsWith(typeof(MainWindow).Assembly.GetName().Version.ToString(3)) &&
                ((TextBlock)view.FindName("LibraryStatus")).Text == "上次预览 · " + sample.LibraryStatus,
                "settings gives executable version and the actual latest library result");
            ((CheckBox)view.FindName("DownloadMissing")).IsChecked = false;
            Click(view, "MoveMode");
            sample.AvailableBytes = 1024;
            sample.LibraryStatus = "未收录 2.10.0";
            ui.ShowPreview(sample);
            Render(view, "space", 799, 540);
            Check(!primary.IsEnabled && ((Button)view.FindName("Recheck")).IsEnabled &&
                ((TextBlock)view.FindName("Note")).Text.Contains("空间不足") &&
                ((TextBlock)view.FindName("LibraryStatus")).Text.Contains(sample.LibraryStatus), "shortfall blocks writes, recheck and last index result available");
            var edit = Descendants<Button>((ContentControl)view.FindName("ToSummary")).Single();
            edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(target.SelectedText == sample.Target.Game && label.Text == "预览迁移" &&
                ((Border)view.FindName("SummaryCard")).Visibility == Visibility.Collapsed, "edit target keeps selected path and invalidates plan");
            source.Text = from.Game;
            target.Text = to.Game;
            Click(view, "Primary");
            Check(stop.Visibility == Visibility.Visible && !primary.IsEnabled && !selection.IsEnabled, "only the preview offers cancellation");
            Click(view, "CancelPreview");
            WaitForPreview(view);
            Check(label.Text == "预览迁移" && primary.IsEnabled && stop.Visibility == Visibility.Collapsed &&
                ((TextBlock)view.FindName("ToastMessage")).Text == "已取消预览", "button cancellation discards stale results");
            Click(view, "Primary");
            view.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, new TestSource(), 0, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            WaitForPreview(view);
            Check(label.Text == "预览迁移" && primary.IsEnabled && ((Border)view.FindName("SummaryCard")).Visibility == Visibility.Collapsed,
                "Escape cancels comparison and releases controls");
            Click(view, "Primary");
            WaitForPreview(view);
            selection.IsChecked = false;
            selection.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            WaitForPreview(view);
            Render(view, "no-worlds", 799, 540);
            Check(label.Text == "开始迁移" && selection.IsEnabled && RowText(view, 6, "WorldCount").Text == "本次不迁移" &&
                ((DataGrid)ui.FileList().FindName("Files")).Items.Count == 10, "changing world selection reruns preview without world files");
            Click(view, "UndoMode");
            Check(selection.Visibility == Visibility.Collapsed, "a rollback cannot be restricted by migration options");
        }
    }
}
