using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GtnhMigrator
{
    internal static partial class Tests
    {
        static void Render(Window view, string fileName, int width, int height)
        {
            var body = (FrameworkElement)view.Content;
            body.Measure(new Size(width, height));
            body.Arrange(new Rect(0, 0, width, height));
            body.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => {}));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            var output = new DrawingVisual();
            using (var dc = output.RenderOpen()) dc.DrawRectangle(view.Background, null, new Rect(0, 0, width, height));
            bitmap.Render(output);
            bitmap.Render(body);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(Path.Combine("build", fileName + ".png"))) png.Save(stream);
        }

        static void Click(Window view, string button)
        {
            var control = (Button)view.FindName(button);
            if (!control.IsEnabled) throw new Exception("Disabled button: " + button);
            control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        // KeyEventArgs needs a source even when rendering without a desktop window.
        sealed class TestSource : PresentationSource
        {
            public override Visual RootVisual { get; set; }
            public override bool IsDisposed { get { return false; } }
            protected override CompositionTarget GetCompositionTargetCore() { return null; }
        }

        static void CheckToast(Window view, FrameworkElement action, string stage)
        {
            var toast = (Border)view.FindName("Toast");
            var body = (FrameworkElement)view.Content;
            var position = toast.TranslatePoint(new Point(), body);
            double bottom = body.ActualHeight - position.Y - toast.ActualHeight;
            Check(toast.Visibility == Visibility.Visible && toast.ActualHeight > 0 &&
                position.X >= 0 && position.X < body.ActualWidth / 8 && bottom >= 0 && bottom < body.ActualHeight / 4 &&
                toast.TranslatePoint(new Point(toast.ActualWidth, 0), action).X <= 0 &&
                !String.IsNullOrWhiteSpace(((TextBlock)view.FindName("ToastTitle")).Text) &&
                !String.IsNullOrWhiteSpace(((TextBlock)view.FindName("ToastNote")).Text),
                "bottom-left hint stays clear of the main action during " + stage);
        }

        static void CheckPage(Window view, string active)
        {
            bool settings = active == "SettingsMode";
            var work = settings ? Visibility.Collapsed : Visibility.Visible;
            var modes = ((Panel)view.FindName("Modes")).Children.OfType<Button>();
            Check((string)((Button)view.FindName("SettingsMode")).Tag == (settings ? "Active" : "Inactive") &&
                modes.All(b => (string)b.Tag == (b.Name == active ? "Active" : "Inactive")) &&
                ((FrameworkElement)view.FindName("WorkPage")).Visibility == work &&
                ((FrameworkElement)view.FindName("WorkFooter")).Visibility == work &&
                ((FrameworkElement)view.FindName("SettingsPage")).Visibility == (settings ? Visibility.Visible : Visibility.Collapsed),
                "navigation, page and footer agree in " + active);
        }

        static TextBlock RowText(Window view, int index, string name)
        {
            var rows = (ItemsControl)view.FindName("Rows");
            var item = (ContentPresenter)rows.ItemContainerGenerator.ContainerFromIndex(index);
            return (TextBlock)rows.ItemTemplate.FindName(name, item);
        }

        static void CheckPaths(Window view, string stage)
        {
            var map = RowText(view, 2, "Location");
            var world = RowText(view, 6, "Location");
            var settings = RowText(view, 7, "Location");
            var body = (FrameworkElement)view.Content;
            double left = map.TranslatePoint(new Point(), body).X;
            Check(map.Text == "journeymap" && world.Text == "saves" && settings.Text == "config" &&
                Math.Abs(settings.TranslatePoint(new Point(), body).X - left) < 1 &&
                Math.Abs(world.TranslatePoint(new Point(), body).X - left) < 1,
                "only left-aligned paths in the location column during " + stage);
        }

        static partial void TestWindow(GameInstance from, GameInstance to)
        {
            new Application();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var ui = new MainWindow();
            var view = ui.View;
            var source = (TextBox)view.FindName("Source");
            var target = (TextBox)view.FindName("Target");
            var primary = (Button)view.FindName("Primary");
            var label = (TextBlock)view.FindName("PrimaryText");
            var toast = (Border)view.FindName("Toast");
            var toastNote = (TextBlock)view.FindName("ToastNote");
            var workStatus = (FrameworkElement)view.FindName("WorkStatus");
            var status = (TextBlock)view.FindName("Status");
            var note = (TextBlock)view.FindName("Note");
            Render(view, "home", 1004, 766);
            Check(!primary.IsEnabled && ((ItemsControl)view.FindName("Rows")).Items.Count == 8, "embedded UI and all categories load");
            CheckPaths(view, "startup");
            CheckToast(view, primary, "startup");
            Check(workStatus.Visibility == Visibility.Collapsed, "startup hint is not duplicated in the footer");
            string migrationHint = toastNote.Text;
            Click(view, "DismissToast");
            Check(toast.Visibility == Visibility.Collapsed, "the hint can be dismissed immediately");
            var group = (Border)view.FindName("ModeGroup");
            var gear = (Button)view.FindName("SettingsMode");
            var modes = ((Panel)group.Child).Children.OfType<Button>();
            Check(modes.Select(b => b.Name).SequenceEqual(new[] { "MoveMode", "UndoMode" }) &&
                gear.Parent == group.Parent && gear.TranslatePoint(new Point(gear.ActualWidth, 0), group).X <= -10 &&
                Math.Abs(gear.ActualHeight - group.ActualHeight) < 1,
                "standalone gear sits left of the two-mode switch with a visible gap");
            CheckPage(view, "MoveMode");
            Click(view, "SettingsMode");
            CheckPage(view, "SettingsMode");
            Check(new[] { "SettingsFooter", "SettingsBack", "BackText" }.All(name => view.FindName(name) == null),
                "settings has no second footer or redundant back button");
            var download = (CheckBox)view.FindName("DownloadMissing");
            Render(view, "settings", 1004, 766);
            CheckToast(view, download, "first settings visit");
            Check(toastNote.Text != migrationHint, "settings shows its own hint");
            Render(view, "settings-narrow", 799, 540);
            CheckToast(view, download, "narrow settings");
            Check(gear.TranslatePoint(new Point(gear.ActualWidth, 0), group).X <= -10,
                "independent gear stays clear of the switch on a narrow window");
            Check(new[] { "OldZip", "OldFolder", "NewZip", "NewFolder" }.All(name => view.FindName(name) is Button),
                "both original archives and directories can be selected on the settings page");
            var oldPath = (TextBox)view.FindName("OldPath");
            var newPath = (TextBox)view.FindName("NewPath");
            var page = (ScrollViewer)view.FindName("SettingsPage");
            Check(page.ScrollableHeight < 1 && download.ActualHeight > 0 &&
                download.TranslatePoint(new Point(0, download.ActualHeight), page).Y <= page.ActualHeight,
                "download toggle fits the narrow settings viewport without scrolling");
            Check(download.IsChecked == true, "download missing configurations enabled by default");
            Click(view, "DismissToast");
            Render(view, "settings-clean", 1004, 766);
            view.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, new TestSource(), 0, Key.Escape) {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            });
            CheckPage(view, "MoveMode");
            Check(toast.Visibility == Visibility.Collapsed, "Escape returns without repeating the migration hint");
            Click(view, "SettingsMode");
            Check(toast.Visibility == Visibility.Collapsed, "reopening settings keeps the first-visit hint dismissed");
            // Keep the rest of this UI test offline even on a machine without local packs.
            download.IsChecked = false;
            Check(toast.Visibility == Visibility.Visible, "changing the download switch shows feedback");
            oldPath.Text = "old.zip";
            newPath.Text = "new.zip";
            Click(view, "SettingsMode");
            CheckPage(view, "MoveMode");
            source.Text = from.Root;
            target.Text = to.Game;
            Click(view, "Swap");
            Check(source.Text == to.Game && target.Text == from.Root, "source/target swap");
            Click(view, "SettingsMode");
            Check(oldPath.Text == "new.zip" && newPath.Text == "old.zip", "swap also exchanges original configuration paths");
            Click(view, "Auto");
            Check(oldPath.Text == "" && newPath.Text == "" && download.IsChecked == false && toast.Visibility == Visibility.Visible,
                "automatic lookup clears both paths, keeps downloads disabled and shows feedback");
            Click(view, "MoveMode");
            CheckPage(view, "MoveMode");
            Check(toast.Visibility == Visibility.Visible && toastNote.Text.Contains("仅使用本地") &&
                workStatus.Visibility == Visibility.Collapsed, "offline setting takes effect without a persistent footer hint");
            Click(view, "Swap");
            Click(view, "Primary");
            var timer = Stopwatch.StartNew();
            while (!primary.IsEnabled && timer.ElapsedMilliseconds < 8000)
            {
                Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => {}));
                Thread.Sleep(10);
            }
            Check(primary.IsEnabled && label.Text == "开始迁移", "preview button performs read-only comparison and unlocks confirmation");
            Render(view, "preview", 1004, 766);
            string previewTitle = status.Text, previewNote = note.Text;
            Check(workStatus.Visibility == Visibility.Visible && toast.Visibility == Visibility.Collapsed &&
                previewTitle.Length > 0 && previewNote.Length > 0, "preview results replace transient hints");
            CheckPaths(view, "preview");
            Check(RowText(view, 6, "WorldCount").Text == "1 个世界", "world count displayed beside the category");
            Render(view, "narrow", 799, 540);
            CheckPaths(view, "narrow preview");
            var files = ui.FileList();
            var list = (DataGrid)files.FindName("Files");
            var search = (TextBox)files.FindName("Search");
            var details = new Window { Content = files, FontFamily = view.FontFamily, FontSize = 14 };
            Render(details, "files", 834, 521);
            search.Text = "JourneyMap/data";
            Check(list.Items.Count == 2 && label.Text == "开始迁移", "file search matches paths without changing the plan");
            search.Text = "";
            var changed = (CheckBox)files.FindName("ChangesOnly");
            changed.IsChecked = true;
            changed.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(list.Items.Count == 11, "hide unchanged data in details");
            Click(view, "SettingsMode");
            download.IsChecked = true;
            download.IsChecked = false;
            Click(view, "SettingsMode");
            CheckPage(view, "MoveMode");
            Check(label.Text == "开始迁移" && workStatus.Visibility == Visibility.Visible &&
                toast.Visibility == Visibility.Collapsed && status.Text == previewTitle && note.Text == previewNote,
                "unchanged settings preserve the migration preview and its full result");
            source.Text = from.Game;
            Check(label.Text == "预览迁移" && workStatus.Visibility == Visibility.Collapsed, "path edit clears the old preview result");
            ui.ShowPreview(Migration.Preview(from, to, Quiet, downloadMissing: false));
            Click(view, "SettingsMode");
            oldPath.Text = "old.zip";
            Click(view, "MoveMode");
            Check(label.Text == "预览迁移", "editing an original configuration path invalidates the migration preview");
            ui.ShowPreview(Migration.Preview(from, to, Quiet, downloadMissing: false));
            Click(view, "SettingsMode");
            download.IsChecked = true;
            Click(view, "SettingsMode");
            Check(label.Text == "预览迁移", "changing download policy invalidates the migration preview");
            Click(view, "SettingsMode");
            Click(view, "UndoMode");
            CheckPage(view, "UndoMode");
            Check(source.Visibility == Visibility.Collapsed && target.Text == to.Game &&
                Grid.GetRow(target) == 0 && label.Text == "选择备份", "rollback reuses the selected target");
            Render(view, "rollback", 1004, 766);
            CheckPaths(view, "rollback");
            CheckToast(view, primary, "rollback");
            Check(toastNote.Text != migrationHint && workStatus.Visibility == Visibility.Collapsed, "rollback has a separate hint");
            var undo = new Plan { Target = to, BackupId = "20260101-120000-00000000" };
            undo.Files.Add(new Change { Category = Scope.All[0].Label, Path = "options.txt", Action = "Replace" });
            ui.ShowPreview(undo);
            string rollbackTitle = status.Text;
            Click(view, "SettingsMode");
            Click(view, "Auto");
            Click(view, "SettingsMode");
            CheckPage(view, "UndoMode");
            Check(oldPath.Text == "" && label.Text == "开始回滚" && workStatus.Visibility == Visibility.Visible &&
                toast.Visibility == Visibility.Collapsed && status.Text == rollbackTitle, "settings edits preserve the rollback preview");
            Click(view, "MoveMode");
            Check(source.Visibility == Visibility.Visible && Grid.GetRow(target) == 2 && label.Text == "预览迁移", "return to migration mode");
        }
    }
}
