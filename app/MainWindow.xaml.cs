using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Threading;
using Microsoft.Win32;
using SoundMixer.Audio;
using SoundMixer.Input;
using NAudio.CoreAudioApi;

namespace SoundMixer;

public partial class MainWindow
{
    private readonly AppConfig _cfg = AppConfig.Load();
    private readonly AudioEngine _engine = new();
    private readonly ObservableCollection<SoundItem> _sounds = new();
    private readonly ListCollectionView _view;
    private readonly ObservableCollection<NavItem> _library = new();
    private readonly ObservableCollection<NavItem> _categories = new();
    private readonly NavItem _navAll = new("all", Loc.T("Все звуки"), "\uE855");
    private readonly NavItem _navFav = new("fav", Loc.T("Избранное"), "\uF710");
    private readonly NavItem _navRecent = new("recent", Loc.T("Недавние"), "\uF47F");
    private NavItem _nav;
    private readonly KeyboardHook _hook;
    private readonly DispatcherTimer _timer, _saveTimer;
    private FirstRun? _firstRun;
    private UserControl? _overlay;
    private Tray? _tray;
    private bool _loading = true, _exiting, _seeking, _trayHintShown;
    private SoundItem? _current;
    private int _tick;
    private readonly Random _rng = new();
    private bool _sidebarCollapsed, _settingsOverlay;
    private SoundItem? _shownCurrent;

    private static readonly string[] Actions = ["Stop", "Pause", "Next", "Prev", "Random"];
    private readonly Dictionary<string, Hotkey?> _actionKeys = new();

    private enum DialogMode { None, Hotkey, Text }
    private DialogMode _dialog = DialogMode.None;
    private Action<Hotkey?>? _onHotkey;
    private Action<string>? _onText;

    private Point _dragStart;
    private bool _dragArmed;

    public MainWindow()
    {
        _nav = _navAll;
        InitializeComponent();

        Width = Math.Max(MinWidth, _cfg.WindowWidth);
        Height = Math.Max(MinHeight, _cfg.WindowHeight);

        foreach (var e in _cfg.Sounds.Where(e => !string.IsNullOrWhiteSpace(e.Path)))
            _sounds.Add(new SoundItem(e));
        Renumber();
        _sounds.CollectionChanged += (_, _) => { Renumber(); UpdateCounts(); };

        _view = (ListCollectionView)CollectionViewSource.GetDefaultView(_sounds);
        _view.Filter = Filter;
        SoundsList.ItemsSource = _view;

        _library.Add(_navAll);
        _library.Add(_navFav);
        _library.Add(_navRecent);
        LibraryList.ItemsSource = _library;
        foreach (var c in _cfg.Categories.Distinct()) _categories.Add(new NavItem("cat", c, "\uF419", c));
        CategoryList.ItemsSource = _categories;
        _nav = _navAll;
        LibraryList.SelectedItem = _navAll;

        foreach (var a in Actions) _actionKeys[a] = Hotkey.Parse(ActionConfig(a));
        UpdateActionButtons();

        MicVolume.Value = _cfg.MicVolume;
        MonitorVolume.Value = _cfg.MonitorVolume;
        MicRoute.IsChecked = _cfg.SendToMic;
        MonitorRoute.IsChecked = _cfg.Monitor;
        TrayToggle.IsChecked = _cfg.MinimizeToTray;
        OverlayToggle.IsChecked = _cfg.Overlay;
        LanguagePick.SelectedIndex = _cfg.Language switch { "ru" => 1, "en" => 2, _ => 0 };
        UpdateToggle.IsChecked = _cfg.CheckUpdates;
        VersionText.Text = $"SoundMixer {Updater.Current}";
        PttToggle.IsChecked = _cfg.PttEnabled;
        HkPtt.Content = Hotkey.Parse(_cfg.PttKey)?.Display ?? Loc.T("Не задана");
        AutostartToggle.IsChecked = Autostart.IsEnabled;
        SettingsPane.Visibility = _cfg.SettingsOpen ? Visibility.Visible : Visibility.Collapsed;
        SetSidebar(_cfg.SidebarCollapsed, animate: false);
        ApplySort(_cfg.SortBy, _cfg.SortDesc);

        _loading = false;
        ApplyVolumes();
        UpdateVolumeTexts();
        LoadDevicesAndEngineAsync();
        UpdateRouteTooltips();
        UpdateRepeatButton();
        UpdateCounts();
        UpdatePlayer();

        _hook = new KeyboardHook();
        _hook.Pressed += OnGlobalKey;

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };

        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => _tray ??= new Tray(this));
        ListenForSecondInstance();
        ProbeDurations(_sounds.Where(s => s.Seconds <= 0).ToList());
        if (!_cfg.FirstRunDone)
            ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () => ShowFirstRun());
        ContentRendered += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, InstallResizeHook);
        foreach (var sl in new[] { MenuVolumeSlider, MicVolume, MonitorVolume }) SliderClick.Attach(sl);

        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(12);
            if (_cfg.CheckUpdates) _ = CheckUpdatesAsync(false);
        };
        _updateTimer.Start();
    }

    private bool Filter(object o)
    {
        if (o is not SoundItem s) return false;
        bool inNav = _nav.Kind switch
        {
            "fav" => s.Favorite,
            "recent" => s.LastPlayed != null,
            "cat" => s.Category == _nav.Category,
            _ => true,
        };
        if (!inNav) return false;
        var q = SearchBox?.Text?.Trim();
        return string.IsNullOrEmpty(q) ||
               s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               s.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               s.HotkeyText.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void Renumber()
    {
        for (int i = 0; i < _sounds.Count; i++) _sounds[i].Index = i + 1;
    }

    private void Refresh()
    {
        _view.Refresh();
        UpdateCounts();
    }

    private void UpdateCounts()
    {
        _navAll.Count = _sounds.Count;
        _navFav.Count = _sounds.Count(s => s.Favorite);
        _navRecent.Count = _sounds.Count(s => s.LastPlayed != null);
        foreach (var c in _categories) c.Count = _sounds.Count(s => s.Category == c.Category);
        NoCategoriesHint.Visibility = _categories.Count == 0 && !_sidebarCollapsed ? Visibility.Visible : Visibility.Collapsed;

        int shown = _view.Count;
        double total = _view.Cast<SoundItem>().Sum(s => s.Seconds);
        int keys = _view.Cast<SoundItem>().Count(s => s.HasHotkey);
        CountText.Text = shown == 0 ? Loc.T("Пусто")
            : Loc.F("{0} {1} · {2} · {3} с клавишами", shown, Plural(shown, "звук", "звука", "звуков"), SoundItem.Format(total), keys);
        EmptyState.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool searching = !string.IsNullOrWhiteSpace(SearchBox.Text);
        (EmptyTitle.Text, EmptyText.Text) = searching ? (Loc.T("Ничего не найдено"), Loc.T("Попробуйте другой запрос"))
            : _nav.Kind switch
            {
                "fav" => (Loc.T("Нет избранных звуков"), Loc.T("Нажмите на звёздочку в строке звука")),
                "recent" => (Loc.T("Вы ещё ничего не играли"), Loc.T("Здесь появятся недавно сыгранные звуки")),
                "cat" => (Loc.T("В категории пусто"), Loc.T("Перетащите сюда файлы или строки из списка")),
                _ => (Loc.T("Перетащите звуки сюда"), Loc.T("или нажмите «Добавить». Подходят WAV, MP3, OGG, FLAC, M4A")),
            };
    }

    private static string Plural(int n, string one, string few, string many)
    {
        if (Loc.IsEnglish) return Loc.T(n == 1 ? one : many);
        int m10 = n % 10, m100 = n % 100;
        if (m10 == 1 && m100 != 11) return one;
        if (m10 is >= 2 and <= 4 && m100 is < 12 or > 14) return few;
        return many;
    }

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox lb || lb.SelectedItem is not NavItem item) return;
        if (lb == LibraryList) CategoryList.SelectedItem = null;
        else LibraryList.SelectedItem = null;
        _nav = item;
        PageTitle.Text = item.Title;
        Anim.To(SoundsList, OpacityProperty, 1, 220, from: 0.2);
        if (item.Kind == "recent") ApplySort("LastPlayed", true, save: false);
        else if (_view.SortDescriptions.Any(d => d.PropertyName == "LastPlayed")) ApplySort(_cfg.SortBy, _cfg.SortDesc, save: false);
        Refresh();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        Refresh();
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        var col = (string)((Button)sender).Tag;
        if (col == "Index" || (_cfg.SortBy == col && _cfg.SortDesc)) ApplySort("", false);
        else if (_cfg.SortBy == col) ApplySort(col, true);
        else ApplySort(col, col is "PlayCount" or "Seconds");
    }

    private void ApplySort(string col, bool desc, bool save = true)
    {
        using (_view.DeferRefresh())
        {
            _view.SortDescriptions.Clear();
            if (!string.IsNullOrEmpty(col))
            {
                var prop = col == "Hotkey" ? "HotkeyText" : col;
                _view.SortDescriptions.Add(new SortDescription(prop, desc ? ListSortDirection.Descending : ListSortDirection.Ascending));
            }
            _view.SortDescriptions.Add(new SortDescription("Index", ListSortDirection.Ascending));
        }
        if (save)
        {
            _cfg.SortBy = col;
            _cfg.SortDesc = desc;
            MarkDirty();
        }
        string Arrow(string c) => _cfg.SortBy == c ? (_cfg.SortDesc ? "  ↓" : "  ↑") : "";
        HdrName.Content = Loc.T("Название") + Arrow("Name");
        HdrKey.Content = Loc.T("Клавиша") + Arrow("Hotkey");
        HdrCat.Content = Loc.T("Категория") + Arrow("Category");
        HdrPlays.Content = Loc.T("Играл") + Arrow("PlayCount");
        HdrIndex.Content = string.IsNullOrEmpty(_cfg.SortBy) ? "#" : "# ↺";
    }

    private void AddCategory_Click(object sender, RoutedEventArgs e)
    {
        AskText(Loc.T("Новая категория"), Loc.T("Название категории:"), "", name =>
        {
            name = name.Trim();
            if (name.Length == 0) return;
            if (_categories.Any(c => c.Category == name))
            {
                CategoryList.SelectedItem = _categories.First(c => c.Category == name);
                return;
            }
            var item = new NavItem("cat", name, "\uF419", name);
            _categories.Add(item);
            SaveCategories();
            CategoryList.SelectedItem = item;
        });
    }

    private NavItem? ContextCategory() => CategoryList.SelectedItem as NavItem;

    private void RenameCategory_Click(object sender, RoutedEventArgs e)
    {
        if (ContextCategory() is not { } cat) return;
        var old = cat.Category!;
        AskText(Loc.T("Переименовать категорию"), Loc.T("Новое название:"), old, name =>
        {
            name = name.Trim();
            if (name.Length == 0 || name == old || _categories.Any(c => c.Category == name)) return;
            foreach (var s in _sounds.Where(s => s.Category == old)) s.Category = name;
            cat.Category = name;
            cat.Title = name;
            if (_nav == cat) PageTitle.Text = name;
            SaveCategories();
            Refresh();
        });
    }

    private void DeleteCategory_Click(object sender, RoutedEventArgs e)
    {
        if (ContextCategory() is not { } cat) return;
        foreach (var s in _sounds.Where(s => s.Category == cat.Category)) s.Category = "";
        _categories.Remove(cat);
        SaveCategories();
        LibraryList.SelectedItem = _navAll;
        ShowStatus(Loc.F("Категория «{0}» удалена, звуки остались во «Всех звуках».", cat.Title));
    }

    private void SaveCategories()
    {
        _cfg.Categories = _categories.Select(c => c.Category!).ToList();
        MarkDirty();
        UpdateCounts();
    }

    private void MoveToCategory(IEnumerable<SoundItem> items, string category)
    {
        int n = 0;
        foreach (var s in items) { s.Category = category; n++; }
        MarkDirty();
        Refresh();
        if (n > 0) ShowStatus(category.Length == 0 ? Loc.F("Убрано из категорий: {0}", n) : Loc.F("Перемещено в «{0}»: {1}", category, n));
    }

    private void SoundsList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(null);
        _dragArmed = FindParent<ListBoxItem>(e.OriginalSource as DependencyObject) != null &&
                     FindParent<ButtonBase>(e.OriginalSource as DependencyObject) == null;
    }

    private void SoundsList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragArmed || e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(null) - _dragStart;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance * 2 &&
            Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        _dragArmed = false;
        var items = SoundsList.SelectedItems.Cast<SoundItem>().ToList();
        if (items.Count == 0) return;
        DragDrop.DoDragDrop(SoundsList, new DataObject("SoundMixerItems", items), DragDropEffects.Move);
    }

    private void CategoryList_Drop(object sender, DragEventArgs e)
    {
        var target = (e.OriginalSource as FrameworkElement)?.DataContext as NavItem;
        if (target?.Category == null) return;
        if (e.Data.GetData("SoundMixerItems") is List<SoundItem> items)
        {
            MoveToCategory(items, target.Category);
            e.Handled = true;
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            DropHint.Visibility = Visibility.Collapsed;
            AddPaths(paths, target.Category);
            e.Handled = true;
        }
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private void AddPaths(IEnumerable<string> paths, string? category = null)
    {
        category ??= _nav.Kind == "cat" ? _nav.Category ?? "" : "";
        var known = new HashSet<string>(_sounds.Select(s => s.Path), StringComparer.OrdinalIgnoreCase);
        var added = new List<SoundItem>();
        foreach (var raw in paths)
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.Exists(raw)
                    ? Directory.EnumerateFiles(raw, "*", SearchOption.AllDirectories).OrderBy(f => f)
                    : [raw];
            }
            catch
            {
                continue;
            }
            foreach (var f in files)
            {
                var full = Path.GetFullPath(f);
                if (!Audio.Clip.IsSupported(full) || !known.Add(full)) continue;
                var item = new SoundItem(new SoundEntry
                {
                    Path = full,
                    Name = Path.GetFileNameWithoutExtension(full),
                    Category = category,
                    Added = DateTime.Now,
                });
                _sounds.Add(item);
                added.Add(item);
            }
        }
        if (_nav.Kind is "fav" or "recent" && added.Count > 0) LibraryList.SelectedItem = _navAll;
        MarkDirty();
        Refresh();
        ShowStatus(added.Count == 0 ? Loc.T("Новых звуков не найдено (уже в списке или формат не поддерживается).") : null);
        if (added.Count > 0)
        {
            SoundsList.SelectedItem = added[0];
            SoundsList.ScrollIntoView(added[0]);
        }
        ProbeDurations(added);
    }

    private void ProbeDurations(List<SoundItem> items)
    {
        if (items.Count == 0) return;
        var work = items.Select(s => (s, s.Path)).ToList();
        Task.Run(() =>
        {
            foreach (var (s, path) in work)
            {
                double sec = File.Exists(path) ? Audio.Clip.ProbeSeconds(path) : 0;
                if (sec > 0) Dispatcher.BeginInvoke(() => s.Seconds = sec);
            }
            Dispatcher.BeginInvoke(() => { UpdateCounts(); MarkDirty(); });
        });
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.T("Выберите звуки"),
            Multiselect = true,
            Filter = Loc.T("Аудио|") + string.Join(";", Audio.Clip.Extensions.Select(x => "*" + x)) + Loc.T("|Все файлы|*.*"),
        };
        if (dlg.ShowDialog(this) == true) AddPaths(dlg.FileNames);
    }

    private void ImportSoundpad_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.T("Список звуков Soundpad"),
            Filter = Loc.T("Список Soundpad|*.spl;*.xml|Все файлы|*.*"),
        };
        if (SoundpadImport.DefaultDir is { } dir) dlg.InitialDirectory = dir;
        if (dlg.ShowDialog(this) != true) return;

        List<ImportedSound> list;
        try
        {
            list = SoundpadImport.Read(dlg.FileName);
        }
        catch (Exception ex)
        {
            ShowStatus(Loc.F("Не удалось прочитать список: {0}", ex.Message));
            return;
        }

        var known = new HashSet<string>(_sounds.Select(s => s.Path), StringComparer.OrdinalIgnoreCase);
        var cats = new HashSet<string>(_categories.Select(c => c.Category!), StringComparer.OrdinalIgnoreCase);
        var added = new List<SoundItem>();
        int missing = 0;
        foreach (var s in list)
        {
            if (!File.Exists(s.Path)) { missing++; continue; }
            if (!Audio.Clip.IsSupported(s.Path) || !known.Add(s.Path)) continue;
            if (s.Category.Length > 0 && cats.Add(s.Category))
                _categories.Add(new NavItem("cat", s.Category, "\uF419", s.Category));
            var item = new SoundItem(new SoundEntry
            {
                Path = s.Path,
                Name = s.Title,
                Category = s.Category,
                PlayCount = s.PlayCount,
                LastPlayed = s.LastPlayed,
                Added = s.Added ?? DateTime.Now,
                Seconds = s.Seconds,
            });
            _sounds.Add(item);
            added.Add(item);
        }
        SaveCategories();
        LibraryList.SelectedItem = _navAll;
        Refresh();
        string msg = Loc.F("Импортировано звуков: {0}.", added.Count);
        if (missing > 0) msg += " " + Loc.F("Файлы не найдены: {0}.", missing);
        if (added.Count == 0 && missing == 0 && list.Count > 0) msg = Loc.T("Все звуки из этого списка уже есть.");
        if (list.Count == 0) msg = Loc.T("В файле не найдено звуков.");
        ShowStatus(msg);
        ProbeDurations(added);
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = Loc.T("Папка со звуками") };
        if (dlg.ShowDialog(this) == true) AddPaths([dlg.FolderName]);
    }

    private void Window_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) DropHint.Visibility = Visibility.Visible;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        var p = e.GetPosition(this);
        if (p.X <= 0 || p.Y <= 0 || p.X >= ActualWidth || p.Y >= ActualHeight) DropHint.Visibility = Visibility.Collapsed;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddPaths(paths);
    }

    private List<SoundItem> Selected() => SoundsList.SelectedItems.Cast<SoundItem>().ToList();

    private void Row_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;
        if ((sender as ListBoxItem)?.DataContext is SoundItem s) Play(s);
    }

    private void RowPlay_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SoundItem s) return;
        if (s == _current && (s.IsPlaying || s.IsPaused)) TogglePause();
        else Play(s);
    }

    private void Star_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SoundItem s) return;
        s.Favorite = !s.Favorite;
        MarkDirty();
        if (_nav.Kind == "fav") Refresh();
        else UpdateCounts();
    }

    private void BuildMicsMenu(List<SoundItem> sel)
    {
        MenuMics.Items.Clear();
        var keys = _engine.MicKeys.ToList();
        if (keys.Count == 0)
        {
            MenuMics.Items.Add(new MenuItem { Header = Loc.T("APO не установлен"), IsEnabled = false });
            return;
        }
        var all = new MenuItem
        {
            Header = Loc.T("Все включённые (по умолчанию)"),
            IsCheckable = true,
            StaysOpenOnClick = true,
            IsChecked = sel.Count > 0 && sel.All(s => s.Mics is not { Count: > 0 }),
        };
        MenuMics.Items.Add(all);
        MenuMics.Items.Add(new Separator());
        var items = new List<(MenuItem Item, string Key)>();
        foreach (var key in keys.OrderBy(k => _micNames.GetValueOrDefault(k, k)))
        {
            var mi = new MenuItem
            {
                Header = _micNames.GetValueOrDefault(key, key),
                IsCheckable = true,
                StaysOpenOnClick = true,
                IsChecked = sel.Count > 0 && sel.All(s => s.Mics?.Contains(key) == true),
            };
            items.Add((mi, key));
            MenuMics.Items.Add(mi);
        }
        void Sync()
        {
            var cur = Selected();
            all.IsChecked = cur.Count > 0 && cur.All(s => s.Mics is not { Count: > 0 });
            foreach (var (mi, key) in items) mi.IsChecked = cur.Count > 0 && cur.All(s => s.Mics?.Contains(key) == true);
        }
        all.Click += (_, _) =>
        {
            foreach (var s in Selected()) s.Mics = null;
            MarkDirty();
            Sync();
        };
        foreach (var (mi, key) in items)
        {
            mi.Click += (_, _) =>
            {
                bool add = mi.IsChecked;
                foreach (var s in Selected())
                {
                    var list = s.Mics ?? new List<string>();
                    list.Remove(key);
                    if (add) list.Add(key);
                    s.Mics = list.Count > 0 ? list : null;
                }
                MarkDirty();
                Sync();
            };
        }
    }

    private void RowMenu_Opened(object sender, RoutedEventArgs e)
    {
        var sel = Selected();
        bool one = sel.Count == 1;
        MenuHotkey.IsEnabled = one;
        MenuRename.IsEnabled = one;
        MenuEdit.IsEnabled = one;
        MenuFavorite.Header = sel.Count > 0 && sel.All(s => s.Favorite) ? Loc.T("Убрать из избранного") : Loc.T("В избранное");
        _menuVolumeSync = true;
        MenuVolumeSlider.Value = sel.FirstOrDefault()?.Volume ?? 100;
        MenuVolumeText.Text = Loc.F("Громкость {0}%", (int)MenuVolumeSlider.Value);
        _menuVolumeSync = false;

        BuildMicsMenu(sel);

        MenuCategory.Items.Clear();
        var none = new MenuItem { Header = Loc.T("Без категории"), IsCheckable = true, IsChecked = sel.Count > 0 && sel.All(s => s.Category == "") };
        none.Click += (_, _) => MoveToCategory(Selected(), "");
        MenuCategory.Items.Add(none);
        if (_categories.Count > 0) MenuCategory.Items.Add(new Separator());
        foreach (var c in _categories)
        {
            var name = c.Category!;
            var mi = new MenuItem { Header = name, IsCheckable = true, IsChecked = sel.Count > 0 && sel.All(s => s.Category == name) };
            mi.Click += (_, _) => MoveToCategory(Selected(), name);
            MenuCategory.Items.Add(mi);
        }
        MenuCategory.Items.Add(new Separator());
        var add = new MenuItem { Header = Loc.T("Новая категория") };
        add.Click += (_, _) =>
        {
            var items = Selected();
            AskText(Loc.T("Новая категория"), Loc.T("Название категории:"), "", name =>
            {
                name = name.Trim();
                if (name.Length == 0) return;
                if (!_categories.Any(c => c.Category == name)) _categories.Add(new NavItem("cat", name, "\uF419", name));
                SaveCategories();
                MoveToCategory(items, name);
            });
        };
        MenuCategory.Items.Add(add);
    }

    private void Menu_Play(object sender, RoutedEventArgs e)
    {
        if (Selected().FirstOrDefault() is { } s) Play(s);
    }

    private void Menu_PlayLocal(object sender, RoutedEventArgs e)
    {
        if (Selected().FirstOrDefault() is { } s) Play(s, noMic: true);
    }

    private void Menu_Edit(object sender, RoutedEventArgs e)
    {
        if (Selected().FirstOrDefault() is not { } s || _overlay != null) return;
        if (!s.Exists)
        {
            ShowStatus(Loc.F("Файл не найден: {0}", s.Path));
            return;
        }
        var path = s.Path;
        Task.Run(() => _engine.GetClip(path, s.Name)).ContinueWith(t =>
        {
            if (t.Exception != null)
            {
                ShowStatus(Loc.F("Не удалось открыть «{0}»: {1}", s.Name, t.Exception.InnerException?.Message));
                return;
            }
            var ed = new SoundEditor(this, s, t.Result);
            ed.Closed += () => RemoveOverlay(ed);
            AddOverlay(ed);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    internal void AddOverlay(UserControl w)
    {
        if (_settingsOverlay) ShowSettings(false);
        Grid.SetRowSpan(w, 3);
        Panel.SetZIndex(w, 90);
        _overlay = w;
        WindowRoot.Children.Add(w);
    }

    internal void RemoveOverlay(UserControl w)
    {
        WindowRoot.Children.Remove(w);
        if (_overlay == w) _overlay = null;
        SoundsList.Focus();
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_overlay != null || _firstRun != null) return;
        var rec = new Recorder(this);
        rec.Closed += () => RemoveOverlay(rec);
        AddOverlay(rec);
    }

    internal void AddRecorded(string path, string name, double seconds)
    {
        var item = new SoundItem(new SoundEntry
        {
            Path = path,
            Name = name,
            Category = _nav.Kind == "cat" ? _nav.Category ?? "" : "",
            Added = DateTime.Now,
            Seconds = seconds,
        });
        _sounds.Add(item);
        if (_nav.Kind is "fav" or "recent") LibraryList.SelectedItem = _navAll;
        MarkDirty();
        Refresh();
        SoundsList.SelectedItem = item;
        SoundsList.ScrollIntoView(item);
        ShowStatus(Loc.F("Запись «{0}» добавлена.", name));
    }

    internal void ApplyEdit(SoundItem item, string path, double seconds)
    {
        _engine.Forget(item.Path);
        item.Path = path;
        item.Seconds = seconds;
        MarkDirty();
        ShowStatus(Loc.F("«{0}» сохранён. Исходный файл остался на месте.", item.Name));
    }

    private void Menu_PlayOver(object sender, RoutedEventArgs e)
    {
        if (Selected().FirstOrDefault() is { } s) Play(s, overlay: true);
    }

    private bool _menuVolumeSync;

    private void MenuVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int v = (int)Math.Round(MenuVolumeSlider.Value / 5) * 5;
        MenuVolumeText.Text = Loc.F("Громкость {0}%", v);
        if (_menuVolumeSync) return;
        foreach (var s in Selected()) s.Volume = v;
        MarkDirty();
    }

    private void Menu_SetHotkey(object sender, RoutedEventArgs e)
    {
        if (Selected().FirstOrDefault() is not { } s) return;
        CaptureHotkey(Loc.F("Клавиша для «{0}»", s.Name), s.Hotkey, hk =>
        {
            if (hk is { } k) ReleaseHotkey(k);
            s.Hotkey = hk;
            MarkDirty();
            UpdateCounts();
        });
    }

    private void Menu_ClearHotkey(object sender, RoutedEventArgs e)
    {
        foreach (var s in Selected()) s.Hotkey = null;
        MarkDirty();
        UpdateCounts();
    }

    private void Menu_Favorite(object sender, RoutedEventArgs e)
    {
        var sel = Selected();
        bool value = !sel.All(s => s.Favorite);
        foreach (var s in sel) s.Favorite = value;
        MarkDirty();
        Refresh();
    }

    private void Menu_Rename(object sender, RoutedEventArgs e)
    {
        if (Selected().FirstOrDefault() is not { } s) return;
        AskText(Loc.T("Переименовать"), Loc.T("Новое название звука:"), s.Name, name =>
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            s.Name = name.Trim();
            if (s == _current) UpdatePlayer();
            MarkDirty();
            _view.Refresh();
        });
    }

    private void Menu_Reveal(object sender, RoutedEventArgs e)
    {
        if (Selected().FirstOrDefault() is { } s && File.Exists(s.Path))
            Process.Start("explorer.exe", $"/select,\"{s.Path}\"");
    }

    private void Menu_Remove(object sender, RoutedEventArgs e) => RemoveSelected();

    private void RemoveSelected()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        int idx = SoundsList.SelectedIndex;
        if (_current != null && sel.Contains(_current)) Stop();
        foreach (var s in sel) _sounds.Remove(s);
        MarkDirty();
        Refresh();
        if (_view.Count > 0) SoundsList.SelectedIndex = Math.Min(idx, _view.Count - 1);
        ShowStatus(sel.Count == 1 ? Loc.F("«{0}» удалён из списка (файл остался на диске).", sel[0].Name)
                                  : Loc.F("Удалено из списка: {0} (файлы остались на диске).", sel.Count));
    }

    private void Play(SoundItem item, double start = 0, bool noMic = false, bool? overlay = null)
    {
        if (!item.Exists)
        {
            ShowStatus(Loc.F("Файл не найден: {0}", item.Path));
            return;
        }
        var path = item.Path;
        var name = item.Name;
        Task.Run(() => _engine.GetClip(path, name)).ContinueWith(t =>
        {
            if (t.Exception != null)
            {
                ShowStatus(Loc.F("Не удалось открыть «{0}»: {1}", name, t.Exception.InnerException?.Message));
                return;
            }
            _engine.Play(t.Result, start, noMic, item.Volume / 100f, overlay ?? _cfg.Overlay, item.Mics?.ToArray());
            SetCurrent(item);
            if (item.Seconds <= 0) item.Seconds = t.Result.Seconds;
            item.PlayCount++;
            item.LastPlayed = DateTime.Now;
            MarkDirty();
            if (_nav.Kind == "recent") _view.Refresh();
            UpdateCounts();
            UpdatePlayer();
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void SetCurrent(SoundItem? item)
    {
        if (_current != null && _current != item)
        {
            _current.IsPlaying = false;
            _current.IsPaused = false;
        }
        _current = item;
        SyncCurrentFlags();
    }

    private void SyncCurrentFlags()
    {
        if (_current == null) return;
        _current.IsPlaying = _engine.IsPlaying;
        _current.IsPaused = _engine.IsPaused;
    }

    private void Stop()
    {
        _engine.Stop();
        SetCurrent(null);
        UpdatePlayer();
    }

    private void TogglePause()
    {
        if (_engine.IsPlaying) _engine.Pause();
        else if (_engine.IsPaused) _engine.Resume();
        else
        {
            var s = SoundsList.SelectedItem as SoundItem ?? _view.Cast<SoundItem>().FirstOrDefault();
            if (s != null) Play(s);
            return;
        }
        SyncCurrentFlags();
        UpdatePlayer();
    }

    private List<SoundItem> Playlist() => _view.Cast<SoundItem>().ToList();

    private void PlayNext(bool auto = false)
    {
        var list = Playlist();
        if (list.Count == 0) return;
        int i = _current == null ? -1 : list.IndexOf(_current);
        if (auto && i == list.Count - 1 && _cfg.Repeat != "all") { Stop(); return; }
        var next = list[(i + 1) % list.Count];
        Play(next);
        Reveal(next);
    }

    private void PlayPrev()
    {
        if (_engine.Current != null && _engine.Position > 3)
        {
            _engine.Seek(0);
            return;
        }
        var list = Playlist();
        if (list.Count == 0) return;
        int i = _current == null ? 0 : list.IndexOf(_current);
        var prev = list[(i - 1 + list.Count) % list.Count];
        Play(prev);
        Reveal(prev);
    }

    private void PlayRandom()
    {
        var list = Playlist();
        if (list.Count == 0) list = _sounds.ToList();
        if (list.Count == 0) return;
        var s = list[_rng.Next(list.Count)];
        Play(s);
        Reveal(s);
    }

    private void Reveal(SoundItem s)
    {
        if (!IsVisible) return;
        SoundsList.SelectedItem = s;
        SoundsList.ScrollIntoView(s);
    }

    private void OnEnded()
    {
        switch (_cfg.Repeat)
        {
            case "one" when _current != null:
                Play(_current);
                break;
            case "all":
                PlayNext(auto: true);
                break;
            default:
                SetCurrent(null);
                break;
        }
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePause();
    private void Stop_Click(object sender, RoutedEventArgs e) => Stop();
    private void Next_Click(object sender, RoutedEventArgs e) => PlayNext();
    private void Prev_Click(object sender, RoutedEventArgs e) => PlayPrev();

    private void Repeat_Click(object sender, RoutedEventArgs e)
    {
        _cfg.Repeat = _cfg.Repeat switch { "off" => "all", "all" => "one", _ => "off" };
        UpdateRepeatButton();
        MarkDirty();
    }

    private void UpdateRepeatButton()
    {
        RepeatButton.IsChecked = _cfg.Repeat != "off";
        RepeatButton.Content = _cfg.Repeat == "one" ? "\uEF34" : "\uF172";
        RepeatButton.ToolTip = _cfg.Repeat switch
        {
            "all" => Loc.T("Повтор: дальше по списку по кругу"),
            "one" => Loc.T("Повтор: этот звук"),
            _ => Loc.T("Повтор: выключен"),
        };
    }

    private void Route_Click(object sender, RoutedEventArgs e)
    {
        _cfg.SendToMic = MicRoute.IsChecked == true;
        _cfg.Monitor = MonitorRoute.IsChecked == true;
        _engine.SetRouting(_cfg.SendToMic, _cfg.Monitor);
        UpdateRouteTooltips();
        MarkDirty();
    }

    private void UpdateRouteTooltips()
    {
        MicRoute.ToolTip = _cfg.SendToMic ? Loc.T("Звуки в микрофон: включено") : Loc.T("Звуки в микрофон: выключено");
        MonitorRoute.ToolTip = _cfg.Monitor ? Loc.T("Слышать самому: включено") : Loc.T("Слышать самому: выключено");
    }

    private void Seek_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SliderClick.Jump(SeekSlider, e))
        {
            _seeking = false;
            _engine.Seek(SeekSlider.Value);
            CurTime.Text = SoundItem.Format(SeekSlider.Value);
            return;
        }
        _seeking = true;
    }

    private void Seek_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_seeking) return;
        _seeking = false;
        _engine.Seek(SeekSlider.Value);
        UpdatePlayer();
    }

    private void Seek_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_seeking) CurTime.Text = SoundItem.Format(SeekSlider.Value);
    }

    private void OnTick()
    {
        if (_engine.CheckEnded()) OnEnded();
        UpdatePlayer();
        UpdatePushToTalk();
        if (_engine.AnyPlaying && !_metersRunning)
        {
            _metersRunning = true;
            _meterClock.Restart();
            CompositionTarget.Rendering += OnMetersFrame;
        }
        if (++_tick % 10 == 0) UpdateApoStatus();
        if (_tick % 60 == 0 && !_micBusy && !ApoInstaller.InstalledKeys().SetEquals(_engine.MicKeys)) _ = RefreshMicsAsync();
    }

    private bool _metersRunning;
    private readonly Stopwatch _meterClock = new();

    private void OnMetersFrame(object? sender, EventArgs e)
    {
        double dt = _meterClock.Elapsed.TotalSeconds;
        _meterClock.Restart();
        if (dt <= 0) return;
        var (mic, mon) = _engine.Peaks();
        MicMeter.Update(mic, dt);
        MonitorMeter.Update(mon, dt);
        if (!_engine.AnyPlaying && MicMeter.IsIdle && MonitorMeter.IsIdle)
        {
            CompositionTarget.Rendering -= OnMetersFrame;
            _metersRunning = false;
        }
    }

    private long _pttLastBusy;

    private void UpdatePushToTalk()
    {
        var key = Hotkey.Parse(_cfg.PttKey);
        bool busy = _cfg.PttEnabled && key != null && _engine.MicBusy;
        long now = Environment.TickCount64;
        if (busy)
        {
            _pttLastBusy = now;
            PushToTalk.Press(key!.Value);
        }
        else if (PushToTalk.IsHeld && now - _pttLastBusy > 250)
        {
            PushToTalk.Release();
        }
    }

    private void UpdatePlayer()
    {
        var clip = _engine.Current;
        if (clip == null && _current != null) SetCurrent(null);
        SyncCurrentFlags();

        if (clip == null)
        {
            _shownCurrent = null;
            NowTitle.Text = _engine.AnyPlaying ? Loc.T("Звуки поверх") : Loc.T("Ничего не играет");
            NowSub.Text = _engine.AnyPlaying ? Loc.F("Играет: {0}. Стоп выключит все", _engine.VoiceCount) : Loc.T("Двойной клик по звуку, чтобы играть");
            NowGlyph.Text = "\uE855";
            PlayPauseButton.Content = "\uF606";
            SeekSlider.IsEnabled = false;
            if (!_seeking) SeekSlider.Value = 0;
            CurTime.Text = "0:00";
            TotalTime.Text = "0:00";
            return;
        }

        NowTitle.Text = _current?.Name ?? clip.Name;
        if (_shownCurrent != _current)
        {
            _shownCurrent = _current;
            Anim.To(NowArtScale, ScaleTransform.ScaleXProperty, 1, 350, from: 0.8, ease: new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 });
            Anim.To(NowArtScale, ScaleTransform.ScaleYProperty, 1, 350, from: 0.8, ease: new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 });
            Anim.To(NowText, OpacityProperty, 1, 250, from: 0);
        }
        var sub = new List<string>();
        if (_engine.IsPaused) sub.Add(Loc.T("Пауза"));
        if (_engine.NoMic) sub.Add(Loc.T("только себе"));
        if (!string.IsNullOrEmpty(_current?.Category)) sub.Add(_current!.Category);
        int extra = _engine.VoiceCount - (_engine.IsPlaying ? 1 : 0);
        if (extra > 0) sub.Add(Loc.F("ещё {0} поверх", extra));
        NowSub.Text = sub.Count > 0 ? string.Join(" · ", sub) : Loc.T("Играет");
        NowGlyph.Text = _engine.IsPaused ? "\uF5A2" : "\uEB43";
        PlayPauseButton.Content = _engine.IsPlaying ? "\uF5A2" : "\uF606";
        SeekSlider.IsEnabled = true;
        SeekSlider.Maximum = Math.Max(0.01, clip.Seconds);
        TotalTime.Text = SoundItem.Format(clip.Seconds);
        if (!_seeking)
        {
            SeekSlider.Value = _engine.Position;
            CurTime.Text = SoundItem.Format(_engine.Position);
        }
    }

    private void LoadDevices()
    {
        FillDevices(AudioEngine.RenderDevices());
    }

    private async void LoadDevicesAndEngineAsync()
    {
        var outs = await Task.Run(AudioEngine.RenderDevices);
        FillDevices(outs);
        ApplyEngine();
        await RefreshMicsAsync();
    }

    private void FillDevices(List<AudioDevice> outs)
    {
        var wasLoading = _loading;
        _loading = true;
        MonitorDevice.ItemsSource = outs;
        var defOut = AudioEngine.DefaultDeviceId(DataFlow.Render);
        MonitorDevice.SelectedItem = outs.FirstOrDefault(d => d.Id == _cfg.MonitorDeviceId)
                                     ?? outs.FirstOrDefault(d => d.Id == defOut) ?? outs.FirstOrDefault();
        _loading = wasLoading;
    }

    private void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.MonitorDeviceId = (MonitorDevice.SelectedItem as AudioDevice)?.Id;
        MarkDirty();
        ApplyEngine();
    }

    private void ApplyEngine()
    {
        var monitorId = _cfg.MonitorDeviceId ?? (MonitorDevice.SelectedItem as AudioDevice)?.Id;
        var errors = _engine.Configure(monitorId);
        _engine.SetRouting(_cfg.SendToMic, _cfg.Monitor);
        if (errors.Count > 0) ShowStatus(Loc.T("Ошибка устройства: ") + string.Join("; ", errors));
    }

    private void Volume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MicVolumeText == null || MonitorVolumeText == null) return;
        UpdateVolumeTexts();
        if (_loading) return;
        ApplyVolumes();
        _cfg.MicVolume = Math.Round(MicVolume.Value);
        _cfg.MonitorVolume = Math.Round(MonitorVolume.Value);
        MarkDirty();
    }

    private void UpdateVolumeTexts()
    {
        MicVolumeText.Text = $"{MicVolume.Value:0}%";
        MonitorVolumeText.Text = $"{MonitorVolume.Value:0}%";
    }

    private void ApplyVolumes()
    {
        _engine.MicVolume = (float)(MicVolume.Value / 100);
        _engine.MonitorVolume = (float)(MonitorVolume.Value / 100);
    }

    private async void RefreshDevices_Click(object sender, RoutedEventArgs e)
    {
        LoadDevices();
        Setting_Changed(sender, e);
        await RefreshMicsAsync();
    }

    private async void RestartAudio_Click(object sender, RoutedEventArgs e)
    {
        RestartAudioButton.IsEnabled = false;
        ShowStatus(Loc.T("Перезапускаю Windows Audio..."));
        var (_, msg) = await ApoInstaller.RestartAudioServiceAsync();
        await Task.Delay(1500);
        LoadDevices();
        Setting_Changed(sender, e);
        await RefreshMicsAsync();
        ShowStatus(msg);
        RestartAudioButton.IsEnabled = true;
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        bool open = SettingsPane.Visibility != Visibility.Visible || SettingsPane.Opacity < 0.5;
        ShowSettings(open);
        _cfg.SettingsOpen = open && !_settingsOverlay;
        MarkDirty();
    }

    private void AppSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _cfg.MinimizeToTray = TrayToggle.IsChecked == true;
        _cfg.Overlay = OverlayToggle.IsChecked == true;
        _cfg.CheckUpdates = UpdateToggle.IsChecked == true;
        _cfg.PttEnabled = PttToggle.IsChecked == true;
        if (!_cfg.PttEnabled) PushToTalk.Release();
        bool auto = AutostartToggle.IsChecked == true;
        if (auto != Autostart.IsEnabled && !Autostart.Set(auto))
        {
            ShowStatus(Loc.T("Не удалось изменить автозапуск."));
            _loading = true;
            AutostartToggle.IsChecked = Autostart.IsEnabled;
            _loading = false;
        }
        _cfg.Autostart = Autostart.IsEnabled;
        MarkDirty();
    }


    private void OpenWizard_Click(object sender, RoutedEventArgs e) => ShowFirstRun(0);

    internal AppConfig Config => _cfg;
    internal AudioEngine Engine => _engine;
    internal bool WizardOpen => _firstRun != null;

    internal void ShowFirstRun(int page = 0)
    {
        if (_firstRun != null) return;
        if (_settingsOverlay) ShowSettings(false);
        var w = new FirstRun(this, page);
        Grid.SetRowSpan(w, 3);
        Panel.SetZIndex(w, 100);
        w.Closed += () =>
        {
            WindowRoot.Children.Remove(w);
            _firstRun = null;
            SoundsList.Focus();
        };
        _firstRun = w;
        WindowRoot.Children.Add(w);
    }

    internal void FinishFirstRun(bool autostart, bool tray)
    {
        _cfg.FirstRunDone = true;
        _cfg.MinimizeToTray = tray;
        TrayToggle.IsChecked = tray;
        if (autostart != Autostart.IsEnabled) Autostart.Set(autostart);
        AutostartToggle.IsChecked = Autostart.IsEnabled;
        _cfg.Autostart = Autostart.IsEnabled;
        SaveNow();
    }

    internal void Toast(string text) => ShowStatus(text);

    internal void SetMonitorDevice(string id)
    {
        if (MonitorDevice.ItemsSource is IEnumerable<AudioDevice> list && list.FirstOrDefault(d => d.Id == id) is { } dev)
        {
            if (!Equals(MonitorDevice.SelectedItem, dev)) MonitorDevice.SelectedItem = dev;
            return;
        }
        _cfg.MonitorDeviceId = id;
        MarkDirty();
        ApplyEngine();
    }

    internal void PlayTestSound()
    {
        if (MonitorRoute.IsChecked != true)
        {
            MonitorRoute.IsChecked = true;
            Route_Click(MonitorRoute, new RoutedEventArgs());
        }
        _engine.Play(Audio.Clip.Chime(), 0, noMic: true);
    }

    private readonly Dictionary<string, Ellipse> _micDots = new();
    private Dictionary<string, string> _micNames = new();
    private bool _micBusy;

    internal async Task RefreshMicsAsync()
    {
        var (devices, installed) = await Task.Run(() => (AudioEngine.CaptureDevices(), ApoInstaller.InstalledKeys()));
        _micNames = devices.GroupBy(d => ApoLink.KeyOf(d.Id)).ToDictionary(g => g.Key, g => g.First().Name);
        _engine.SetMics(installed);
        ApplyMicSettings();
        BuildMicList(devices, installed);
    }

    private MicOutput MicConfig(string key)
    {
        var m = _cfg.MicOutputs.FirstOrDefault(x => x.Key == key);
        if (m == null)
        {
            m = new MicOutput { Key = key };
            _cfg.MicOutputs.Add(m);
        }
        return m;
    }

    private void ApplyMicSettings() =>
        _engine.SetMicSettings(_cfg.MicOutputs.Select(m => (m.Key, m.Enabled, m.Volume / 100f)));

    private void BuildMicList(List<AudioDevice> devices, HashSet<string> installed)
    {
        MicList.Children.Clear();
        _micDots.Clear();
        if (devices.Count == 0)
        {
            MicList.Children.Add(new TextBlock { Text = Loc.T("Микрофон не найден"), Style = (Style)FindResource("Hint") });
            return;
        }
        foreach (var d in devices.OrderByDescending(d => installed.Contains(ApoLink.KeyOf(d.Id))))
        {
            var key = ApoLink.KeyOf(d.Id);
            bool on = installed.Contains(key);
            var row = new Border { Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 8) };
            row.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            var panel = new StackPanel();
            row.Child = panel;

            var head = new DockPanel();
            var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(dot, Dock.Left);
            head.Children.Add(dot);
            head.Children.Add(new TextBlock { Text = d.Name, ToolTip = d.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(head);
            _micDots[key] = dot;

            if (on)
            {
                var cfg = MicConfig(key);
                var toggle = new Wpf.Ui.Controls.ToggleSwitch { Content = Loc.T("Выводить звуки"), IsChecked = cfg.Enabled, Margin = new Thickness(0, 10, 0, 0) };
                toggle.Click += (_, _) =>
                {
                    cfg.Enabled = toggle.IsChecked == true;
                    ApplyMicSettings();
                    UpdateApoStatus();
                    MarkDirty();
                };
                panel.Children.Add(toggle);

                var volRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
                var volText = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = $"{cfg.Volume}%" };
                DockPanel.SetDock(volText, Dock.Right);
                volRow.Children.Add(volText);
                var label = new TextBlock { Text = Loc.T("Громкость"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                DockPanel.SetDock(label, Dock.Left);
                volRow.Children.Add(label);
                var slider = new Slider { Minimum = 0, Maximum = 200, Value = cfg.Volume, SmallChange = 5, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 5, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
                slider.ValueChanged += (_, _) =>
                {
                    cfg.Volume = (int)slider.Value;
                    volText.Text = $"{cfg.Volume}%";
                    ApplyMicSettings();
                    MarkDirty();
                };
                SliderClick.Attach(slider);
                volRow.Children.Add(slider);
                panel.Children.Add(volRow);

                var remove = new Wpf.Ui.Controls.Button { Content = Loc.T("Удалить APO"), Margin = new Thickness(0, 10, 0, 0) };
                remove.Click += async (_, _) => await RunMicSetup(d.Id, uninstall: true);
                panel.Children.Add(remove);
            }
            else
            {
                panel.Children.Add(new TextBlock { Text = Loc.T("APO не установлен"), FontSize = 12, Opacity = 0.7, Margin = new Thickness(16, 4, 0, 0) });
                var install = new Wpf.Ui.Controls.Button { Content = Loc.T("Установить APO"), Margin = new Thickness(0, 10, 0, 0), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary };
                install.Click += async (_, _) => await RunMicSetup(d.Id, uninstall: false);
                panel.Children.Add(install);
            }
            MicList.Children.Add(row);
        }
        UpdateApoStatus();
    }

    private async Task RunMicSetup(string deviceId, bool uninstall)
    {
        if (_micBusy) return;
        _micBusy = true;
        MicList.IsEnabled = false;
        ShowStatus(uninstall ? Loc.T("Удаляю APO...") : Loc.T("Устанавливаю APO. Подтвердите запрос Windows, звук пропадёт на пару секунд."));
        var (_, msg) = await ApoInstaller.RunAsync(deviceId, uninstall);
        await Task.Delay(1000);
        await RefreshMicsAsync();
        MicList.IsEnabled = true;
        _micBusy = false;
        ShowStatus(msg);
    }

    private void UpdateApoStatus()
    {
        foreach (var (key, dot) in _micDots)
        {
            bool installed = _engine.MicKeys.Contains(key);
            bool enabled = !installed || MicConfig(key).Enabled;
            Color c = !installed ? Color.FromRgb(0x8A, 0x8A, 0x8A)
                : !enabled ? Color.FromRgb(0xFC, 0xE1, 0x00)
                : Color.FromRgb(0x6C, 0xCB, 0x5F);
            if (dot.Fill is not SolidColorBrush b || b.Color != c) dot.Fill = new SolidColorBrush(c);
            dot.ToolTip = !installed ? Loc.T("APO не установлен")
                : !enabled ? Loc.T("APO установлен, вывод выключен")
                : _engine.IsMicActive(key) ? Loc.T("APO установлен, микрофон сейчас используется")
                : Loc.T("APO установлен");
        }
    }

    private readonly DispatcherTimer _updateTimer;
    private UpdateInfo? _update;
    private Version? _updateShown;
    private bool _updating;

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (_updating) return;
        UpdateCheckButton.IsEnabled = false;
        try
        {
            var u = await Updater.CheckAsync();
            if (u == null)
            {
                if (manual) ShowStatus(Loc.F("У вас последняя версия ({0}).", Updater.Current));
                return;
            }
            if (!manual && _updateShown == u.Version) return;
            _update = u;
            _updateShown = u.Version;
            ShowStatus(Loc.F("Доступна новая версия SoundMixer {0}.", u.Version));
            StatusAction.Content = Loc.T("Обновить");
            StatusAction.IsEnabled = true;
            StatusAction.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            if (manual) ShowStatus(Loc.F("Не удалось проверить обновления: {0}", ex.Message));
        }
        finally
        {
            UpdateCheckButton.IsEnabled = true;
        }
    }

    private void CheckUpdates_Click(object sender, RoutedEventArgs e) => _ = CheckUpdatesAsync(true);

    private async void StatusAction_Click(object sender, RoutedEventArgs e)
    {
        if (_update is not { } u || _updating) return;
        _updating = true;
        StatusAction.IsEnabled = false;
        try
        {
            var progress = new Progress<double>(f => StatusText.Text = Loc.F("Скачиваю обновление... {0}%", (int)(f * 100)));
            StatusText.Text = Loc.F("Скачиваю обновление... {0}%", 0);
            var path = await Updater.DownloadAsync(u, progress);
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (System.ComponentModel.Win32Exception)
            {
                ShowStatus(Loc.T("Обновление отменено."));
                return;
            }
            ExitApp();
        }
        catch (Exception ex)
        {
            ShowStatus(Loc.F("Не удалось скачать обновление: {0}", ex.Message));
            Updater.OpenPage(u.PageUrl);
        }
        finally
        {
            _updating = false;
        }
    }

    private void ShowStatus(string? text)
    {
        StatusAction.Visibility = Visibility.Collapsed;
        StatusText.Text = text ?? "";
        bool show = !string.IsNullOrEmpty(text);
        if (show && StatusBar.Visibility != Visibility.Visible)
        {
            StatusBar.Visibility = Visibility.Visible;
            Anim.To(StatusBar, OpacityProperty, 1, 200, from: 0);
        }
        else if (!show) StatusBar.Visibility = Visibility.Collapsed;
    }

    private void StatusClose_Click(object sender, RoutedEventArgs e) => ShowStatus(null);

    private string ActionConfig(string a) => a switch
    {
        "Stop" => _cfg.StopHotkey,
        "Pause" => _cfg.PauseHotkey,
        "Next" => _cfg.NextHotkey,
        "Prev" => _cfg.PrevHotkey,
        _ => _cfg.RandomHotkey,
    };

    private void SetActionConfig(string a, Hotkey? hk)
    {
        _actionKeys[a] = hk;
        var s = hk?.ToString() ?? "";
        switch (a)
        {
            case "Stop": _cfg.StopHotkey = s; break;
            case "Pause": _cfg.PauseHotkey = s; break;
            case "Next": _cfg.NextHotkey = s; break;
            case "Prev": _cfg.PrevHotkey = s; break;
            default: _cfg.RandomHotkey = s; break;
        }
    }

    private void UpdateActionButtons()
    {
        foreach (var (a, btn) in new[] { ("Stop", HkStop), ("Pause", HkPause), ("Next", HkNext), ("Prev", HkPrev), ("Random", HkRandom) })
            btn.Content = _actionKeys[a]?.Display ?? Loc.T("Назначить");
    }

    private void ReleaseHotkey(Hotkey hk)
    {
        foreach (var s in _sounds.Where(s => s.Hotkey == hk)) s.Hotkey = null;
        foreach (var a in Actions.Where(a => _actionKeys[a] == hk)) SetActionConfig(a, null);
        UpdateActionButtons();
    }

    private void ActionHotkey_Click(object sender, RoutedEventArgs e)
    {
        var a = (string)((FrameworkElement)sender).Tag;
        var title = a switch
        {
            "Stop" => Loc.T("Стоп"),
            "Pause" => Loc.T("Пауза / продолжить"),
            "Next" => Loc.T("Следующий звук"),
            "Prev" => Loc.T("Предыдущий звук"),
            _ => Loc.T("Случайный звук"),
        };
        CaptureHotkey(Loc.F("Клавиша «{0}»", title), _actionKeys[a], hk =>
        {
            if (hk is { } k) ReleaseHotkey(k);
            SetActionConfig(a, hk);
            UpdateActionButtons();
            MarkDirty();
        });
    }

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LanguagePick.SelectedItem is not ComboBoxItem { Tag: string lang } || lang == _cfg.Language) return;
        _cfg.Language = lang;
        MarkDirty();
        ShowStatus(Loc.T("Язык сменится после перезапуска программы."));
    }

    private void PttKey_Click(object sender, RoutedEventArgs e)
    {
        CaptureHotkey(Loc.T("Клавиша рации (push-to-talk)"), Hotkey.Parse(_cfg.PttKey), hk =>
        {
            PushToTalk.Release();
            _cfg.PttKey = hk is { } k ? new Hotkey(ModifierKeys.None, k.Key).ToString() : "";
            HkPtt.Content = Hotkey.Parse(_cfg.PttKey)?.Display ?? Loc.T("Не задана");
            if (hk != null && PttToggle.IsChecked != true) PttToggle.IsChecked = true;
            MarkDirty();
        });
    }

    private bool OnGlobalKey(Hotkey hk)
    {
        if (_dialog == DialogMode.Hotkey)
        {
            if (hk.Key == Key.Escape && hk.Modifiers == ModifierKeys.None) CloseDialog();
            else
            {
                var done = _onHotkey;
                CloseDialog();
                done?.Invoke(hk);
            }
            return true;
        }
        if (_dialog != DialogMode.None) return false;

        var action = Actions.FirstOrDefault(a => _actionKeys[a] == hk);
        switch (action)
        {
            case "Stop": Stop(); return false;
            case "Pause": TogglePause(); return false;
            case "Next": PlayNext(); return false;
            case "Prev": PlayPrev(); return false;
            case "Random": PlayRandom(); return false;
        }
        var item = _sounds.FirstOrDefault(s => s.Hotkey == hk);
        if (item != null) Play(item);
        return false;
    }

    private void CaptureHotkey(string title, Hotkey? current, Action<Hotkey?> onDone)
    {
        _dialog = DialogMode.Hotkey;
        _onHotkey = onDone;
        DialogTitle.Text = title;
        DialogText.Text = Loc.T("Нажмите сочетание клавиш. Esc для отмены.");
        DialogKeyText.Text = current?.Display ?? "...";
        DialogKeyBox.Visibility = Visibility.Visible;
        DialogInput.Visibility = Visibility.Collapsed;
        DialogOk.Visibility = Visibility.Collapsed;
        DialogClear.Visibility = current != null ? Visibility.Visible : Visibility.Collapsed;
        OpenDialogVisual();
    }

    private void AskText(string title, string text, string value, Action<string> onDone)
    {
        _dialog = DialogMode.Text;
        _onText = onDone;
        DialogTitle.Text = title;
        DialogText.Text = text;
        DialogKeyBox.Visibility = Visibility.Collapsed;
        DialogInput.Visibility = Visibility.Visible;
        DialogOk.Visibility = Visibility.Visible;
        DialogClear.Visibility = Visibility.Collapsed;
        DialogInput.Text = value;
        OpenDialogVisual();
        Dispatcher.BeginInvoke(() =>
        {
            DialogInput.Focus();
            DialogInput.SelectAll();
        }, DispatcherPriority.Input);
    }

    private void CloseDialog()
    {
        _dialog = DialogMode.None;
        _onHotkey = null;
        _onText = null;
        Anim.To(DialogOverlay, OpacityProperty, 0, 120, done: () =>
        {
            if (_dialog == DialogMode.None) DialogOverlay.Visibility = Visibility.Collapsed;
        });
    }

    private void OpenDialogVisual()
    {
        DialogOverlay.Visibility = Visibility.Visible;
        Anim.To(DialogOverlay, OpacityProperty, 1, 150, from: 0);
        Anim.To(DialogScale, ScaleTransform.ScaleXProperty, 1, 220, from: 0.94);
        Anim.To(DialogScale, ScaleTransform.ScaleYProperty, 1, 220, from: 0.94);
    }

    private void DialogOk_Click(object sender, RoutedEventArgs e)
    {
        var done = _onText;
        var text = DialogInput.Text;
        CloseDialog();
        done?.Invoke(text);
    }

    private void DialogClear_Click(object sender, RoutedEventArgs e)
    {
        var done = _onHotkey;
        CloseDialog();
        done?.Invoke(null);
    }

    private void DialogCancel_Click(object sender, RoutedEventArgs e) => CloseDialog();

    private void DialogInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) DialogOk_Click(sender, e);
        else if (e.Key == Key.Escape) CloseDialog();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_firstRun != null || _overlay != null) return;
        if (_dialog != DialogMode.None)
        {
            if (e.Key == Key.Escape)
            {
                CloseDialog();
                e.Handled = true;
            }
            return;
        }
        bool inText = Keyboard.FocusedElement is TextBox;
        if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SidebarToggle_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && inText)
        {
            SearchBox.Text = "";
            SoundsList.Focus();
            e.Handled = true;
        }
        else if (inText) return;
        else if (e.Key == Key.Space)
        {
            TogglePause();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && SoundsList.SelectedItem is SoundItem s)
        {
            Play(s);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            RemoveSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.F2)
        {
            Menu_Rename(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.E && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Menu_Edit(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Record_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _engine.Seek(_engine.Position - 5);
            e.Handled = true;
        }
        else if (e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _engine.Seek(_engine.Position + 5);
            e.Handled = true;
        }
    }

    private const double SidebarWide = 232, SidebarNarrow = 64;

    private void SidebarToggle_Click(object sender, RoutedEventArgs e)
    {
        _cfg.SidebarCollapsed = !_sidebarCollapsed;
        SetSidebar(_cfg.SidebarCollapsed, animate: true);
        MarkDirty();
    }

    private void SetSidebar(bool collapsed, bool animate)
    {
        if (collapsed == _sidebarCollapsed && Sidebar.Width is SidebarWide or SidebarNarrow) return;
        _sidebarCollapsed = collapsed;
        double to = collapsed ? SidebarNarrow : SidebarWide;
        if (animate) Anim.To(Sidebar, WidthProperty, to, 260, ease: new CubicEase { EasingMode = EasingMode.EaseInOut });
        else
        {
            Sidebar.BeginAnimation(WidthProperty, null);
            Sidebar.Width = to;
        }
        CatHeaderText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        NoCategoriesHint.Visibility = collapsed || _categories.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        AddCategoryButton.HorizontalAlignment = collapsed ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        CatHeader.Margin = collapsed ? new Thickness(4, 14, 0, 4) : new Thickness(10, 18, 0, 6);
        SidebarToggle.ToolTip = collapsed ? Loc.T("Развернуть панель (Ctrl+B)") : Loc.T("Свернуть панель (Ctrl+B)");
    }

    private void ShowSettings(bool open)
    {
        if (open)
        {
            SettingsPane.Visibility = Visibility.Visible;
            Anim.To(SettingsPane, OpacityProperty, 1, 200, from: 0);
            Anim.To(SettingsShift, TranslateTransform.XProperty, 0, 260, from: 32);
        }
        else
        {
            Anim.To(SettingsShift, TranslateTransform.XProperty, 32, 180);
            Anim.To(SettingsPane, OpacityProperty, 0, 180, done: () =>
            {
                if (SettingsPane.Opacity < 0.01) SettingsPane.Visibility = Visibility.Collapsed;
            });
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = ActualWidth;

        bool wantCollapsed = w < 1000 || _cfg.SidebarCollapsed;
        if (wantCollapsed != _sidebarCollapsed) SetSidebar(wantCollapsed, animate: IsLoaded);

        bool overlay = w < 1100;
        if (overlay != _settingsOverlay)
        {
            _settingsOverlay = overlay;
            Grid.SetColumn(SettingsPane, overlay ? 1 : 2);
            Grid.SetColumnSpan(SettingsPane, overlay ? 2 : 1);
            Panel.SetZIndex(SettingsPane, overlay ? 10 : 0);
            SettingsPane.Effect = overlay ? new DropShadowEffect { BlurRadius = 30, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black } : null;
            SettingsPane.Background = overlay
                ? (Brush)FindResource("SolidBackgroundFillColorBaseBrush")
                : (Brush)FindResource("CardBackgroundFillColorDefaultBrush");
        }

        if (w < 860)
        {
            PlayerLeftCol.Width = new GridLength(150);
            PlayerRightCol.Width = new GridLength(150);
            VolSliderCol.Width = new GridLength(100);
            VolTextCol.Width = new GridLength(0);
            NowSub.Visibility = Visibility.Collapsed;
        }
        else if (w < 1060)
        {
            PlayerLeftCol.Width = new GridLength(210);
            PlayerRightCol.Width = new GridLength(210);
            VolSliderCol.Width = new GridLength(120);
            VolTextCol.Width = new GridLength(42);
            NowSub.Visibility = Visibility.Visible;
        }
        else
        {
            PlayerLeftCol.Width = new GridLength(280);
            PlayerRightCol.Width = new GridLength(280);
            VolSliderCol.Width = new GridLength(120);
            VolTextCol.Width = new GridLength(42);
            NowSub.Visibility = Visibility.Visible;
        }
    }

    private void MainCard_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_settingsOverlay || SettingsPane.Visibility != Visibility.Visible || SettingsPane.Opacity < 0.5) return;
        if (FindParent<Border>(e.OriginalSource as DependencyObject) is { } b && IsInside(b, SettingsPane)) return;
        ShowSettings(false);
        e.Handled = true;
    }

    private static bool IsInside(DependencyObject d, DependencyObject parent)
    {
        for (var x = d; x != null; x = VisualTreeHelper.GetParent(x))
            if (x == parent) return true;
        return false;
    }

    private void SoundsList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Layout.Instance.Update(SoundsList.ActualWidth);
        double cw = MainCard.ActualWidth;
        SearchBox.Width = cw < 620 ? 130 : cw < 800 ? 180 : 240;
        AddLabel.Visibility = cw < 700 ? Visibility.Collapsed : Visibility.Visible;
        PageTitle.FontSize = cw < 620 ? 20 : 24;
    }

    private void MarkDirty()
    {
        if (_loading) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveNow()
    {
        if (WindowState == WindowState.Normal && IsVisible)
        {
            _cfg.WindowWidth = Width;
            _cfg.WindowHeight = Height;
        }
        _cfg.Sounds = _sounds.Select(s => s.ToEntry()).ToList();
        _cfg.Save();
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void PrerenderHidden()
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = -32000;
        ShowActivated = false;
        ShowInTaskbar = false;
        void Done(object? s, EventArgs e)
        {
            ContentRendered -= Done;
            Hide();
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
            Top = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
            ShowActivated = true;
            ShowInTaskbar = true;
        }
        ContentRendered += Done;
        Show();
    }

    public void TrayStop() => Stop();

    private bool _resizeHook;

    private void InstallResizeHook()
    {
        if (_resizeHook || System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle) is not { } src) return;
        _resizeHook = true;
        src.AddHook(TopEdgeHitTest);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    private IntPtr TopEdgeHitTest(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_NCHITTEST = 0x84, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14;
        if (msg != WM_NCHITTEST || WindowState != WindowState.Normal || !GetWindowRect(hwnd, out var r)) return IntPtr.Zero;
        long lp = lParam.ToInt64();
        int x = (short)(lp & 0xFFFF), y = (short)((lp >> 16) & 0xFFFF);
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int edge = (int)Math.Ceiling(6 * scale), corner = (int)Math.Ceiling(16 * scale);
        if (y < r.Top || y >= r.Top + edge || x < r.Left || x >= r.Right) return IntPtr.Zero;
        handled = true;
        if (x < r.Left + corner) return HTTOPLEFT;
        if (x >= r.Right - corner) return HTTOPRIGHT;
        return HTTOP;
    }

    public void ExitApp()
    {
        _exiting = true;
        Close();
    }

    private void ListenForSecondInstance()
    {
        var ev = new EventWaitHandle(false, EventResetMode.AutoReset, App.ShowEventName);
        var t = new Thread(() =>
        {
            while (ev.WaitOne())
                Dispatcher.BeginInvoke(ShowFromTray);
        })
        { IsBackground = true, Name = "SecondInstance" };
        t.Start();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_exiting && _cfg.MinimizeToTray)
        {
            e.Cancel = true;
            SaveNow();
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _tray?.Balloon(Loc.T("SoundMixer работает в трее"), Loc.T("Горячие клавиши продолжают работать. Чтобы выйти, нажмите по значку правой кнопкой."));
            }
            return;
        }
        SaveNow();
        _timer.Stop();
        _hook.Dispose();
        PushToTalk.Release();
        _engine.Dispose();
        _tray?.Dispose();
        Application.Current.Shutdown();
    }
}
