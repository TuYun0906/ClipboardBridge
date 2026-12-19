using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;

internal static class WindowsAppCheck
{
    [STAThread]
    private static void Main(string[] args)
    {
        try { Check(args[0]); }
        catch (Exception error) { Console.Error.WriteLine(error.Message + " " + error.StackTrace); Environment.ExitCode = 1; }
    }

    private static void CheckManualOnly(Program program)
    {
        program.CaptureAutomatic("private-auto").GetAwaiter().GetResult();
        if (program.History.Search("private-auto").Any() ||
            program.History.Replay().Any(f => f.Kind == Wire.HistoryText &&
                System.Text.Encoding.UTF8.GetString(f.Data) == "private-auto"))
            throw new Exception("Disabled automatic capture leaked text into shared history");
        Console.WriteLine("PASS: disabled automatic capture does not store or replay the clipboard");
    }

    private static void CheckClipboardFormats(string path)
    {
        string imagePath = Path.Combine(path, "copied.png");
        byte[] pixel = { 37, 82, 210, 255 };
        byte[] png = WindowsClipboard.ToFrame(System.Windows.Media.Imaging.BitmapSource.Create(
            1, 1, 96, 96, PixelFormats.Bgra32, null, pixel, 4)).Data;
        File.WriteAllBytes(imagePath, png);
        string secondImagePath = Path.Combine(path, "second.png");
        File.WriteAllBytes(secondImagePath, png);
        string textPath = Path.Combine(path, "ignored.txt");
        File.WriteAllText(textPath, "ignore");
        var drop = new DataObject(DataFormats.FileDrop, new[] { imagePath, textPath, secondImagePath });
        var captures = new System.Collections.Generic.List<object>();
        WindowsClipboard.ReadContent(drop, captures.Add);
        if (!captures.OfType<FileInfo>().Select(file => file.FullName).SequenceEqual(new[] { imagePath, secondImagePath })
                || captures.Count != 2)
            throw new Exception("FileDrop did not select both image files in order");
        foreach (object capture in captures) CheckPixel(WindowsClipboard.ToFrame(capture).Data, pixel);

        var legacy = System.Windows.Media.Imaging.BitmapSource.Create(
            1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 37, 82, 210, 0 }, 4);
        var mixed = new DataObject(DataFormats.Bitmap, legacy);
        mixed.SetData("PNG", new MemoryStream(png, false), false);
        captures.Clear();
        WindowsClipboard.ReadContent(mixed, captures.Add);
        CheckPixel(WindowsClipboard.ToFrame(captures.Single()).Data, pixel);

        captures.Clear();
        WindowsClipboard.ReadContent(new DataObject(DataFormats.Bitmap, legacy), captures.Add);
        CheckPixel(WindowsClipboard.ToFrame(captures.Single()).Data, pixel);
        captures.Clear();
        var internalImage = WindowsClipboard.ToClipboardData(new Frame(Wire.Image, new byte[Wire.IdSize], png));
        WindowsClipboard.ReadContent(internalImage, captures.Add);
        if (captures.Count != 0) throw new Exception("Received image was captured again");
        Console.WriteLine("PASS: clipboard image files, PNG preference and legacy bitmap alpha");
    }

    private static void CheckClipboardText()
    {
        const string text = "繁體中文，简体中文\r\n𠮷🙂";
        const string converted = "羉砰いゅ";
        var clipboard = new DataObject(DataFormats.Text, converted);
        if ((string)clipboard.GetData(DataFormats.UnicodeText) != converted)
            throw new Exception("Test fixture does not expose the lossy WPF text conversion");

        var captured = new System.Collections.Generic.List<object>();
        WindowsClipboard.ReadContent(clipboard, captured.Add, () => text);
        if (!Object.Equals(captured.Single(), text))
            throw new Exception("Legacy clipboard text was corrupted before sending");

        captured.Clear();
        clipboard.SetText(text, TextDataFormat.UnicodeText);
        WindowsClipboard.ReadContent(clipboard, captured.Add, () =>
            { throw new Exception("Explicit Unicode must take precedence over legacy text"); });
        Frame frame = WindowsClipboard.ToFrame(captured.Single());
        if (!frame.Data.SequenceEqual(System.Text.Encoding.UTF8.GetBytes(text)) ||
                WindowsClipboard.ToClipboardData(frame).GetText(TextDataFormat.UnicodeText) != text)
            throw new Exception("Unicode clipboard text did not survive the UTF-8 round trip");
        Console.WriteLine("PASS: locale-aware legacy clipboard fallback and Unicode round trip");
    }

    private static void CheckPixel(byte[] image, byte[] expected)
    {
        var decoded = new System.Windows.Media.Imaging.FormatConvertedBitmap(
            WindowsClipboard.DecodePreview(image, 8), PixelFormats.Bgra32, null, 0);
        byte[] actual = new byte[4];
        decoded.CopyPixels(actual, 4, 0);
        if (!actual.SequenceEqual(expected)) throw new Exception("Copied image pixels were lost");
    }

    private static void CheckCompressionRatio(Frame frame, int originalBytes)
    {
        long hundredths = (10000L * frame.Data.Length + originalBytes / 2) / originalBytes;
        string expected = "已压缩至原" + (hundredths / 100m).ToString("0.##",
            System.Globalization.CultureInfo.InvariantCulture) + "%";
        if (Wire.CompressionLabel(frame.Id, frame.Data.Length) != expected)
            throw new Exception("Compression label does not match actual input and output bytes");
    }

    private static void Check(string path)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // Match the WPF message loop when raising async click handlers from this standalone test.
        System.Threading.SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(app.Dispatcher));
        CheckClipboardText();
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "settings.txt"), "0111");
        var history = new ClipHistory(Path.Combine(path, "history"));
        string longText = new string('长', 240) + "\n第二行";
        history.Apply(WindowsClipboard.ToFrame(longText), true);
        history.Apply(WindowsClipboard.ToFrame("短文字"), true);
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(320, 160, 96, 96,
            PixelFormats.Gray8, null, new byte[320 * 160], 320);
        history.Apply(WindowsClipboard.ToFrame(bitmap), false);
        var pixels = new byte[2400 * 1200 * 3];
        new Random(43).NextBytes(pixels);
        var noise = System.Windows.Media.Imaging.BitmapSource.Create(2400, 1200, 96, 96,
            PixelFormats.Bgr24, null, pixels, 2400 * 3);
        var original = WindowsClipboard.ToFrame(noise);
        var compressed = WindowsClipboard.ToFrame(noise, true);
        var decoded = WindowsClipboard.DecodePreview(compressed.Data, 4096);
        if (decoded.PixelWidth > 1600 || decoded.PixelWidth <= decoded.PixelHeight ||
            compressed.Data.Length > 384 * 1024)
            throw new Exception("Photo compression did not meet the byte target");
        CheckCompressionRatio(compressed, original.Data.Length);
        // TIFF exercises a file that the app would normally convert to PNG before sending.
        var tiff = new System.Windows.Media.Imaging.TiffBitmapEncoder
            { Compression = System.Windows.Media.Imaging.TiffCompressOption.None };
        tiff.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(noise));
        string photoPath = Path.Combine(path, "photo.tiff");
        using (var output = File.Create(photoPath)) tiff.Save(output);
        var photoFile = new FileInfo(photoPath);
        Frame compressedFile = WindowsClipboard.ToFrame(photoFile, true);
        CheckCompressionRatio(compressedFile, (int)photoFile.Length);
        Console.WriteLine("Sample photo: " + original.Data.Length + " -> " + compressed.Data.Length + " bytes");
        Console.WriteLine("Sample TIFF: " + photoFile.Length + " -> " + compressedFile.Data.Length + " bytes");
        var transparent = System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96,
            PixelFormats.Bgra32, null, new byte[] {0, 0, 0, 0}, 4);
        var alpha = WindowsClipboard.ToFrame(transparent, true);
        if (Wire.CompressionLabel(compressed.Id, compressed.Data.Length) == null ||
            Wire.CompressionLabel(original.Id, original.Data.Length) != null ||
            Wire.CompressionLabel(alpha.Id, alpha.Data.Length) != null)
            throw new Exception("Compression provenance does not match actual output");
        if (alpha.Data[0] != 137) throw new Exception("Compression lost transparency");
        var alphaPixels = new byte[1800 * 900 * 4];
        new Random(61).NextBytes(alphaPixels);
        var transparentPhoto = System.Windows.Media.Imaging.BitmapSource.Create(1800, 900, 96, 96,
            PixelFormats.Bgra32, null, alphaPixels, 1800 * 4);
        Frame alphaOriginal = WindowsClipboard.ToFrame(transparentPhoto);
        Frame alphaCompressed = WindowsClipboard.ToFrame(transparentPhoto, true);
        CheckCompressionRatio(alphaCompressed, alphaOriginal.Data.Length);
        var rgba = new System.Windows.Media.Imaging.FormatConvertedBitmap(
            WindowsClipboard.DecodePreview(alphaCompressed.Data, 4096), PixelFormats.Bgra32, null, 0);
        byte[] line = new byte[rgba.PixelWidth * 4];
        rgba.CopyPixels(new Int32Rect(0, 0, rgba.PixelWidth, 1), line, line.Length, 0);
        if (alphaCompressed.Data[0] != 137 || alphaCompressed.Data.Length > 384 * 1024 ||
            !line.Where((value, index) => index % 4 == 3).Any(value => value < 255))
            throw new Exception("Transparent image missed the size target or lost alpha");
        Console.WriteLine("Sample transparent PNG: " + alphaOriginal.Data.Length + " -> " + alphaCompressed.Data.Length + " bytes");
        var gif = new System.Windows.Media.Imaging.GifBitmapEncoder();
        gif.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        gif.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(transparent));
        byte[] gifBytes;
        using (var gifStream = new MemoryStream())
        {
            gif.Save(gifStream);
            gifBytes = gifStream.ToArray();
        }
        var keptGif = WindowsClipboard.ToFrame(gifBytes, true);
        if (!keptGif.Data.SequenceEqual(gifBytes) || Wire.CompressionLabel(keptGif.Id, keptGif.Data.Length) != null)
            throw new Exception("Animated GIF was re-encoded");

        if (!WindowsClipboard.ToFrame(original.Data, false).Data.SequenceEqual(original.Data))
            throw new Exception("The disabled compression switch changed a PNG file");
        var metadata = new System.Windows.Media.Imaging.BitmapMetadata("jpg");
        metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
        var jpeg = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 95 };
        jpeg.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(noise, null, metadata, null));
        using (var jpegStream = new MemoryStream())
        {
            jpeg.Save(jpegStream);
            byte[] jpegBytes = jpegStream.ToArray();
            Frame rotated = WindowsClipboard.ToFrame(jpegBytes, true);
            var upright = WindowsClipboard.DecodePreview(rotated.Data, 4096);
            if (upright.PixelWidth >= upright.PixelHeight)
                throw new Exception("Lossy encoding ignored the source orientation");
            CheckCompressionRatio(rotated, jpegBytes.Length);
        }
        Console.WriteLine("PASS: compression reduces photo bytes and preserves transparency, GIF and EXIF orientation");
        CheckClipboardFormats(path);
        using (var program = new Program(app, path))
        {
            CheckManualOnly(program);
            var window = app.Windows.OfType<MainWindow>().Single();
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = window.Top = -12000;
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.Show();
            WaitUntil(() => Find<ListBox>(window) != null && Find<ListBox>(window).Items.Count == 3);
            window.UpdateLayout();
            var list = Find<ListBox>(window);
            var query = Descendants<TextBox>(window).Single(box =>
                System.Windows.Automation.AutomationProperties.GetName(box) == "搜索历史");
            if (list.ActualHeight < 88 || query.ActualWidth < 110)
                throw new Exception("Minimum window must fit a complete row and a usable search box");
            var scroll = Find<ScrollViewer>(list);
            var viewport = Find<ScrollContentPresenter>(scroll);
            if (scroll.ScrollableWidth > 0.1) throw new Exception("History overflows horizontally");
            foreach (object entry in list.Items)
            {
                list.ScrollIntoView(entry);
                window.UpdateLayout();
                var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(entry);
                if (item == null) throw new Exception("History item was not realized");
                var buttons = Descendants<Button>(item).Where(b => Equals(b.Content, "复制") || Equals(b.Content, "删除")).ToArray();
                if (buttons.Length != 2) throw new Exception("Missing row action");
                foreach (var button in buttons)
                {
                    var rect = button.TransformToAncestor(viewport).TransformBounds(new Rect(new Point(), button.RenderSize));
                    if (rect.Width < 44 || rect.Left < -0.1 || rect.Right > viewport.ActualWidth + 0.1)
                        throw new Exception("History action outside the viewport: " + rect + " / " + viewport.ActualWidth);
                }
            }
            window.Width = 680;
            window.Height = 620;
            window.UpdateLayout();
            Console.WriteLine("PASS: both history actions fit on short and long rows at minimum window size");
            var type = Descendants<Button>(window).Single(button => Equals(button.Content, "全部"));
            type.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => list.Items.Count == 2);
            if (!Equals(type.Content, "文字") || list.Items.Cast<ClipHistory.Entry>().Any(e => e.Kind != Wire.Text))
                throw new Exception("First click did not filter to text");
            type.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => list.Items.Count == 1);
            if (!Equals(type.Content, "图片") || list.Items.Cast<ClipHistory.Entry>().Single().Kind != Wire.Image)
                throw new Exception("Second click did not filter to images");
            type.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => list.Items.Count == 3);
            if (!Equals(type.Content, "全部") || list.Items.Count != 3)
                throw new Exception("Third click did not restore all entries");
            var dates = Descendants<DatePicker>(window).ToArray();
            foreach (var picker in dates)
            {
                picker.ApplyTemplate();
                var calendarButton = picker.Template.FindName("PART_Button", picker) as Button;
                if (calendarButton == null) throw new Exception("Missing date field calendar button");
                calendarButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!picker.IsDropDownOpen) throw new Exception("Calendar button did not open date picker");
                picker.IsDropDownOpen = false;
            }
            Console.WriteLine("PASS: click-to-cycle history types and custom calendar buttons");
            var today = DateTime.Now.Date;
            dates[0].SelectedDate = today;
            dates[1].SelectedDate = today;
            WaitUntil(() => list.Items.Count == 3);
            if (Descendants<TextBlock>(list).Count(label => label.Text.StartsWith(
                        today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture))) != 3)
                throw new Exception("The selected date must show timestamps on all matching history rows");
            dates[0].SelectedDate = null;
            dates[1].SelectedDate = today.AddDays(-1);
            WaitUntil(() => list.Items.Count == 0);
            Descendants<Button>(window).Single(button => Equals(button.Content, "清除日期"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => list.Items.Count == 3);
            if (dates.Any(picker => picker.SelectedDate.HasValue) || list.Items.Count != 3)
                throw new Exception("Clearing dates did not restore history rows");
            Console.WriteLine("PASS: history timestamps, date picker and clear action");
            var textRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(
                list.Items.Cast<ClipHistory.Entry>().Single(entry => entry.Text == longText));
            var textWindow = OpenPreview(app, window, textRow);
            var text = Find<TextBox>(textWindow);
            if (text.Text != longText || text.IsReadOnly) throw new Exception("Editable full text preview missing");
            var previewLayout = (DockPanel)textWindow.Content;
            var save = previewLayout.Children.OfType<Button>().Single();
            if (save.Visibility != Visibility.Collapsed) throw new Exception("Save visible before editing");
            double fontSize = text.FontSize;
            Wheel(textWindow, 120);
            if (text.FontSize <= fontSize) throw new Exception("Text wheel did not zoom");
            text.Text = "编辑后的文字";
            if (save.Visibility != Visibility.Visible) throw new Exception("Save hidden after editing");
            text.Text = longText;
            if (save.Visibility != Visibility.Collapsed) throw new Exception("Save still visible after undo");
            text.Text = "编辑后的文字";
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 40 && textWindow.IsVisible; i++)
            {
                System.Threading.Thread.Sleep(25);
                Pump();
            }
            if (textWindow.IsVisible || program.History.Search("编辑后的文字").Length != 1 ||
                program.History.Search("第二行").Length != 0)
                throw new Exception("Saving the edited preview did not replace its history entry");

            var imageRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(
                list.Items.Cast<ClipHistory.Entry>().Single(entry => entry.Kind == Wire.Image));
            var imageWindow = OpenPreview(app, window, imageRow);
            var image = Find<Image>(imageWindow);
            for (int i = 0; i < 40 && image.Source == null; i++)
            {
                System.Threading.Thread.Sleep(25);
                Pump();
            }
            imageWindow.UpdateLayout();
            double width = image.Width;
            if (image.Source == null || !(width > 0)) throw new Exception("Image preview did not load");
            Wheel(imageWindow, 120);
            if (image.Width <= width) throw new Exception("Image wheel did not zoom");
            Wheel(imageWindow, -120);
            if (Math.Abs(image.Width - width) > 0.1) throw new Exception("Image zoom did not reverse");
            imageWindow.Close();
            Console.WriteLine("PASS: text and image double-click previews, full text and mouse wheel zoom");
            var marked = WindowsClipboard.ToFrame(bitmap);
            Wire.MarkCompressed(marked.Id, 70, 100);
            program.History.Apply(marked, false);
            for (int i = 0; i < 53; i++)
                program.History.Apply(WindowsClipboard.ToFrame("分页检查 " + i), true);
            query.Text = "无匹配";
            query.Text = "分页检查";
            WaitUntil(() => list.Items.Count == 50);
            if (Descendants<ListBoxItem>(list).Count() >= 30) throw new Exception("Off-screen rows were not virtualized");
            var nextPage = Descendants<Button>(window).Single(button => Equals(button.Content, "下一页"));
            var previousPage = Descendants<Button>(window).Single(button => Equals(button.Content, "上一页"));
            if (list.Items.Count != 50 || !nextPage.IsEnabled || previousPage.IsEnabled)
                throw new Exception("History did not start with 50 records");
            query.Text = "检查";
            nextPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int tick = 0; tick < 50; tick++) { Pump(); System.Threading.Thread.Sleep(10); }
            if (previousPage.IsEnabled || list.Items.Count != 50)
                throw new Exception("Old page controls moved the new query off the first page");
            // Scroll far enough to force recycling, then verify the realized text belongs to the new row.
            var last = (ClipHistory.Entry)list.Items[49];
            list.ScrollIntoView(last);
            WaitUntil(() => list.ItemContainerGenerator.ContainerFromItem(last) != null);
            var recycled = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(last);
            if (!Descendants<TextBlock>(recycled).Any(t => t.Text == last.Label))
                throw new Exception("A recycled row still showed stale text");
            nextPage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => list.Items.Count == 3);
            if (list.Items.Count != 3 || nextPage.IsEnabled || !previousPage.IsEnabled)
                throw new Exception("Next page did not contain the remainder");
            query.Text = "图片";
            WaitUntil(() => list.Items.Count == 1 && Descendants<TextBlock>(list).Any(label => label.Text == "已压缩至原70%"));
            if (previousPage.IsEnabled || !Descendants<TextBlock>(list).Any(label => label.Text == "已压缩至原70%"))
                throw new Exception("Image filter did not reset page or display the compression percentage");
            query.Text = "分页检查";
            var changeSize = Descendants<Button>(window).Single(button => Equals(button.Content, "每页 50 条"));
            for (int i = 0; i < 3; i++) changeSize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => list.Items.Count == 25);
            if (list.Items.Count != 25 || File.ReadAllText(Path.Combine(path, "history-page-size.txt")) != "25")
                throw new Exception("Page size is not applied and persisted");
            Console.WriteLine("PASS: default 50, next page, filter reset, saved page size and compression percentage");
            app.Shutdown();
        }
    }

    private static Window OpenPreview(Application app, Window owner, ListBoxItem row)
    {
        row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = Control.MouseDoubleClickEvent });
        return app.Windows.OfType<Window>().Single(window => window.Owner == owner);
    }

    private static void Wheel(Window window, int delta)
    {
        window.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
            { RoutedEvent = Mouse.PreviewMouseWheelEvent });
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            Pump();
            if (condition()) return;
            System.Threading.Thread.Sleep(10);
        } while (timeout.ElapsedMilliseconds < 5000);
        throw new Exception("Timed out while waiting for history UI");
    }

    private static void Pump()
    {
        Dispatcher.CurrentDispatcher.Invoke(new Action(() => { }), DispatcherPriority.Background);
    }

    private static T Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T) return (T)root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var match = Find<T>(VisualTreeHelper.GetChild(root, i));
            if (match != null) return match;
        }
        return null;
    }

    private static System.Collections.Generic.IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T) yield return (T)root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
}
