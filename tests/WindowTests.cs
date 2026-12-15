using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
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
            Render(view, "home", 1004, 766);
            Check(!primary.IsEnabled && ((ItemsControl)view.FindName("Rows")).Items.Count == 8, "embedded UI and all categories load");
            CheckPaths(view, "startup");
            var pane = ui.OriginalPane();
            var originals = new Window { Content = pane, FontFamily = view.FontFamily, FontSize = 14 };
            Render(originals, "originals", 724, 454);
            Check(pane.FindName("OldZip") != null && pane.FindName("NewFolder") != null, "original archives and directories picker");
            var download = (CheckBox)pane.FindName("DownloadMissing");
            Check(download.IsChecked == true, "download missing configurations enabled by default");
            // Keep the rest of this UI test offline even on a machine without local packs.
            download.IsChecked = false;
            ui.ApplyOriginals(pane);
            Check(((CheckBox)ui.OriginalPane().FindName("DownloadMissing")).IsChecked == false &&
                ((TextBlock)view.FindName("Note")).Text.Contains("仅使用本地"), "offline setting survives reopening the selector");
            source.Text = from.Root;
            target.Text = to.Game;
            Click(view, "Swap");
            Check(source.Text == to.Game && target.Text == from.Root, "source/target swap");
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
            source.Text = from.Game;
            Check(label.Text == "预览迁移", "path edit invalidates preview");
            Click(view, "UndoMode");
            Check(source.Visibility == Visibility.Collapsed && target.Text == to.Game &&
                Grid.GetRow(target) == 0 && label.Text == "选择备份", "rollback reuses the selected target");
            Render(view, "rollback", 1004, 766);
            CheckPaths(view, "rollback");
            Click(view, "MoveMode");
            Check(source.Visibility == Visibility.Visible && Grid.GetRow(target) == 2 && label.Text == "预览迁移", "return to migration mode");
        }
    }
}
