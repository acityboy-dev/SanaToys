using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SanaToys.ContextMenuCleaner;

public partial class ContextMenuCleanerView : UserControl
{
    readonly ObservableCollection<MenuItemGroup> _visibleMenus = [];
    readonly ObservableCollection<MenuItemGroup> _hiddenMenus = [];
    readonly List<ContextMenuEntry> _entries = [];
    CancellationTokenSource? _scan;
    bool _loadedOnce;
    string _location = "Explorer";

    public ContextMenuCleanerView()
    {
        InitializeComponent();
        VisibleMenuList.ItemsSource = _visibleMenus;
        HiddenMenuList.ItemsSource = _hiddenMenus;
        Loaded += async (_, _) =>
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            await RefreshAsync();
        };
        Unloaded += (_, _) => _scan?.Cancel();
    }

    async void OnRefresh(object sender, RoutedEventArgs e) => await RefreshAsync();

    async Task RefreshAsync()
    {
        _scan?.Cancel();
        _scan = new CancellationTokenSource();
        SetStatus("실제 우클릭 메뉴를 검색하는 중…", "B.Accent");
        try
        {
            IReadOnlyList<ContextMenuEntry> items = await ContextMenuCatalog.ScanAsync(_scan.Token);
            _entries.Clear();
            _entries.AddRange(items);
            RebuildLists();
            SetStatus($"검색 완료 · {_entries.Count}개 등록에서 메뉴 이름을 정리했습니다", "B.Ok");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _entries.Clear();
            RebuildLists();
            VisibleEmptyDescription.Text = ex.Message;
            SetStatus("우클릭 메뉴를 읽지 못했습니다", "B.Bad");
        }
    }

    void OnLocationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, LocationTabs)) return;
        if (LocationTabs.SelectedItem is TabItem { Tag: string location }) _location = location;
        ClearMarks();
        RebuildLists();
    }

    void OnFilterChanged(object sender, RoutedEventArgs e) => RebuildLists();

    void RebuildLists()
    {
        if (!IsInitialized) return;
        string query = SearchBox.Text.Trim();
        IEnumerable<ContextMenuEntry> filtered = _entries
            .Where(entry => !IsOpaqueIdentifier(entry.Name))
            .Where(MatchesLocation)
            .Where(entry => ThirdPartyOnlyBox.IsChecked != true || !entry.IsMicrosoft)
            .Where(entry => MatchesQuery(entry, query));

        ReplaceGroups(_visibleMenus, CreateGroups(filtered.Where(entry => entry.Enabled)));
        ReplaceGroups(_hiddenMenus, CreateGroups(filtered.Where(entry => !entry.Enabled)));

        VisibleCountText.Text = _visibleMenus.Count.ToString();
        HiddenCountText.Text = _hiddenMenus.Count.ToString();
        VisibleEmptyState.Visibility = _visibleMenus.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HiddenEmptyState.Visibility = _hiddenMenus.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        VisibleEmptyDescription.Text = _entries.Count == 0
            ? "등록된 우클릭 메뉴를 찾지 못했습니다"
            : "현재 위치와 검색 조건에 보이는 메뉴가 없습니다";
        PreviewTitle.Text = LocationTitle(_location);
        UpdateSelectionButton();
    }

    static IEnumerable<MenuItemGroup> CreateGroups(IEnumerable<ContextMenuEntry> entries) =>
        entries.GroupBy(entry => $"{entry.Name}\u001f{entry.Publisher}\u001f{entry.Kind}", StringComparer.CurrentCultureIgnoreCase)
            .Select(group => new MenuItemGroup(group))
            .OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase);

    static void ReplaceGroups(ObservableCollection<MenuItemGroup> target, IEnumerable<MenuItemGroup> source)
    {
        target.Clear();
        foreach (MenuItemGroup group in source) target.Add(group);
    }

    static bool IsOpaqueIdentifier(string name)
    {
        string value = name.Trim();
        return Guid.TryParse(value, out _)
            || (value.StartsWith('{') && value.EndsWith('}'));
    }

    bool MatchesLocation(ContextMenuEntry entry)
    {
        string scope = entry.AppliesTo;
        return _location switch
        {
            "Explorer" => scope.Contains("파일", StringComparison.CurrentCultureIgnoreCase)
                || scope.Contains("폴더", StringComparison.CurrentCultureIgnoreCase)
                || scope.Contains("드라이브", StringComparison.CurrentCultureIgnoreCase),
            "Apps" => !entry.IsMicrosoft,
            "Desktop" => scope.Contains("바탕 화면", StringComparison.CurrentCultureIgnoreCase)
                || scope.Contains("폴더 배경", StringComparison.CurrentCultureIgnoreCase),
            "Drive" => scope.Contains("드라이브", StringComparison.CurrentCultureIgnoreCase),
            _ => true
        };
    }

    static bool MatchesQuery(ContextMenuEntry entry, string query)
    {
        if (query.Length == 0) return true;
        return new[] { entry.Name, entry.Publisher, entry.AppliesTo, entry.Detail,
                entry.RegistryLocation, entry.KindLabel }
            .Any(text => text.Contains(query, StringComparison.CurrentCultureIgnoreCase));
    }

    static string LocationTitle(string location) => location switch
    {
        "Apps" => "앱이 추가한 메뉴",
        "Desktop" => "바탕 화면 메뉴",
        "Drive" => "드라이브 메뉴",
        "All" => "전체 컨텍스트 메뉴",
        _ => "탐색기 메뉴"
    };

    void OnMenuMarkChanged(object sender, RoutedEventArgs e) => UpdateSelectionButton();

    void UpdateSelectionButton()
    {
        int count = _visibleMenus.Count(group => group.Marked);
        HideSelectedButton.IsEnabled = count > 0;
        HideSelectedButton.Content = count == 0 ? "선택 메뉴 숨기기" : $"선택 메뉴 숨기기 ({count})";
    }

    void ClearMarks()
    {
        foreach (MenuItemGroup group in _visibleMenus) group.Marked = false;
    }

    void OnMenuRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MenuItemGroup group }) return;
        ShowDetails(group);
    }

    void ShowDetails(MenuItemGroup group)
    {
        SelectedMenuName.Text = group.Name;
        SelectedMenuDetail.Text = $"{group.Publisher} · {group.KindLabel}\n{group.AppliesTo} · 제어 범위: {group.ControlScopeLabel}\n{string.Join("\n", group.Entries.Select(entry => entry.RegistryLocation).Distinct())}";
    }

    async void OnHideSelected(object sender, RoutedEventArgs e)
    {
        MenuItemGroup[] selected = _visibleMenus.Where(group => group.Marked).ToArray();
        if (selected.Length == 0) return;
        if (selected.Any(group => group.UsesGlobalClsidBlock))
        {
            MessageBoxResult answer = MessageBox.Show(Window.GetWindow(this),
                "선택한 메뉴 중 셸 확장 또는 앱 패키지 메뉴가 있습니다. 이 형식은 Windows의 CLSID 차단 방식 때문에 동일 확장이 등록된 다른 위치에서도 함께 숨겨질 수 있습니다. 계속할까요?",
                "전역 메뉴 차단", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) return;
        }
        HideSelectedButton.IsEnabled = false;
        SetStatus($"선택한 메뉴 {selected.Length}개를 숨기는 중…", "B.Accent");
        List<string> failures = [];
        foreach (MenuItemGroup group in selected)
        {
            foreach (ContextMenuEntry entry in group.Entries)
            {
                ContextMenuUpdateResult result = await ContextMenuCatalog.SetEnabledAsync(entry, false);
                if (result.Success) entry.Enabled = false;
                else failures.Add($"{group.Name}: {result.Message}");
            }
        }
        RebuildLists();
        if (failures.Count == 0)
            SetStatus($"{selected.Length}개 메뉴를 숨겼습니다 · Explorer 재시작 후 완전히 반영됩니다", "B.Ok");
        else
            ReportFailures(failures);
    }

    async void OnRestoreEntry(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MenuItemGroup group } button) return;
        button.IsEnabled = false;
        SetStatus($"{group.Name} 메뉴를 복원하는 중…", "B.Accent");
        List<string> failures = [];
        foreach (ContextMenuEntry entry in group.Entries)
        {
            ContextMenuUpdateResult result = await ContextMenuCatalog.SetEnabledAsync(entry, true);
            if (result.Success) entry.Enabled = true;
            else failures.Add(result.Message);
        }
        RebuildLists();
        if (failures.Count == 0)
            SetStatus($"{group.Name} 메뉴를 복원했습니다 · Explorer 재시작 후 완전히 반영됩니다", "B.Ok");
        else
            ReportFailures(failures);
    }

    void ReportFailures(IReadOnlyCollection<string> failures)
    {
        string message = string.Join("\n", failures.Distinct());
        SetStatus("일부 메뉴를 변경하지 못했습니다", "B.Bad");
        MessageBox.Show(Window.GetWindow(this), message, "Context Menu Cleaner",
            MessageBoxButton.OK, MessageBoxImage.Error);
    }

    async void OnRestartExplorer(object sender, RoutedEventArgs e)
    {
        MessageBoxResult answer = MessageBox.Show(Window.GetWindow(this),
            "Explorer를 다시 시작하면 작업 표시줄과 바탕 화면이 잠시 사라졌다 돌아옵니다. 계속할까요?",
            "Explorer 다시 시작", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        SetStatus("Explorer를 다시 시작하는 중…", "B.Accent");
        try
        {
            foreach (Process process in Process.GetProcessesByName("explorer")) process.Kill();
            await Task.Delay(1100);
            if (Process.GetProcessesByName("explorer").Length == 0)
            {
                string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
            }
            SetStatus("Explorer를 다시 시작했습니다", "B.Ok");
        }
        catch (Exception ex)
        {
            SetStatus("Explorer를 다시 시작하지 못했습니다 · " + ex.Message, "B.Bad");
        }
    }

    void SetStatus(string text, string brushKey)
    {
        StatusText.Text = text;
        StatusDot.Fill = (Brush)FindResource(brushKey);
    }
}

public sealed class MenuItemGroup : INotifyPropertyChanged
{
    bool _marked;

    public MenuItemGroup(IEnumerable<ContextMenuEntry> entries)
    {
        Entries = entries.ToArray();
        ContextMenuEntry first = Entries[0];
        Name = first.Name;
        Publisher = first.Publisher;
        KindLabel = first.KindLabel;
        AppliesTo = string.Join(" · ", Entries.SelectMany(entry => entry.AppliesTo.Split(" · ", StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.CurrentCultureIgnoreCase));
    }

    public IReadOnlyList<ContextMenuEntry> Entries { get; }
    public string Name { get; }
    public string Publisher { get; }
    public string KindLabel { get; }
    public string AppliesTo { get; }
    public bool UsesGlobalClsidBlock => Entries.Any(entry => entry.UsesGlobalClsidBlock);
    public string ControlScopeLabel => UsesGlobalClsidBlock ? "동일 CLSID의 모든 위치" : "선택한 위치만";
    public bool Marked
    {
        get => _marked;
        set
        {
            if (_marked == value) return;
            _marked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Marked)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
