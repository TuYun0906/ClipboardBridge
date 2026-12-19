using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

internal sealed class MainWindow : Window
{
    private static readonly Brush BackgroundColor = Brush(243, 246, 251);
    private static readonly Brush Ink = Brush(25, 40, 65);
    private static readonly Brush Muted = Brush(87, 103, 128);
    private static readonly Brush Blue = Brush(41, 94, 221);
    private static readonly Brush Tint = Brush(234, 241, 255);
    private static readonly Brush BorderColor = Brush(222, 229, 239);
    private static readonly FontFamily UiFont = new FontFamily("Microsoft YaHei UI, Segoe UI");
    private static readonly ControlTemplate HistoryItemTemplate = CreateHistoryItemTemplate();
    private readonly Program program;
    private TextBlock status;
    private System.Windows.Shapes.Ellipse statusDot;
    private Window settings;
    private readonly System.Threading.Tasks.TaskScheduler thumbnailLoader =
        new System.Threading.Tasks.ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;

    internal MainWindow(Program program)
    {
        this.program = program;
        Title = "跨设备剪贴板";
        FontFamily = UiFont;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Width = Math.Min(660, SystemParameters.WorkArea.Width);
        Height = Math.Min(650, SystemParameters.WorkArea.Height);
        MinWidth = 385;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = program.WindowIcon;
        Content = Panel();
        Closing += (sender, args) =>
        {
            if (program.Exiting || Application.Current.Dispatcher.HasShutdownStarted) return;
            args.Cancel = true;
            program.SetVisible(false);
        };
    }

    internal void RefreshStatus()
    {
        if (status == null) return;
        string connection = program.Status ?? "等待连接";
        status.Text = String.IsNullOrEmpty(program.Feedback) ? connection : program.Feedback;
        status.ToolTip = status.Text == connection ? connection : connection + " · " + status.Text;
        statusDot.Fill = connection.StartsWith("已连接", StringComparison.Ordinal) ? Online : Waiting;
    }

    private Border Panel()
    {
        var body = new Grid { Margin = new Thickness(18) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());

        var header = new DockPanel();
        var links = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var devices = QuietAction("在线设备", ShowDevices);
        var help = QuietAction("如何上手", OpenHelp);
        SetGlyph(devices, DeviceIcon);
        SetGlyph(help, HelpIcon);
        links.Children.Add(devices);
        links.Children.Add(help);
        DockPanel.SetDock(links, Dock.Right);
        header.Children.Add(links);
        var logo = new Image { Source = Icon, Width = 36, Height = 36, Margin = new Thickness(0, 0, 11, 0) };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        header.Children.Add(logo);
        var identity = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = Label("跨设备剪贴板", 20, Ink, true);
        identity.Children.Add(title);
        var state = new DockPanel { Margin = new Thickness(1, 3, 0, 0) };
        statusDot = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0) };
        state.Children.Add(statusDot);
        status = Label("", 12, Muted, false);
        state.Children.Add(status);
        identity.Children.Add(state);
        header.Children.Add(identity);
        body.Children.Add(header);
        RefreshStatus();

        var actions = new Grid { Height = 42, Margin = new Thickness(0, 15, 0, 14) };
        for (int i = 0; i < 3; i++) actions.ColumnDefinitions.Add(new ColumnDefinition());
        var send = Action("发送文字", true, SendText);
        var image = Action("选择图片", false, SendImage);
        var options = Action("设置", false, OpenSettings);
        SetGlyph(send, SendIcon);
        SetGlyph(image, ImageIcon);
        SetGlyph(options, SettingsIcon);
        image.Background = options.Background = Brushes.White;
        image.BorderBrush = options.BorderBrush = BorderColor;
        options.Foreground = Ink;
        AddAction(actions, 0, send);
        AddAction(actions, 1, image);
        AddAction(actions, 2, options);
        Grid.SetRow(actions, 1);
        body.Children.Add(actions);

        var history = new Grid();
        history.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        history.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        history.RowDefinitions.Add(new RowDefinition());
        history.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var historyCard = new Border { CornerRadius = new CornerRadius(16), BorderBrush = BorderColor,
            BorderThickness = new Thickness(1), Padding = new Thickness(13), Background = Brushes.White, Child = history };
        Grid.SetRow(historyCard, 2);
        body.Children.Add(historyCard);
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        byte? kind = null;
        var sync = Action("刷新记录", false, program.RefreshHistory);
        sync.Margin = new Thickness(7, 0, 0, 0);
        SetGlyph(sync, RefreshIcon);
        sync.Width = 99;
        DockPanel.SetDock(sync, Dock.Right);
        searchRow.Children.Add(sync);
        var type = Action("全部", false, () => { });
        type.Width = 70;
        type.Margin = new Thickness(7, 0, 0, 0);
        type.ToolTip = "点击切换全部、文字和图片";
        SetGlyph(type, FilterIcon);
        DockPanel.SetDock(type, Dock.Right);
        searchRow.Children.Add(type);
        var search = new TextBox { Height = 36, Padding = new Thickness(0, 0, 6, 0), FontSize = 13,
            VerticalContentAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0),
            Background = Brushes.Transparent, Foreground = Ink, ToolTip = "搜索剪贴板历史" };
        System.Windows.Automation.AutomationProperties.SetName(search, "搜索历史");
        var field = new DockPanel();
        var magnifier = Glyph(SearchIcon, Muted, 15);
        magnifier.Margin = new Thickness(11, 0, 7, 0);
        field.Children.Add(magnifier);
        var hint = Label("搜索剪贴板历史", 13, Muted, false);
        hint.IsHitTestVisible = false;
        hint.Margin = new Thickness(2, 0, 0, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        var input = new Grid();
        input.Children.Add(hint);
        input.Children.Add(search);
        field.Children.Add(input);
        var searchBox = new Border { Background = BackgroundColor, CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Child = field };
        searchBox.MouseLeftButtonDown += (s, e) => { if (!search.IsKeyboardFocused) search.Focus(); };
        search.IsKeyboardFocusWithinChanged += (s, e) => searchBox.BorderBrush = search.IsKeyboardFocused ? Blue : Brushes.Transparent;
        searchRow.Children.Add(searchBox);
        history.Children.Add(searchRow);
        var dates = new Grid { Margin = new Thickness(0, 0, 0, 9) };
        dates.ColumnDefinitions.Add(new ColumnDefinition());
        dates.ColumnDefinitions.Add(new ColumnDefinition());
        dates.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var from = HistoryDatePicker("开始日期");
        var through = HistoryDatePicker("结束日期");
        AddAction(dates, 0, from);
        AddAction(dates, 1, through);
        var clearDates = QuietAction("清除日期", () =>
        {
            from.SelectedDate = through.SelectedDate = null;
            from.Text = through.Text = "";
        });
        clearDates.Width = 72;
        clearDates.Height = 32;
        AddAction(dates, 2, clearDates);
        Grid.SetRow(dates, 1);
        history.Children.Add(dates);

        var listArea = new Grid();
        var items = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        items.Resources.Add(typeof(ScrollBar), ScrollStyle);
        items.PreviewMouseWheel += ScrollHistory;
        items.Unloaded += (s, e) => StopScrolling();
        System.Windows.Automation.AutomationProperties.SetName(items, "剪贴板历史");
        ScrollViewer.SetHorizontalScrollBarVisibility(items, ScrollBarVisibility.Disabled);
        ScrollViewer.SetCanContentScroll(items, true);
        ScrollViewer.SetPanningMode(items, PanningMode.VerticalOnly);
        VirtualizingPanel.SetIsVirtualizing(items, true);
        VirtualizingPanel.SetVirtualizationMode(items, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(items, ScrollUnit.Pixel);
        VirtualizingPanel.SetCacheLength(items, new VirtualizationCacheLength(0.5));
        var row = new FrameworkElementFactory(typeof(HistoryRow));
        items.ItemTemplate = new DataTemplate { VisualTree = row };
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(TemplateProperty, HistoryItemTemplate));
        itemStyle.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        itemStyle.Setters.Add(new Setter(ToolTipProperty, "双击预览"));
        itemStyle.Setters.Add(new EventSetter(Control.MouseDoubleClickEvent, new MouseButtonEventHandler((sender, args) =>
        {
            if (args.ChangedButton != MouseButton.Left || FromButton(args.OriginalSource as DependencyObject)) return;
            var entry = ((ListBoxItem)sender).Content as ClipHistory.Entry;
            if (entry != null) { args.Handled = true; OpenHistoryPreview(entry); }
        })));
        items.ItemContainerStyle = itemStyle;
        listArea.Children.Add(items);
        var empty = Label("正在读取历史记录…", 14, Muted, false);
        empty.VerticalAlignment = VerticalAlignment.Center;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        listArea.Children.Add(empty);
        Grid.SetRow(listArea, 2);
        history.Children.Add(listArea);

        int page = 0;
        int[] sizes = { 10, 25, 50, 100 };
        var pagination = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var sizeButton = QuietAction("", () => { });
        sizeButton.Width = 90;
        sizeButton.ToolTip = "点击切换每页条数：10、25、50、100";
        pagination.Children.Add(sizeButton);
        var next = Action("下一页", false, () => { });
        next.Width = 62;
        DockPanel.SetDock(next, Dock.Right);
        pagination.Children.Add(next);
        var previous = Action("上一页", false, () => { });
        previous.Width = 62;
        previous.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(previous, Dock.Right);
        pagination.Children.Add(previous);
        var pageLabel = Label("", 12, Muted, false);
        pageLabel.VerticalAlignment = VerticalAlignment.Center;
        pageLabel.HorizontalAlignment = HorizontalAlignment.Center;
        pagination.Children.Add(pageLabel);
        Grid.SetRow(pagination, 3);
        history.Children.Add(pagination);

        var matches = new ClipHistory.Entry[0];
        Action<bool> render = reset =>
        {
            int pageSize = program.HistoryPageSize;
            sizeButton.Content = "每页 " + pageSize + " 条";
            int pageCount = Math.Max(1, (matches.Length + pageSize - 1) / pageSize);
            page = Math.Max(0, Math.Min(page, pageCount - 1));
            pageLabel.Text = (page + 1) + " / " + pageCount;
            previous.IsEnabled = page > 0;
            next.IsEnabled = page + 1 < pageCount;
            var visible = matches.Skip(page * pageSize).Take(pageSize).ToArray();
            if (!visible.SequenceEqual(items.Items.Cast<ClipHistory.Entry>())) items.ItemsSource = visible;
            if (reset)
            {
                StopScrolling();
                if (visible.Length > 0) items.ScrollIntoView(visible[0]);
            }
            empty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = from.SelectedDate > through.SelectedDate ? "结束日期不能早于开始日期" :
                search.Text.Trim().Length == 0 && kind == null && from.SelectedDate == null && through.SelectedDate == null
                    ? "暂无历史记录" : "没有匹配的记录";
        };
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background);
        int revision = 0;
        bool resetScroll = true;
        bool querying = false;
        Action<int, bool> schedule = (delay, reset) =>
        {
            if (reset)
            {
                resetScroll = true;
                previous.IsEnabled = next.IsEnabled = false;
            }
            revision++;
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            if (!reset && timer.IsEnabled) return;
            timer.Stop();
            timer.Interval = TimeSpan.FromMilliseconds(delay);
            timer.Start();
        };
        timer.Tick += async (s, e) =>
        {
            timer.Stop();
            if (querying) return;
            querying = true;
            int request = revision;
            string term = search.Text;
            DateTime? start = from.SelectedDate, end = through.SelectedDate;
            byte? filter = kind;
            try
            {
                await program.History.Ready;
                var results = start > end ? new ClipHistory.Entry[0] :
                    await System.Threading.Tasks.Task.Run(() => program.History.Search(term, start, end, filter));
                if (request != revision || !IsVisible || WindowState == WindowState.Minimized) return;
                matches = results;
                if (resetScroll) page = 0;
                render(resetScroll);
                resetScroll = false;
            }
            catch (IOException) { empty.Text = "无法读取历史记录"; }
            catch (UnauthorizedAccessException) { empty.Text = "无法读取历史记录"; }
            finally
            {
                querying = false;
                if (request != revision && !timer.IsEnabled) schedule(0, false);
            }
        };
        sizeButton.Click += (s, e) =>
        {
            int index = Array.IndexOf(sizes, program.HistoryPageSize);
            program.SetHistoryPageSize(sizes[(index + 1) % sizes.Length]);
            page = 0;
            render(true);
        };
        previous.Click += (s, e) => { page--; render(true); };
        next.Click += (s, e) => { page++; render(true); };
        search.TextChanged += (s, e) =>
        {
            hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            schedule(105, true);
        };
        type.Click += (s, e) =>
        {
            kind = !kind.HasValue ? Wire.Text : kind == Wire.Text ? Wire.Image : (byte?)null;
            type.Content = kind == Wire.Text ? "文字" : kind == Wire.Image ? "图片" : "全部";
            schedule(0, true);
        };
        from.SelectedDateChanged += (s, e) => schedule(0, true);
        through.SelectedDateChanged += (s, e) => schedule(0, true);
        program.HistoryChanged += () => schedule(65, false);
        IsVisibleChanged += (s, e) => { timer.Stop(); if (IsVisible) schedule(0, false); };
        StateChanged += (s, e) => { timer.Stop(); if (IsVisible) schedule(0, false); };
        sizeButton.Content = "每页 " + program.HistoryPageSize + " 条";
        next.IsEnabled = previous.IsEnabled = false;
        body.SizeChanged += (s, e) =>
        {
            bool narrow = ActualWidth < 500, shortWindow = ActualHeight < 500;
            body.Margin = new Thickness(narrow || shortWindow ? 10 : 18);
            historyCard.Padding = new Thickness(narrow || shortWindow ? 8 : 13);
            links.Width = narrow ? 136 : 190;
            devices.Width = help.Width = narrow ? 68 : 95;
            SetGlyph(devices, narrow ? null : DeviceIcon);
            SetGlyph(help, narrow ? null : HelpIcon);
            logo.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            title.FontSize = narrow || shortWindow ? 17 : 20;
            actions.Margin = shortWindow ? new Thickness(0, 7, 0, 8) : new Thickness(0, 15, 0, 14);
            actions.Height = shortWindow ? 35 : 42;
            dates.Margin = new Thickness(0, 0, 0, shortWindow ? 4 : 9);
            pagination.Margin = new Thickness(0, shortWindow ? 4 : 8, 0, 0);
            sync.Width = narrow ? 73 : 99;
            type.Width = narrow ? 50 : 70;
            SetGlyph(type, narrow ? null : FilterIcon);
            SetGlyph(sync, narrow ? null : RefreshIcon);
            hint.Text = narrow ? "搜索历史" : "搜索剪贴板历史";
        };
        return new Border { Background = BackgroundColor, Child = body };
    }

    private static readonly Style ScrollStyle = (Style)System.Windows.Markup.XamlReader.Parse(
        @"<Style xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
            xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""ScrollBar"">
            <Setter Property=""Width"" Value=""12""/>
            <Setter Property=""Template"">
                <Setter.Value>
                    <ControlTemplate TargetType=""ScrollBar"">
                        <Track x:Name=""PART_Track"" Orientation=""Vertical"" IsDirectionReversed=""True"">
                            <Track.Resources>
                                <Style TargetType=""RepeatButton"">
                                    <Setter Property=""Template""><Setter.Value>
                                        <ControlTemplate TargetType=""RepeatButton""><Border Background=""Transparent""/></ControlTemplate>
                                    </Setter.Value></Setter>
                                </Style>
                            </Track.Resources>
                            <Track.DecreaseRepeatButton><RepeatButton Command=""ScrollBar.PageUpCommand""/></Track.DecreaseRepeatButton>
                            <Track.Thumb>
                                <Thumb><Thumb.Template>
                                    <ControlTemplate TargetType=""Thumb"">
                                        <Border Background=""Transparent""><Border x:Name=""Bar"" Margin=""4,0,2,0"" CornerRadius=""3"" Background=""#C3CFE1""/></Border>
                                        <ControlTemplate.Triggers>
                                            <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Bar"" Property=""Background"" Value=""#829ABC""/></Trigger>
                                        </ControlTemplate.Triggers>
                                    </ControlTemplate>
                                </Thumb.Template></Thumb>
                            </Track.Thumb>
                            <Track.IncreaseRepeatButton><RepeatButton Command=""ScrollBar.PageDownCommand""/></Track.IncreaseRepeatButton>
                        </Track>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Style>");

    private ScrollViewer scrolling;
    private double scrollTarget, scrollStart;
    private readonly System.Diagnostics.Stopwatch scrollClock = new System.Diagnostics.Stopwatch();

    private void ScrollHistory(object sender, MouseWheelEventArgs args)
    {
        var control = (ListBox)sender;
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.WheelScrollLines <= 0 ||
            args.Delta == 0 || Math.Abs(args.Delta) < 120) { StopScrolling(); return; }
        var scroll = control.Template.FindName("PART_ScrollViewer", control) as ScrollViewer;
        if (scroll == null) scroll = VisualChild<ScrollViewer>(control);
        if (scroll == null || scroll.ScrollableHeight <= 0) return;
        args.Handled = true;
        scrollStart = scroll.VerticalOffset;
        if (scrolling == null)
        {
            scrolling = scroll;
            scrollTarget = scrollStart;
            CompositionTarget.Rendering += AnimateScroll;
        }
        if ((scrollTarget - scrollStart) * args.Delta > 0) scrollTarget = scrollStart;
        double pixels = Math.Min(scroll.ViewportHeight, 30 * SystemParameters.WheelScrollLines);
        scrollTarget = Math.Max(0, Math.Min(scroll.ScrollableHeight, scrollTarget - pixels * args.Delta / 120.0));
        scrollClock.Restart();
    }

    private static T VisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            var found = child as T ?? VisualChild<T>(child);
            if (found != null) return found;
        }
        return null;
    }

    private void AnimateScroll(object sender, EventArgs args)
    {
        if (scrolling == null || !IsVisible || Mouse.LeftButton == MouseButtonState.Pressed) { StopScrolling(); return; }
        double remaining = Math.Max(0, 1 - scrollClock.Elapsed.TotalMilliseconds / 125);
        scrolling.ScrollToVerticalOffset(scrollTarget + (scrollStart - scrollTarget) * remaining * remaining * remaining);
        if (remaining <= 0) StopScrolling();
    }

    private void StopScrolling()
    {
        if (scrolling == null) return;
        CompositionTarget.Rendering -= AnimateScroll;
        scrolling = null;
        scrollClock.Stop();
    }

    private static ControlTemplate CreateHistoryItemTemplate()
    {
        var surface = new FrameworkElementFactory(typeof(Border), "Card");
        surface.SetValue(Border.CornerRadiusProperty, new CornerRadius(0));
        surface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        surface.SetValue(Border.BorderBrushProperty, BorderColor);
        surface.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        surface.AppendChild(content);
        var template = new ControlTemplate(typeof(ListBoxItem)) { VisualTree = surface };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, Brush(245, 248, 254), "Card"));
        template.Triggers.Add(hover);
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, Tint, "Card"));
        template.Triggers.Add(selected);
        return template;
    }

    private static DatePicker HistoryDatePicker(string label)
    {
        var picker = new DatePicker { Height = 32, Foreground = Ink, Tag = label, ToolTip = label,
            Template = DateFieldTemplate };
        System.Windows.Automation.AutomationProperties.SetName(picker, label);
        return picker;
    }

    private static readonly ControlTemplate DateFieldTemplate =
        (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            @"<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""DatePicker"">
                <Border Background=""#F6F7FA"" CornerRadius=""10"">
                    <Grid x:Name=""PART_Root"">
                        <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width=""28""/></Grid.ColumnDefinitions>
                        <DatePickerTextBox x:Name=""PART_TextBox"" Margin=""7,0,0,0"" Background=""Transparent""
                            BorderThickness=""0"" VerticalAlignment=""Center"" Foreground=""#192841"" FontSize=""12""
                            Tag=""{TemplateBinding Tag}"">
                            <DatePickerTextBox.Template>
                                <ControlTemplate TargetType=""DatePickerTextBox"">
                                    <Grid>
                                        <ScrollViewer x:Name=""PART_ContentHost""/>
                                        <TextBlock x:Name=""Hint"" Text=""{TemplateBinding Tag}"" Foreground=""#576780""
                                            IsHitTestVisible=""False"" Visibility=""Collapsed"" Margin=""2,0,0,0""/>
                                    </Grid>
                                    <ControlTemplate.Triggers>
                                        <Trigger Property=""Text"" Value=""""><Setter TargetName=""Hint"" Property=""Visibility"" Value=""Visible""/></Trigger>
                                        <Trigger Property=""IsKeyboardFocused"" Value=""True""><Setter TargetName=""Hint"" Property=""Visibility"" Value=""Collapsed""/></Trigger>
                                    </ControlTemplate.Triggers>
                                </ControlTemplate>
                            </DatePickerTextBox.Template>
                        </DatePickerTextBox>
                        <Button x:Name=""PART_Button"" Grid.Column=""1"" Margin=""2"" Background=""#EAF0FF""
                            Cursor=""Hand"" AutomationProperties.Name=""打开日历"">
                            <Button.Template>
                                <ControlTemplate TargetType=""Button"">
                                    <Border x:Name=""IconSurface"" CornerRadius=""8"" Background=""{TemplateBinding Background}"">
                                        <Path Width=""16"" Height=""16"" Stretch=""Uniform"" Stroke=""#3368EA""
                                            StrokeThickness=""1.5"" StrokeStartLineCap=""Round"" StrokeEndLineCap=""Round""
                                            StrokeLineJoin=""Round"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""
                                            Data=""M 2,4 L 14,4 Q 15,4 15,5 L 15,14 Q 15,15 14,15 L 2,15 Q 1,15 1,14 L 1,5 Q 1,4 2,4 Z M 1,8 L 15,8 M 5,2 L 5,5 M 11,2 L 11,5 M 5,11 L 7,11""/>
                                    </Border>
                                    <ControlTemplate.Triggers>
                                        <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""IconSurface"" Property=""Background"" Value=""#DCE7FF""/></Trigger>
                                        <Trigger Property=""IsPressed"" Value=""True""><Setter TargetName=""IconSurface"" Property=""Background"" Value=""#CEDFFF""/></Trigger>
                                    </ControlTemplate.Triggers>
                                </ControlTemplate>
                            </Button.Template>
                        </Button>
                        <Popup x:Name=""PART_Popup"" Placement=""Bottom"" PlacementTarget=""{Binding ElementName=PART_Root}""
                            StaysOpen=""False"" AllowsTransparency=""True""/>
                    </Grid>
                </Border>
            </ControlTemplate>");

    private void OpenHelp()
    {
        var dialog = Dialog("如何上手", 440);
        dialog.SizeToContent = SizeToContent.Manual;
        dialog.Height = Math.Min(580, SystemParameters.WorkArea.Height - 40);
        var body = DialogBody();
        AddHelpSection(body, "局域网配对", "让电脑和安卓设备连接同一个局域网。在电脑「设置」查看地址并复制配对码，再到安卓端填写地址和配对码，点「保存连接」。");
        AddHelpSection(body, "Android 当主机", "两端连接同一个 Wi-Fi。在 Android 打开「作为主机」，复制配对码。在 Windows「设置」勾选「连接到 Android 主机」，填写 Android 显示的地址和配对码，然后保存。");
        AddHelpSection(body, "Android 后台同步", "先安装并启动 Shizuku。Android 10 用 USB 和电脑上的 ADB 启动。Android 11 及以上可用无线调试配对并启动。回到剪贴板，开启自动发送并授权 Shizuku。");
        AddHelpLink(body, "查看 Shizuku 启动步骤", "https://shizuku.rikka.app/guide/setup/");
        AddHelpSection(body, "Tailscale 公网连接", "让两端加入同一个 Tailscale 网络。在电脑勾选「使用 Tailscale 监听」并保存，记下显示的 Tailscale 地址。安卓端也切到公网模式，填写这个地址和原来的配对码，再保存连接。");
        AddHelpSection(body, "内网映射连接", "电脑关闭「使用 Tailscale 监听」。同一台电脑上的 SakuraFrp 等工具可把公网 TCP 端口转发到 127.0.0.1:47832。若映射工具在其他设备上，填写电脑的局域网地址和端口 47832。安卓开启公网模式，填写映射的公网地址和端口，再用原配对码保存。");
        AddHelpLink(body, "查看 Tailscale 安装说明", "https://tailscale.com/download");
        var shell = new DockPanel { Background = BackgroundColor, Margin = new Thickness(0) };
        var close = Action("关闭", false, dialog.Close);
        close.Height = 40;
        close.Margin = new Thickness(19, 8, 19, 16);
        close.IsCancel = true;
        DockPanel.SetDock(close, Dock.Bottom);
        shell.Children.Add(close);
        shell.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = shell;
        dialog.ShowDialog();
    }

    private static void AddHelpSection(StackPanel body, string title, string instructions)
    {
        var heading = Label(title, 16, Ink, true);
        heading.Margin = new Thickness(0, 12, 0, 5);
        body.Children.Add(heading);
        body.Children.Add(new TextBlock { Text = instructions, TextWrapping = TextWrapping.Wrap,
            Foreground = Muted, FontSize = 14, LineHeight = 22 });
    }

    private static void AddHelpLink(StackPanel body, string title, string url)
    {
        var link = Action(title, false, () => OpenLink(url));
        link.Height = 36;
        link.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(link);
    }

    private static void OpenLink(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { MessageBox.Show("无法打开浏览器。", "跨设备剪贴板"); }
    }

    private static bool FromButton(DependencyObject source)
    {
        while (source is Visual)
        {
            if (source is ButtonBase) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    // WPF recycles these views. Never capture an old entry in a button or thumbnail callback.
    public sealed class HistoryRow : DockPanel
    {
        private readonly Button copy, delete;
        private readonly TextBlock summary, time, source;
        private readonly Image image;
        private readonly StackPanel details;
        private readonly Border tile;
        private readonly FrameworkElement textIcon;
        private ClipHistory.Entry entry;
        private System.Threading.CancellationTokenSource loading;
        private MainWindow Owner { get { return (MainWindow)Window.GetWindow(this); } }

        public HistoryRow()
        {
            Margin = new Thickness(8, 7, 6, 7);
            copy = Action("复制", false, () => { if (entry != null) Owner.program.CopyHistory(entry); });
            delete = Action("删除", false, () => { if (entry != null) Owner.program.DeleteHistory(entry.Key); });
            delete.Background = Brushes.Transparent;
            delete.Foreground = Muted;
            delete.MouseEnter += (s, e) => { delete.Foreground = Danger; delete.Background = DangerTint; };
            delete.MouseLeave += (s, e) => { delete.Foreground = Muted; delete.Background = Brushes.Transparent; };
            copy.Height = delete.Height = 32;
            delete.Margin = new Thickness(4, 0, 0, 0);
            SetDock(delete, Dock.Right);
            SetDock(copy, Dock.Right);
            Children.Add(delete);
            Children.Add(copy);
            textIcon = Glyph(TextIcon, Blue, 19);
            image = new Image { Stretch = Stretch.Uniform };
            tile = new Border { Background = Tint, CornerRadius = new CornerRadius(9),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 11, 0) };
            Children.Add(tile);
            details = new StackPanel { Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            summary = Label("", 14, Ink, false);
            time = Label("", 12, Muted, false);
            source = Label("", 12, Muted, false);
            details.Children.Add(summary);
            details.Children.Add(time);
            details.Children.Add(source);
            Children.Add(details);
            DataContextChanged += (s, e) =>
            {
                CancelLoad();
                entry = e.NewValue as ClipHistory.Entry;
                image.Source = null;
                image.ToolTip = null;
                if (entry == null) return;
                bool photo = entry.Kind == Wire.Image;
                tile.Child = photo ? (UIElement)image : textIcon;
                summary.Text = photo ? entry.CompressionLabel ?? "" : entry.Label;
                summary.FontSize = photo ? 12 : 14;
                summary.Foreground = photo ? Blue : Ink;
                summary.Visibility = photo && entry.CompressionLabel == null ? Visibility.Collapsed : Visibility.Visible;
                time.Text = entry.CopyTime.HasValue
                    ? entry.CopyTime.Value.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)
                    : "复制时间未知";
                source.Text = "来自 " + (entry.Source ?? "未知设备");
                source.ToolTip = source.Text;
                ArrangeContent();
                if (IsLoaded) LoadImage();
            };
            SizeChanged += (s, e) => ArrangeContent();
            Loaded += (s, e) => LoadImage();
            Unloaded += (s, e) => CancelLoad();
        }

        private void ArrangeContent()
        {
            if (entry == null) return;
            bool photo = entry.Kind == Wire.Image;
            bool compact = ActualWidth < 430;
            copy.Width = delete.Width = compact ? 46 : 65;
            SetGlyph(copy, compact ? null : CopyIcon);
            SetGlyph(delete, compact ? null : DeleteIcon);
            tile.Visibility = !photo && compact ? Visibility.Collapsed : Visibility.Visible;
            tile.Width = photo ? (compact ? 47 : 78) : 36;
            tile.Height = photo ? 52 : 36;
            tile.Margin = new Thickness(0, 0, compact ? 6 : 11, 0);
            time.Margin = new Thickness(0, summary.Visibility == Visibility.Visible ? 3 : 0, 0, 0);
            time.ToolTip = time.Text;
            summary.ToolTip = photo ? entry.CompressionLabel : null;
            MinHeight = 56;
        }

        private void CancelLoad()
        {
            if (loading == null) return;
            loading.Cancel();
            loading.Dispose();
            loading = null;
        }

        private async void LoadImage()
        {
            if (entry == null || entry.Kind != Wire.Image || image.Source != null || loading != null) return;
            var current = entry;
            var request = loading = new System.Threading.CancellationTokenSource();
            try
            {
                var bitmap = await Owner.Thumbnail(current.Path, request.Token);
                if (entry != current || loading != request) return;
                image.Source = bitmap;
                if (bitmap == null) image.ToolTip = "图片无法读取";
            }
            catch (OperationCanceledException) { }
            finally { if (loading == request) CancelLoad(); }
        }
    }

    private readonly System.Collections.Generic.Dictionary<string, System.Windows.Media.Imaging.BitmapSource> thumbnails =
        new System.Collections.Generic.Dictionary<string, System.Windows.Media.Imaging.BitmapSource>();
    private readonly System.Collections.Generic.Queue<string> cachedPaths = new System.Collections.Generic.Queue<string>();

    private async System.Threading.Tasks.Task<System.Windows.Media.Imaging.BitmapSource> Thumbnail(
        string path, System.Threading.CancellationToken token)
    {
        System.Windows.Media.Imaging.BitmapSource value;
        if (thumbnails.TryGetValue(path, out value)) return value;
        value = await LoadHistoryImage(path, 176, token);
        token.ThrowIfCancellationRequested();
        if (value != null && !thumbnails.ContainsKey(path))
        {
            if (cachedPaths.Count >= 32) thumbnails.Remove(cachedPaths.Dequeue());
            cachedPaths.Enqueue(path);
            thumbnails[path] = value;
        }
        return value;
    }

    private System.Threading.Tasks.Task<System.Windows.Media.Imaging.BitmapSource> LoadHistoryImage(string path, int limit,
        System.Threading.CancellationToken token = default(System.Threading.CancellationToken))
    {
        return System.Threading.Tasks.Task.Factory.StartNew(() =>
        {
            try
            {
                var decoded = WindowsClipboard.DecodePreview(ClipHistory.Read(path).Data, limit);
                if (limit > 176) return decoded;
                // Detach the thumbnail from the MemoryStream containing the full-size file.
                var small = new System.Windows.Media.Imaging.WriteableBitmap(decoded);
                small.Freeze();
                return small;
            }
            catch (Exception) { return null; }
        }, token, System.Threading.Tasks.TaskCreationOptions.None, thumbnailLoader);
    }

    private void OpenHistoryPreview(ClipHistory.Entry entry)
    {
        bool isImage = entry.Kind == Wire.Image;
        var window = new Window
        {
            Owner = this, Title = isImage ? "图片预览" : "文字预览",
            Width = Math.Min(740, SystemParameters.WorkArea.Width),
            Height = Math.Min(560, SystemParameters.WorkArea.Height),
            MinWidth = 300, MinHeight = 220, ShowInTaskbar = false, FontFamily = UiFont,
            Background = BackgroundColor, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.PreviewKeyDown += (sender, args) => { if (args.Key == Key.Escape) window.Close(); };
        var layout = new DockPanel { Margin = new Thickness(16) };
        var hint = Label(isImage ? "滚轮缩放图片" : "滚轮调整字号 · 拖动滚动条浏览", 13, Muted, false);
        hint.Margin = new Thickness(0, 0, 0, 10);
        DockPanel.SetDock(hint, Dock.Top);
        layout.Children.Add(hint);
        window.Content = layout;
        if (isImage) AddImagePreview(window, layout, entry.Path);
        else AddTextPreview(window, layout, entry);
        window.Show();
    }

    private void AddTextPreview(Window window, DockPanel layout, ClipHistory.Entry entry)
    {
        var text = new TextBox
        {
            Text = entry.Text, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AcceptsReturn = true,
            FontSize = 16, Foreground = Ink, BorderBrush = BorderColor, Padding = new Thickness(12)
        };
        string original = text.Text;
        bool saving = false, allowClose = false;
        Button save = null;
        Action commit = async () =>
        {
            if (saving) return;
            if (text.Text.Length == 0)
            {
                MessageBox.Show(window, "请输入文字。", "文字预览");
                return;
            }
            saving = true;
            save.IsEnabled = false;
            text.IsReadOnly = true;
            try
            {
                if (!await program.EditHistory(entry.Key, text.Text))
                {
                    MessageBox.Show(window, "这条记录已更新或删除。", "无法保存更改");
                    return;
                }
                allowClose = true;
                window.Close();
            }
            catch (IOException error) { MessageBox.Show(window, error.Message, "无法保存更改"); }
            catch (UnauthorizedAccessException error) { MessageBox.Show(window, error.Message, "无法保存更改"); }
            finally
            {
                saving = false;
                save.IsEnabled = true;
                text.IsReadOnly = false;
            }
        };
        save = Action("保存", true, commit);
        save.Height = 42;
        save.Margin = new Thickness(0, 10, 0, 0);
        save.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(save, Dock.Bottom);
        layout.Children.Add(save);
        layout.Children.Add(Field(text));
        text.TextChanged += (sender, args) =>
            save.Visibility = text.Text == original ? Visibility.Collapsed : Visibility.Visible;
        window.Closing += (sender, args) =>
        {
            if (allowClose || text.Text == original) return;
            args.Cancel = true;
            if (saving) return;
            var answer = MessageBox.Show(window, "你编辑了这条信息，是否保存更改？", "保存更改",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes);
            if (answer == MessageBoxResult.No) args.Cancel = false;
            else window.Dispatcher.BeginInvoke(commit);
        };
        window.PreviewMouseWheel += (sender, args) =>
        {
            text.FontSize = Math.Max(10, Math.Min(72, text.FontSize * Math.Pow(1.12, args.Delta / 120.0)));
            args.Handled = true;
        };
    }

    private void AddImagePreview(Window window, Panel layout, string path)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        var scroll = new ScrollViewer
        {
            Content = image, Background = Brushes.White,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        layout.Children.Add(scroll);
        double zoom = 1;
        Action resize = () =>
        {
            var source = image.Source;
            if (source == null || scroll.ActualWidth <= 0 || scroll.ActualHeight <= 0) return;
            double fit = Math.Min(1, Math.Min(scroll.ActualWidth / source.Width, scroll.ActualHeight / source.Height));
            image.Width = source.Width * fit * zoom;
            image.Height = source.Height * fit * zoom;
        };
        scroll.SizeChanged += (sender, args) => resize();
        window.PreviewMouseWheel += (sender, args) =>
        {
            zoom = Math.Max(0.25, Math.Min(12, zoom * Math.Pow(1.15, args.Delta / 120.0)));
            resize();
            args.Handled = true;
        };
        window.Loaded += async (sender, args) =>
        {
            image.Source = await LoadHistoryImage(path, 4096);
            if (image.Source != null) resize();
            else scroll.Content = Label("图片无法读取", 14, Muted, false);
        };
    }

    internal void OpenSettings()
    {
        if (settings != null) { settings.Activate(); return; }
        var dialog = Dialog("剪贴板设置", 448);
        settings = dialog;
        dialog.Closed += (sender, args) => settings = null;
        var sections = DialogBody();
        var body = SettingsGroup(sections, "连接", DeviceIcon);
        var clientMode = Check("连接到 Android 主机", program.ClientMode);
        body.Children.Add(clientMode);
        var desktop = new StackPanel();
        body.Children.Add(desktop);
        var publicMode = Check("使用 Tailscale 监听", program.PublicMode);
        desktop.Children.Add(publicMode);
        var address = new TextBox
        {
            Text = program.AddressText, IsReadOnly = true, Foreground = Ink, Background = BackgroundColor,
            BorderThickness = new Thickness(0), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 3, 0, 9)
        };
        publicMode.Checked += (sender, args) => address.Text = publicMode.IsChecked == program.PublicMode
            ? program.AddressText : "保存后查看公网地址";
        publicMode.Unchecked += (sender, args) => address.Text = publicMode.IsChecked == program.PublicMode
            ? program.AddressText : "保存后查看局域网地址";
        desktop.Children.Add(Field(address));
        Button pair = null;
        pair = Action("复制配对码", false, () =>
        {
            if (program.CopyPairingCode()) pair.Content = "配对码已复制";
        });
        pair.Height = 40;
        desktop.Children.Add(pair);
        var mobile = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        body.Children.Add(mobile);
        mobile.Children.Add(Label("Android 主机地址（可加端口）", 13, Muted, false));
        var remote = new TextBox { Text = program.RemoteAddress, Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 3, 0, 8), BorderBrush = BorderColor };
        mobile.Children.Add(Field(remote));
        mobile.Children.Add(Label("Android 主机配对码", 13, Muted, false));
        var code = new PasswordBox { Password = program.RemoteCode, Padding = new Thickness(9, 6, 9, 6),
            Margin = new Thickness(0, 3, 0, 0), BorderBrush = BorderColor };
        mobile.Children.Add(Field(code));
        Action updateMode = () =>
        {
            bool connecting = clientMode.IsChecked == true;
            mobile.Visibility = connecting ? Visibility.Visible : Visibility.Collapsed;
            desktop.Visibility = connecting ? Visibility.Collapsed : Visibility.Visible;
        };
        clientMode.Checked += (sender, args) => updateMode();
        clientMode.Unchecked += (sender, args) => updateMode();
        updateMode();
        var automatic = Check("自动发送刚复制的内容", program.Automatic);
        var images = Check("历史记录保存图片", program.History.SaveImages);
        var compress = Check("发送前压缩图片", program.CompressImages);
        compress.ToolTip = "减少发送的数据量，可能降低图片分辨率";
        var startup = Check("开机自启", Program.StartWithWindows);
        var preferences = SettingsGroup(sections, "同步与历史", SettingsIcon);
        preferences.Children.Add(automatic);
        preferences.Children.Add(images);
        preferences.Children.Add(compress);
        preferences.Children.Add(startup);
        var save = Action("保存设置", true, () =>
        {
            bool auto = automatic.IsChecked == true, online = publicMode.IsChecked == true,
                saveImages = images.IsChecked == true;
            bool connecting = clientMode.IsChecked == true;
            string remoteAddress = remote.Text.Trim(), remoteCode = code.Password.Trim();
            Uri target;
            byte[] pairing;
            if (connecting && !SyncClient.TryEndpoint(remoteAddress, out target))
            {
                MessageBox.Show(dialog, "请填写 Android 显示的主机地址。", "主机地址");
                remote.Focus();
                return;
            }
            if (connecting && !SyncClient.TryPairing(remoteCode, out pairing))
            {
                MessageBox.Show(dialog, "请填写 Android 主机的完整配对码。", "配对码");
                code.Focus();
                return;
            }
            try
            {
                bool enabled = startup.IsChecked == true;
                Program.SaveStartup(enabled);
            }
            catch (Exception error)
            {
                MessageBox.Show(dialog, error.Message, "无法保存开机自启设置");
                return;
            }
            dialog.Close();
            program.SaveSettings(auto, online, program.ShowWindow, saveImages, connecting, remoteAddress, remoteCode, compress.IsChecked == true);
        });
        save.Height = 43;
        save.Margin = new Thickness(0, 1, 0, 0);
        var bottom = new StackPanel { Margin = new Thickness(18, 0, 18, 12) };
        bottom.Children.Add(save);
        const string githubUrl = "https://github.com/TuYun0906/ClipboardBridge";
        var footer = new TextBlock { Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center, FontSize = 13 };
        var github = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("github页"))
        {
            Foreground = Blue, NavigateUri = new Uri(githubUrl), ToolTip = githubUrl
        };
        github.RequestNavigate += (sender, args) =>
        {
            OpenLink(args.Uri.AbsoluteUri);
            args.Handled = true;
        };
        footer.Inlines.Add(github);
        bottom.Children.Add(footer);
        var shell = new DockPanel { Background = BackgroundColor };
        DockPanel.SetDock(bottom, Dock.Bottom);
        shell.Children.Add(bottom);
        sections.Margin = new Thickness(18, 16, 18, 0);
        var scroll = new ScrollViewer { Content = sections, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Resources.Add(typeof(ScrollBar), ScrollStyle);
        shell.Children.Add(scroll);
        dialog.MaxHeight = Math.Min(650, SystemParameters.WorkArea.Height - 20);
        dialog.Content = shell;
        dialog.ShowDialog();
    }

    private void ShowDevices()
    {
        var dialog = Dialog("在线设备", 360);
        var body = DialogBody();
        var list = new StackPanel();
        Action refresh = () =>
        {
            list.Children.Clear();
            if (String.IsNullOrEmpty(program.Devices))
            {
                list.Children.Add(Label("暂无连接", 14, Muted, false));
                return;
            }
            var names = program.Devices.Split('\n');
            for (int i = 0; i < names.Length; i++)
            {
                var item = Label(names[i] + (i == 0 ? "（主机）" : ""), 14, i == 0 ? Blue : Ink, i == 0);
                item.Margin = new Thickness(0, 0, 0, 9);
                list.Children.Add(item);
            }
        };
        refresh();
        program.DevicesChanged += refresh;
        dialog.Closed += (sender, args) => program.DevicesChanged -= refresh;
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 350,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var close = Action("关闭", false, dialog.Close);
        close.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(close);
        dialog.Content = body;
        dialog.ShowDialog();
    }

    private void SendText()
    {
        var dialog = Dialog("发送文字", 410);
        var body = DialogBody();
        var input = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 116, Foreground = Ink,
            BorderBrush = BorderColor, Padding = new Thickness(10), VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        body.Children.Add(Field(input));
        var button = Action("发送", true, () =>
        {
            if (input.Text.Length == 0) return;
            program.Send(input.Text);
            dialog.Close();
        });
        button.Height = 43;
        button.Margin = new Thickness(0, 13, 0, 0);
        body.Children.Add(button);
        dialog.Content = body;
        dialog.Loaded += (sender, args) => input.Focus();
        dialog.ShowDialog();
    }

    private void SendImage()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要发送的图片", Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true)
            program.SendMany(dialog.FileNames.Select(path => (object)new FileInfo(path)).ToArray(), true);
    }

    private Window Dialog(string title, double width)
    {
        var dialog = new Window
        {
            Title = title, Width = width, WindowStyle = WindowStyle.ToolWindow,
            ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height,
            ShowInTaskbar = false, Background = BackgroundColor, FontFamily = UiFont,
            UseLayoutRounding = true, FontSize = 14,
            WindowStartupLocation = IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
        };
        TextOptions.SetTextFormattingMode(dialog, TextFormattingMode.Display);
        if (IsVisible) dialog.Owner = this;
        return dialog;
    }

    private static StackPanel DialogBody() { return new StackPanel { Margin = new Thickness(19) }; }

    private static StackPanel SettingsGroup(StackPanel owner, string title, Geometry icon)
    {
        var content = new StackPanel();
        owner.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(14),
            Padding = new Thickness(15, 12, 15, 10), Margin = new Thickness(0, 0, 0, 12),
            BorderBrush = BorderColor, BorderThickness = new Thickness(1), Child = content });
        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
        header.Children.Add(Glyph(icon, Blue, 17));
        var label = Label(title, 16, Ink, true);
        label.Margin = new Thickness(8, 0, 0, 0);
        header.Children.Add(label);
        content.Children.Add(header);
        return content;
    }

    private static Border Field(Control input)
    {
        var field = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(9),
            BorderBrush = BorderColor, BorderThickness = new Thickness(1), Margin = input.Margin, Child = input };
        input.Background = Brushes.Transparent;
        input.BorderThickness = new Thickness(0);
        input.Margin = new Thickness(0);
        input.IsKeyboardFocusWithinChanged += (s, e) => field.BorderBrush = input.IsKeyboardFocusWithin ? Blue : BorderColor;
        return field;
    }

    private static readonly ControlTemplate SwitchTemplate =
        (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            @"<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""CheckBox"">
                <DockPanel Background=""Transparent"">
                    <Border x:Name=""Track"" Width=""38"" Height=""22"" CornerRadius=""11""
                        DockPanel.Dock=""Right"" Background=""#A8B6C9"" Padding=""3"">
                        <Ellipse x:Name=""Thumb"" Width=""16"" Height=""16"" Fill=""White"" HorizontalAlignment=""Left""/>
                    </Border>
                    <ContentPresenter VerticalAlignment=""Center""/>
                </DockPanel>
                <ControlTemplate.Triggers>
                    <Trigger Property=""IsChecked"" Value=""True"">
                        <Setter TargetName=""Track"" Property=""Background"" Value=""#295EDD""/>
                        <Setter TargetName=""Thumb"" Property=""HorizontalAlignment"" Value=""Right""/>
                    </Trigger>
                    <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Track"" Property=""Opacity"" Value=""0.83""/></Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>");

    private static CheckBox Check(string text, bool value)
    {
        return new CheckBox
        {
            Content = text, IsChecked = value, Foreground = Ink, Cursor = Cursors.Hand,
            FontSize = 14, MinHeight = 37, Template = SwitchTemplate
        };
    }

    private static void AddAction(Grid grid, int column, FrameworkElement control)
    {
        if (column != 0) control.Margin = new Thickness(7, 0, 0, 0);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private static TextBlock Label(string text, double size, Brush foreground, bool strong)
    {
        return new TextBlock
        {
            Text = text, FontSize = size, Foreground = foreground,
            FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    }

    private static readonly Brush Danger = Brush(185, 49, 63);
    private static readonly Brush DangerTint = Brush(255, 240, 241);
    private static readonly Brush Online = Brush(18, 157, 118);
    private static readonly Brush Waiting = Brush(222, 150, 49);
    private static readonly Geometry SendIcon = Symbol("M2,9 L20,2 13,20 10,12 2,9 Z M10,12 L20,2");
    private static readonly Geometry ImageIcon = Symbol("M4,3 H18 Q20,3 20,5 V17 Q20,19 18,19 H4 Q2,19 2,17 V5 Q2,3 4,3 Z M2,16 L7,11 11,15 15,10 20,15 M9,7 A1.5,1.5 0 1 1 6,7 A1.5,1.5 0 1 1 9,7");
    private static readonly Geometry TextIcon = Symbol("M5,2 H14 L19,7 V19 Q19,21 17,21 H5 Q3,21 3,19 V4 Q3,2 5,2 Z M13,2 V8 H19 M7,12 H15 M7,16 H12");
    private static readonly Geometry SettingsIcon = Symbol("M2,6 H5 M11,6 H20 M2,16 H11 M17,16 H20 M11,6 A3,3 0 1 1 5,6 A3,3 0 1 1 11,6 M17,16 A3,3 0 1 1 11,16 A3,3 0 1 1 17,16");
    private static readonly Geometry DeviceIcon = Symbol("M10,16 H3 Q2,16 2,15 V4 Q2,3 3,3 H18 Q19,3 19,4 V6 M6,20 H10 M8,16 V20 M14,9 H20 Q21,9 21,10 V20 Q21,21 20,21 H14 Q13,21 13,20 V10 Q13,9 14,9 Z M16,18 H18");
    private static readonly Geometry HelpIcon = Symbol("M20,11 A9,9 0 1 1 2,11 A9,9 0 1 1 20,11 M8,8 C8,4 15,5 14,9 C14,11 11,11 11,13 M11,16 V16.4");
    private static readonly Geometry SearchIcon = Symbol("M16,9 A7,7 0 1 1 2,9 A7,7 0 1 1 16,9 M14,14 L20,20");
    private static readonly Geometry RefreshIcon = Symbol("M20,3 V9 H14 M2,19 V13 H8 M20,9 A9,9 0 0 0 3,7 M2,13 A9,9 0 0 0 19,15");
    private static readonly Geometry FilterIcon = Symbol("M2,5 H20 M5,11 H17 M9,17 H13");
    private static readonly Geometry CopyIcon = Symbol("M7,7 H18 Q20,7 20,9 V18 Q20,20 18,20 H9 Q7,20 7,18 V7 Z M4,15 H3 Q2,15 2,14 V4 Q2,2 4,2 H14 Q15,2 15,3 V4");
    private static readonly Geometry DeleteIcon = Symbol("M2,5 H20 M8,5 V2 H14 V5 M4,5 L5,19 Q5,20 7,20 H15 Q17,20 17,19 L18,5 M9,9 V16 M13,9 V16");

    private static Geometry Symbol(string data)
    {
        var path = Geometry.Parse(data);
        path.Freeze();
        return path;
    }

    private static System.Windows.Shapes.Path Glyph(Geometry icon, Brush color, int size)
    {
        return new System.Windows.Shapes.Path
        {
            Data = icon, Stroke = color, Stretch = Stretch.Uniform,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = size, Height = size, StrokeThickness = 1.55, VerticalAlignment = VerticalAlignment.Center
        };
    }

    private static void SetGlyph(Button button, Geometry glyph)
    {
        if (button.Tag != glyph) button.Tag = glyph;
    }

    private static readonly ControlTemplate ButtonTemplate =
        (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
            @"<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
                <Grid>
                    <Border Background=""{TemplateBinding Background}"" BorderBrush=""{TemplateBinding BorderBrush}""
                        BorderThickness=""1"" CornerRadius=""9""/>
                    <Border x:Name=""Fill"" Background=""Transparent"" CornerRadius=""9""/>
                    <StackPanel x:Name=""Content"" Orientation=""Horizontal"" VerticalAlignment=""Center"" HorizontalAlignment=""Center"">
                        <Path x:Name=""Icon"" Data=""{TemplateBinding Tag}"" Width=""15"" Height=""15"" Margin=""0,0,6,0""
                            Stretch=""Uniform"" StrokeThickness=""1.5"" Stroke=""{TemplateBinding Foreground}""
                            StrokeStartLineCap=""Round"" StrokeEndLineCap=""Round"" StrokeLineJoin=""Round"" VerticalAlignment=""Center""/>
                        <ContentPresenter VerticalAlignment=""Center""/>
                    </StackPanel>
                </Grid>
                <ControlTemplate.Triggers>
                    <Trigger Property=""Tag"" Value=""{x:Null}""><Setter TargetName=""Icon"" Property=""Visibility"" Value=""Collapsed""/></Trigger>
                    <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Fill"" Property=""Background"" Value=""#102353A2""/></Trigger>
                    <Trigger Property=""IsPressed"" Value=""True""><Setter TargetName=""Fill"" Property=""Background"" Value=""#242353A2""/>
                        <Setter TargetName=""Content"" Property=""Margin"" Value=""0,1,0,0""/></Trigger>
                    <Trigger Property=""IsEnabled"" Value=""False""><Setter Property=""Opacity"" Value=""0.48""/></Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>");

    private static Button QuietAction(string text, Action click)
    {
        var button = Action(text, false, click);
        button.Foreground = Muted;
        button.Background = Brushes.Transparent;
        button.Height = 32;
        return button;
    }

    private static Button Action(string text, bool primary, Action click)
    {
        var button = new Button
        {
            Content = text, Background = primary ? Blue : Tint, BorderBrush = Brushes.Transparent,
            Foreground = primary ? Brushes.White : Blue, FontSize = primary ? 14 : 13,
            MinHeight = 30, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand, Template = ButtonTemplate
        };
        button.Click += (sender, args) => click();
        return button;
    }

    private static Brush Brush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
