using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CleanDeck.Services;

namespace CleanDeck;

/// <summary>
/// CleanDeck's window: pages on the left (Programs, Store apps, Startup, History, Settings), the chosen page's list on the
/// right with its search, actions and a status line.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private readonly StackPanel _nav = new();
    private readonly TextBlock _title = new() { FontSize = 21, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 5, 0, 0) };
    private readonly TextBox _search = new() { Width = 240, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _actions = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _hint = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ListView _list = new();
    private readonly TextBlock _status = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly System.Windows.Threading.DispatcherTimer _searchSoon = new() { Interval = TimeSpan.FromMilliseconds(180) };

    private string _page = "programs";
    private List<Row> _rows = [];
    private int _generation;
    private string _sort = Store.Current.Sort;
    private bool _sortDown = Store.Current.SortDown;
    private bool _onlyNew, _onlyVersions;

    /// <summary><paramref name="which"/> = a path to look up at once (from the right-click menu's --which).</summary>
    public MainWindow(string? which = null)
    {
        var s = Store.Current;
        Title = "CleanDeck" + (App.Limited && !Paths.TestCopy ? " (limited)" : "");
        Width = s.Width;
        Height = s.Height;
        MinWidth = 860;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (s.Maximized) WindowState = WindowState.Maximized;
        Background = Ui.R("Bg");
        Foreground = Ui.R("Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.DarkTitleBar(this);

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(212) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        var nav = BuildNav();
        root.Children.Add(nav);
        var body = BuildBody();
        Grid.SetColumn(body, 1);
        root.Children.Add(body);
        Content = root;

        _search.TextChanged += (_, _) => { _searchSoon.Stop(); _searchSoon.Start(); };
        _searchSoon.Tick += (_, _) => { _searchSoon.Stop(); ShowRows(); };
        InputBindings.Add(new KeyBinding(new Command(() => { _search.Focus(); _search.SelectAll(); }), Key.F, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new Command(Refresh), Key.F5, ModifierKeys.None));
        Closing += (_, _) => Store.Update(x =>
        {
            x.Maximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal) { x.Width = Width; x.Height = Height; }
        });
        Loaded += (_, _) =>
        {
            Go(which is not null ? "programs" : Pages.Any(p => p.Page == s.Page) ? s.Page : "programs");
            if (which is not null) Dispatcher.BeginInvoke(() => WhichNow(which), System.Windows.Threading.DispatcherPriority.ContextIdle);
        };

        // a file, shortcut or folder dropped on the window: which program is it?
        AllowDrop = true;
        DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
                Dispatcher.BeginInvoke(() => WhichNow(files[0]));
        };
    }

    // ---------- the frame ----------

    private static readonly (string Page, string Glyph, string Label)[] Pages =
    [
        ("programs", G.Apps, "Programs"),
        ("store", G.Store, "Store apps"),
        ("startup", G.Startup, "Startup"),
        ("services", G.Service, "Services"),
        ("cleanup", G.Clean, "Clean up"),
        ("history", G.History, "History")
    ];

    private UIElement BuildNav()
    {
        var dock = new DockPanel { Background = Ui.R("Panel") };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 18, 12, 18) };
        head.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/icon-256.png")), Width = 30, Height = 30 });
        head.Children.Add(new TextBlock { Text = "CleanDeck", FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);

        var bottom = new StackPanel { Margin = new Thickness(10, 0, 10, 14) };
        if (App.Limited && !Paths.TestCopy)
        {
            var note = Ui.Muted("Not running as administrator: programs for all users may ask for admin rights, and their leftovers can't be removed.", 11.5, new Thickness(8, 0, 4, 8));
            bottom.Children.Add(note);
            var again = Ui.Button(G.Shield, DeckUpdates.SettingsKit.RestartAsAdmin, RestartAsAdmin);
            again.Margin = new Thickness(0, 0, 0, 10);
            bottom.Children.Add(again);
        }
        bottom.Children.Add(NavButton(G.Settings, "Settings", OpenSettings, null));
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);

        _nav.Margin = new Thickness(10, 0, 10, 0);
        foreach (var (page, glyph, label) in Pages) _nav.Children.Add(NavButton(glyph, label, () => Go(page), page));
        dock.Children.Add(_nav);
        return new Border { BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(0, 0, 1, 0), Child = dock };
    }

    private static Button NavButton(string glyph, string label, Action click, string? page)
    {
        var b = new Button
        {
            Content = Ui.IconText(glyph, label, null, 14),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 3),
            Background = Brushes.Transparent,
            Tag = page
        };
        Ui.AutomationName(b, label);
        b.Click += (_, _) => click();
        return b;
    }

    private UIElement BuildBody()
    {
        var dock = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(24, 18, 20, 10) };
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(Ui.HintBox(_search, "Search"));
        var refresh = Ui.IconButton(G.Refresh, "Refresh", Refresh, 15, "Read the list again (F5)");
        refresh.Margin = new Thickness(6, 0, 0, 0);
        right.Children.Add(refresh);
        DockPanel.SetDock(right, Dock.Right);
        header.Children.Add(right);
        _count.Foreground = Ui.R("Muted");
        var titles = new StackPanel { Orientation = Orientation.Horizontal };
        titles.Children.Add(_title);
        titles.Children.Add(_count);
        header.Children.Add(titles);
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        var bar = new DockPanel { Margin = new Thickness(24, 0, 20, 8) };
        DockPanel.SetDock(_actions, Dock.Left);
        bar.Children.Add(_actions);
        _hint.Foreground = Ui.R("Muted");
        _hint.Margin = new Thickness(14, 0, 0, 0);
        bar.Children.Add(_hint);
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);

        var status = new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(24, 7, 20, 8), Child = _status };
        _status.Foreground = Ui.R("Muted");
        DockPanel.SetDock(status, Dock.Bottom);
        dock.Children.Add(status);

        _list.Margin = new Thickness(14, 0, 14, 6);
        _list.SelectionMode = SelectionMode.Extended;
        Ui.AutomationName(_list, "List");
        _list.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(HeaderClicked));
        _list.MouseDoubleClick += (_, e) => { if (RowUnder(e.OriginalSource) is { } r) Open(r); };
        _list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _list.SelectedItem is Row r) { Open(r); e.Handled = true; }
            else if (e.Key == Key.Delete) { DeleteKey(); e.Handled = true; }
            else if (e.Key == Key.Space && _list.SelectedItems.Count > 0 && _page is "programs" or "store" or "cleanup" && Keyboard.FocusedElement is ListViewItem)
            {
                var rows = Selected();
                var on = !rows.All(x => x.Ticked);
                foreach (var x in rows) x.Ticked = on;
                e.Handled = true;
            }
        };
        _list.SelectionChanged += (_, _) => UpdateStatus();
        _list.ContextMenu = new ContextMenu();
        _list.ContextMenuOpening += (_, e) =>
        {
            var menu = RowMenu();
            if (menu is null) { e.Handled = true; return; }
            _list.ContextMenu = menu;
        };
        dock.Children.Add(_list);
        return dock;
    }

    // ---------- pages ----------

    private void Go(string page)
    {
        _page = page;
        Store.Update(s => s.Page = page);
        foreach (var b in _nav.Children.OfType<Button>())
        {
            var on = (string?)b.Tag == page;
            b.Background = on ? Ui.R("Card") : Brushes.Transparent;
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        _title.Text = Pages.First(p => p.Page == page).Label;
        _onlyNew = _onlyVersions = false;
        if (_search.Text.Length > 0) { _search.Text = ""; _searchSoon.Stop(); }
        BuildColumns();
        BuildActions();
        Load();
    }

    private void Refresh() => Load();

    /// <summary>Reads the page's list in the background; icons and missing sizes fill in afterwards.</summary>
    private void Load()
    {
        var generation = ++_generation;
        var page = _page;
        var system = Store.Current.ShowSystem;
        var windowsTasks = Store.Current.ShowWindowsTasks;
        var windowsServices = Store.Current.ShowWindowsServices;
        _count.Text = page == "cleanup" ? "Measuring…" : "Reading…";
        _list.ItemsSource = null;
        Task.Run(() =>
        {
            var traces = page == "programs" ? Tracking.List() : [];
            var rows = page switch
            {
                "programs" => Programs.Desktop(system).Select(p => ProgramRow(p, traces)).ToList(),
                "store" => StoreApps.List(system).Select(p => ProgramRow(p, [])).ToList(),
                "startup" => Services.Startup.List(windowsTasks).Select(StartupRow).ToList(),
                "services" => WinServices.List(windowsServices).Select(ServiceRow).ToList(),
                "cleanup" => Junk.Kinds().Select(k => JunkRow(Junk.Measure(k))).ToList(),
                _ => Services.Backup.List().Select(BackupRow).ToList()
            };
            // what appeared since CleanDeck was last opened
            if (page is "programs" or "store" or "startup" or "services")
            {
                var fresh = Memory.Notice(page, rows.Select(r => (r.SeenId, r.NameKey)), DateTime.Now);
                foreach (var r in rows) r.IsNew = fresh.Contains(r.SeenId);
            }
            if (page == "programs")
            {
                var versions = Versions.Find(rows.Select(r => r.Program!).ToList());
                foreach (var r in rows) r.Versions = versions.GetValueOrDefault(r.Program!);
            }
            return rows;
        }).ContinueWith(t =>
        {
            if (generation != _generation) return;
            if (!t.IsCompletedSuccessfully)
            {
                Log.Write(t.Exception!, "Load " + page);
                _rows = [];
                ShowRows();
                _count.Text = "";
                _status.Text = "The list couldn't be read: " + (t.Exception?.InnerException?.Message ?? "unknown error");
                return;
            }
            _rows = t.Result;
            foreach (var r in _rows) r.TickChanged = UpdateStatus;
            FilterLooks();
            ShowRows();
            FillInLater(_rows, generation);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Icons, then sizes worked out from the program's folder when the registry doesn't say.</summary>
    private void FillInLater(List<Row> rows, int generation)
    {
        Task.Run(() =>
        {
            foreach (var r in rows)
            {
                if (generation != _generation) return;
                var spec = r.Program?.IconSpec ?? r.StartupItem?.Exe ?? r.Service?.File;
                if (spec is null && r.Program is { IsStore: false } p) spec = p.UninstallString is { } u ? Commands.Split(u).Exe : null;
                if (Native.Icon(spec) is { } icon) r.Icon = icon;
            }
            foreach (var r in rows)
            {
                if (generation != _generation) return;
                if (r.Program is { } p && r.Size == 0 && (p.IsStore ? p.InstallLocation : p.Folder) is { } folder)
                {
                    var size = Native.FolderSize(folder);
                    if (size > 0) { r.Size = size; p.Size = size; }
                }
            }
            Dispatcher.BeginInvoke(() => { if (generation == _generation) UpdateStatus(); });
        });
    }

    /// <summary>Shows the rows that match the search, sorted.</summary>
    private void ShowRows()
    {
        var q = _search.Text.Trim();
        IEnumerable<Row> shown = q.Length == 0 ? _rows : _rows.Where(r =>
            r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase)
            || r.Note.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Command.Contains(q, StringComparison.OrdinalIgnoreCase)
            || r.UserNote.Contains(q, StringComparison.OrdinalIgnoreCase));
        if (_onlyNew) shown = shown.Where(r => r.IsNew);
        if (_onlyVersions) shown = shown.Where(r => r.Versions is not null);
        foreach (var r in _rows) r.Hint = _onlyVersions && r.Versions is { } v ? v.Advice : "";
        _list.ItemsSource = Sorted(shown).ToList();
        _count.Text = CountText();
        foreach (var c in ((GridView)_list.View).Columns)
            if (c.Header is GridViewColumnHeader { Tag: string { Length: > 0 } tag } h)
                h.Content = tag == _sort ? tag + (_sortDown ? "  ↓" : "  ↑") : tag;
        UpdateStatus();
    }

    private string CountText() => _page switch
    {
        "programs" => Text.Count(_list.Items.Count, "program", "programs"),
        "store" => Text.Count(_list.Items.Count, "app", "apps"),
        "startup" => $"{Text.Count(_list.Items.Count, "item", "items")}, {_list.Items.OfType<Row>().Count(r => r.On)} on",
        "services" => $"{Text.Count(_list.Items.Count, "service", "services")}, {_list.Items.OfType<Row>().Count(r => r.On)} automatic",
        "cleanup" => Text.Size(_rows.Sum(r => r.Size)) + " found",
        _ => Text.Count(_list.Items.Count, "clean-up", "clean-ups")
    };

    private IEnumerable<Row> Sorted(IEnumerable<Row> rows)
    {
        if (_page == "history") return rows.OrderByDescending(r => r.Date);
        if (_page == "cleanup") return rows;
        if (_onlyVersions) return rows.OrderBy(r => r.Versions?.Family, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Versions?.Order);
        var c = StringComparer.CurrentCultureIgnoreCase;
        return (_sort, _sortDown) switch
        {
            ("Size", false) => rows.OrderBy(r => r.Size),
            ("Size", true) => rows.OrderByDescending(r => r.Size),
            ("Installed", false) => rows.OrderBy(r => r.Date ?? DateTime.MinValue),
            ("Installed", true) => rows.OrderByDescending(r => r.Date ?? DateTime.MinValue),
            ("Publisher", false) => rows.OrderBy(r => r.Publisher.Length == 0).ThenBy(r => r.Publisher, c).ThenBy(r => r.Name, c),
            ("Publisher", true) => rows.OrderByDescending(r => r.Publisher, c).ThenBy(r => r.Name, c),
            ("Where", _) => _sortDown ? rows.OrderByDescending(r => r.Where, c).ThenBy(r => r.Name, c) : rows.OrderBy(r => r.Where, c).ThenBy(r => r.Name, c),
            (_, true) => rows.OrderByDescending(r => r.Name, c),
            _ => rows.OrderBy(r => r.Name, c)
        };
    }

    private void HeaderClicked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Tag: string tag } || tag.Length == 0) return;
        if (_sort == tag) _sortDown = !_sortDown;
        else { _sort = tag; _sortDown = tag is "Size" or "Installed"; }
        Store.Update(s => { s.Sort = _sort; s.SortDown = _sortDown; });
        ShowRows();
    }

    private List<Row> Selected() => _list.SelectedItems.OfType<Row>().ToList();

    private List<Row> Ticked() => _rows.Where(r => r.Ticked).ToList();

    private static Row? RowUnder(object source)
    {
        for (var d = source as DependencyObject; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is GridViewColumnHeader or CheckBox) return null;
            if (d is ListViewItem item) return item.DataContext as Row;
        }
        return null;
    }

    // ---------- columns ----------

    private void BuildColumns()
    {
        var grid = new GridView();
        switch (_page)
        {
            case "programs":
            case "store":
                grid.Columns.Add(Column("", null, 40, TickCell()));
                grid.Columns.Add(Column("Name", null, 340, NameCell()));
                grid.Columns.Add(Column("Publisher", "Publisher", 200));
                grid.Columns.Add(Column("Size", "SizeText", 90));
                grid.Columns.Add(Column("Installed", "DateText", 110));
                grid.Columns.Add(Column("Version", "Version", 130));
                break;
            case "startup":
                grid.Columns.Add(Column("", null, 92, SwitchCell("Starts with Windows")));
                grid.Columns.Add(Column("Name", null, 300, NameCell()));
                grid.Columns.Add(Column("Publisher", "Publisher", 170));
                grid.Columns.Add(Column("Where", "Where", 170));
                grid.Columns.Add(Column("Command", "Command", 380));
                break;
            case "services":
                grid.Columns.Add(Column("", null, 92, SwitchCell("Starts automatically")));
                grid.Columns.Add(Column("Name", null, 330, NameCell()));
                grid.Columns.Add(Column("Publisher", "Publisher", 170));
                grid.Columns.Add(Column("Starts", "Where", 150));
                grid.Columns.Add(Column("Status", "Status", 90));
                grid.Columns.Add(Column("Command", "Command", 380));
                break;
            case "cleanup":
                grid.Columns.Add(Column("", null, 40, TickCell()));
                grid.Columns.Add(Column("Name", null, 460, NameCell()));
                grid.Columns.Add(Column("Size", "SizeText", 90));
                grid.Columns.Add(Column("Found", "Status", 130));
                grid.Columns.Add(Column("Where", "Where", 420));
                break;
            default:
                grid.Columns.Add(Column("When", "DateTextLong", 170, WhenCell()));
                grid.Columns.Add(Column("What", null, 360, NameCell()));
                grid.Columns.Add(Column("Size", "SizeText", 90));
                grid.Columns.Add(Column("Status", "Status", 200));
                break;
        }
        _list.View = grid;
    }

    private static GridViewColumn Column(string header, string? binding, double width, DataTemplate? cell = null)
    {
        var sortable = header is "Name" or "Publisher" or "Size" or "Installed" or "Where" or "Starts";
        var c = new GridViewColumn { Header = new GridViewColumnHeader { Content = header, Tag = sortable ? header : "" }, Width = width };
        if (cell is not null) c.CellTemplate = cell;
        else c.DisplayMemberBinding = new Binding(binding);
        return c;
    }

    private static DataTemplate TickCell()
    {
        var box = new FrameworkElementFactory(typeof(CheckBox));
        box.SetBinding(ToggleButton.IsCheckedProperty, new Binding("Ticked") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        box.SetBinding(UIElement.IsEnabledProperty, new Binding("CanTick"));
        box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        box.SetValue(FrameworkElement.ToolTipProperty, "Tick several to remove them in one go");
        box.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, "Tick");
        return new DataTemplate { VisualTree = box };
    }

    private static DataTemplate SwitchCell(string tip)
    {
        var box = new FrameworkElementFactory(typeof(CheckBox));
        box.SetValue(FrameworkElement.StyleProperty, Ui.S("Switch"));
        box.SetBinding(ToggleButton.IsCheckedProperty, new Binding("On") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        box.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        box.SetValue(FrameworkElement.ToolTipProperty, tip);
        box.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, tip);
        return new DataTemplate { VisualTree = box };
    }

    private static DataTemplate NameCell()
    {
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        panel.SetBinding(UIElement.OpacityProperty, new Binding("Opacity"));
        var holder = new FrameworkElementFactory(typeof(Grid));
        holder.SetValue(FrameworkElement.WidthProperty, 22.0);
        holder.SetValue(FrameworkElement.HeightProperty, 22.0);
        holder.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var image = new FrameworkElementFactory(typeof(Image));
        image.SetBinding(Image.SourceProperty, new Binding("Icon"));
        image.SetValue(FrameworkElement.WidthProperty, 20.0);
        image.SetValue(FrameworkElement.HeightProperty, 20.0);
        image.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
        holder.AppendChild(image);
        var glyph = new FrameworkElementFactory(typeof(TextBlock));
        glyph.SetBinding(TextBlock.TextProperty, new Binding("Glyph"));
        glyph.SetBinding(UIElement.VisibilityProperty, new Binding("GlyphVisibility"));
        glyph.SetValue(TextBlock.FontFamilyProperty, Ui.Icons);
        glyph.SetValue(TextBlock.FontSizeProperty, 16.0);
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        glyph.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        glyph.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        holder.AppendChild(glyph);
        panel.AppendChild(holder);
        var words = new FrameworkElementFactory(typeof(StackPanel));
        words.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 0, 0, 0));
        words.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var top = new FrameworkElementFactory(typeof(StackPanel));
        top.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        name.SetValue(TextBlock.FontSizeProperty, 13.5);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        top.AppendChild(name);
        // "new" badge
        var badge = new FrameworkElementFactory(typeof(Border));
        badge.SetBinding(UIElement.VisibilityProperty, new Binding("NewVisibility"));
        badge.SetResourceReference(Border.BackgroundProperty, "Accent");
        badge.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        badge.SetValue(Border.PaddingProperty, new Thickness(5, 0, 5, 1));
        badge.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 1, 0, 0));
        badge.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        badge.SetValue(FrameworkElement.ToolTipProperty, "New since you last opened CleanDeck");
        var badgeText = new FrameworkElementFactory(typeof(TextBlock));
        badgeText.SetValue(TextBlock.TextProperty, "new");
        badgeText.SetValue(TextBlock.FontSizeProperty, 10.5);
        badgeText.SetValue(TextBlock.ForegroundProperty, Brushes.White);
        badge.AppendChild(badgeText);
        top.AppendChild(badge);
        words.AppendChild(top);
        var note = new FrameworkElementFactory(typeof(TextBlock));
        note.SetBinding(TextBlock.TextProperty, new Binding("Note"));
        note.SetBinding(UIElement.VisibilityProperty, new Binding("NoteVisibility"));
        note.SetValue(TextBlock.FontSizeProperty, 11.5);
        note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        note.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        words.AppendChild(note);
        // the user's own note, and advice (several versions)
        var mine = new FrameworkElementFactory(typeof(TextBlock));
        mine.SetBinding(TextBlock.TextProperty, new Binding("UserNote") { StringFormat = "✎ {0}" });
        mine.SetBinding(UIElement.VisibilityProperty, new Binding("UserNoteVisibility"));
        mine.SetValue(TextBlock.FontSizeProperty, 11.5);
        mine.SetResourceReference(TextBlock.ForegroundProperty, "Good");
        mine.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        words.AppendChild(mine);
        var hint = new FrameworkElementFactory(typeof(TextBlock));
        hint.SetBinding(TextBlock.TextProperty, new Binding("Hint"));
        hint.SetBinding(UIElement.VisibilityProperty, new Binding("HintVisibility"));
        hint.SetValue(TextBlock.FontSizeProperty, 11.5);
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
        hint.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        hint.SetBinding(FrameworkElement.ToolTipProperty, new Binding("Hint"));
        words.AppendChild(hint);
        panel.AppendChild(words);
        return new DataTemplate { VisualTree = panel };
    }

    private static DataTemplate WhenCell()
    {
        var t = new FrameworkElementFactory(typeof(TextBlock));
        t.SetBinding(TextBlock.TextProperty, new Binding("Date") { StringFormat = "ddd d MMM yyyy, HH:mm", ConverterCulture = System.Globalization.CultureInfo.CurrentCulture });
        t.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        return new DataTemplate { VisualTree = t };
    }

    private void UpdateStatus()
    {
        switch (_page)
        {
            case "programs":
            case "store":
            {
                var ticked = Ticked();
                var total = _rows.Sum(r => r.Size);
                _status.Text = ticked.Count > 0
                    ? $"{ticked.Count} ticked  ·  {Text.Size(ticked.Sum(r => r.Size))}"
                    : $"{Text.Count(_rows.Count, _page == "store" ? "app" : "program", _page == "store" ? "apps" : "programs")}  ·  {Text.Size(total)} known" + NewNote();
                UpdateUninstallButton(ticked.Count);
                break;
            }
            case "startup":
                _status.Text = $"{_rows.Count(r => r.On)} of {_rows.Count} start with Windows. Turning one off keeps it installed; it just won't start by itself." + NewNote();
                break;
            case "services":
                _status.Text = $"{_rows.Count(r => r.On)} of {_rows.Count} start automatically, {_rows.Count(r => r.Service?.Running == true)} running now." +
                               (Store.Current.ShowWindowsServices ? "" : " Windows' own services are hidden (Settings).") + NewNote();
                break;
            case "cleanup":
            {
                var ticked = Ticked();
                _status.Text = ticked.Count > 0 ? $"{Text.Size(ticked.Sum(r => r.Size))} ticked to clean" : "Tick what to clean.";
                UpdateCleanButton(ticked.Count);
                break;
            }
            default:
                _status.Text = $"Backups are kept {(Store.Current.KeepBackupsDays > 0 ? $"for {Store.Current.KeepBackupsDays} days" : "until you delete them")} ({Text.Size(_rows.Sum(r => r.Size))} now) in {Paths.Backups}";
                break;
        }
    }

    /// <summary>"· 3 new since you last opened CleanDeck" for the status line.</summary>
    private string NewNote() => _rows.Count(r => r.IsNew) is var n and > 0 ? $"  ·  {n} new since you last opened CleanDeck" : "";

    // ---------- small things ----------

    private void OpenSettings()
    {
        SettingsWindow.ShowFor(this, Load);
    }

    internal void RestartAsAdmin()
    {
        if (!Paths.TestCopy && Program.Elevate([])) Close();
    }
}
