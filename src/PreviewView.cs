using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GtnhMigrator
{
    internal sealed partial class MainWindow
    {
        bool compact;

        void ConnectPreview()
        {
            Get<Grid>("Shell").SizeChanged += (s, e) => Layout(e.NewSize);
            Button("ShowReplacements").Click += (s, e) => ShowDetails(true);
            Button("CancelPreview").Click += (s, e) => CancelPreview();
            View.PreviewKeyDown += (s, e) => {
                if (e.Key == Key.Escape && previewStop != null) { e.Handled = true; CancelPreview(); }
            };
            Get<CheckBox>("IncludeWorlds").Click += (s, e) => {
                if (busy || rollback) return;
                if (preview != null) Preview();
                else ShowRows(null);
            };
            Get<Border>("SummaryCard").AddHandler(System.Windows.Controls.Button.ClickEvent,
                new RoutedEventHandler((s, e) => {
                    var edit = e.OriginalSource as Button;
                    if (edit == null || busy) return;
                    var field = (string)edit.Tag == "Source" ? source : target;
                    ResetPlan();
                    field.Focus();
                    field.SelectAll();
                }));
            Get<ItemsControl>("Rows").AddHandler(System.Windows.Controls.Button.ClickEvent,
                new RoutedEventHandler((s, e) => {
                    var link = e.OriginalSource as Button;
                    if (busy || link == null || (string)link.Tag != "ChooseOriginal") return;
                    ToggleSettings();
                    Get<TextBox>(String.IsNullOrWhiteSpace(newOriginal) &&
                        !String.IsNullOrWhiteSpace(oldOriginal) ? "NewPath" : "OldPath").Focus();
                }));
        }

        void Layout(Size size)
        {
            bool small = size.Width < 920 || size.Height < 680;
            if (small == compact) return;
            compact = small;
            int header = small ? 64 : 82;
            Get<Grid>("Shell").RowDefinitions[0].Height = new GridLength(header);
            var art = Get<Viewbox>("Landscape");
            art.Width = header * 4.5;
            art.Height = header;
            Canvas.SetLeft(art, -art.Width / 2);
            Canvas.SetTop(art, -art.Height / 2);
            Get<Grid>("Scenery").Margin = small ? new Thickness(249, 0, 309, 0) : new Thickness(305, 0, 328, 0);
            Get<StackPanel>("Brand").Margin = new Thickness(small ? 16 : 27, 0, 0, 0);
            Get<StackPanel>("Navigation").Margin = new Thickness(0, 0, small ? 16 : 25, 0);
            Get<Image>("Logo").Width = Get<Image>("Logo").Height = small ? 40 : 49;
            Label("AppTitle").FontSize = small ? 21 : 24;
            Label("AppSubtitle").FontSize = small ? 12 : 13;
            var body = Get<Grid>("WorkBody");
            body.Margin = small ? new Thickness(16, 10, 16, 10) : new Thickness(24, 18, 24, 16);
            body.RowDefinitions[1].Height = new GridLength(small ? 10 : 16);
            var card = Get<Border>("SummaryCard");
            card.Height = small ? 72 : 120;
            card.Padding = small ? new Thickness(14, 0, 7, 0) : new Thickness(20, 0, 14, 0);
            var arrow = Get<Border>("Direction");
            arrow.Width = arrow.Height = small ? 30 : 40;
            arrow.Margin = small ? new Thickness(10, 0, 17, 0) : new Thickness(22, 0, 28, 0);
            Get<Grid>("PreviewTable").RowDefinitions[0].Height = new GridLength(small ? 36 : 46);
            Get<Grid>("TableHeading").Margin = new Thickness(small ? 15 : 21, 0, 16, 0);
            Get<Border>("WorkFooter").Padding = small ? new Thickness(16, 5, 16, 5) : new Thickness(24, 11, 24, 11);
            Get<ProgressBar>("Progress").Margin = small ? new Thickness(-16, -5, -16, 0) : new Thickness(-24, -11, -24, 0);
            status.FontSize = small ? 14 : 16;
            ShowInstances();
        }

        static string ShortPath(string game)
        {
            string drive = Path.GetPathRoot(game);
            string[] parts = game.Substring(drive.Length).Split('\\');
            int keep = parts.Length > 2 && (Paths.Compare.Equals(parts.Last(), ".minecraft") ||
                Paths.Compare.Equals(parts.Last(), "minecraft")) ? 3 : 2;
            return parts.Length <= keep ? game : drive + @"…\" + String.Join(@"\", parts.Skip(parts.Length - keep));
        }

        object InstanceSummary(GameInstance game, bool from)
        {
            string caption = from ? "来源实例" : "目标实例";
            return new {
                Name = game.Name, Version = "GTNH " + game.Version, FullPath = game.Game,
                ShortPath = ShortPath(game.Game), Caption = caption, EditHint = "更改" + caption,
                Edit = from ? "Source" : "Target", Compact = compact
            };
        }

        void ShowInstances()
        {
            bool show = !rollback && preview != null;
            Get<Border>("InputCard").Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            Get<Border>("SummaryCard").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Get<ContentControl>("FromSummary").Content = show ? InstanceSummary(preview.Source, true) : null;
            Get<ContentControl>("ToSummary").Content = show ? InstanceSummary(preview.Target, false) : null;
            Label("TableTitle").Text = rollback ? "回滚内容" : show ? "迁移预览" : "迁移内容";
        }

        static string MapWarning(Plan plan)
        {
            int skipped = plan.Files.Count(f => f.Category == WorldMaps.Label && f.Action == "Skip");
            return skipped == 0 ? "" : "\n已跳过 " + skipped + " 项单人地图数据，原因见文件明细。";
        }

        void ShowCosts(Plan plan)
        {
            var summary = Label("StorageSummary");
            summary.Visibility = Visibility.Visible;
            summary.Text = (rollback ? "还原暂存 " + Storage.Format(plan.WriteBytes) :
                "写入 " + Storage.Format(plan.WriteBytes) + "   ·   备份 " + Storage.Format(plan.BackupBytes)) +
                "   ·   目标盘可用 " + (plan.AvailableBytes.HasValue ? Storage.Format(plan.AvailableBytes.Value) : "未知");
            summary.ToolTip = summary.Text + "\n预计至少需要 " + Storage.Format(plan.RequiredBytes) +
                "，不含文件系统和备份清单开销。执行前将重新检查空间。";
            if (plan.InsufficientSpace)
            {
                note.Text = "目标盘空间不足，还缺 " + Storage.Format(plan.RequiredBytes - plan.AvailableBytes.Value);
                Get<System.Windows.Shapes.Path>("StatusIcon").Stroke = note.Foreground = Brushes.Firebrick;
            }
            Button("ShowReplacements").Visibility = !rollback && plan.Replaces > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (plan.LibraryStatus != null)
            {
                Label("LibraryStatus").Text = "上次预览 · " + plan.LibraryStatus;
                Label("LibraryStatus").ToolTip = plan.SettingsStatus;
            }
        }
    }
}
