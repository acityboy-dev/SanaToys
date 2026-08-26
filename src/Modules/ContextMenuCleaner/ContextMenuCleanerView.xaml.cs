using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace SanaToys.ContextMenuCleaner;

public partial class ContextMenuCleanerView : UserControl
{
    readonly ObservableCollection<ContextMenuEntry> _entries = [];
    ICollectionView? _view;
    CancellationTokenSource? _scan;
    bool _loadedOnce;

    public ContextMenuCleanerView()
    {
        InitializeComponent();
        EntriesGrid.ItemsSource = _entries;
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
        EmptyState.Visibility = Visibility.Visible;
        EmptyDescription.Text = "Windows 셸 등록 정보를 읽고 있습니다";
        SetStatus("우클릭 메뉴 항목을 검색하는 중…", "B.Accent");
        try
        {
            IReadOnlyList<ContextMenuEntry> items = await ContextMenuCatalog.ScanAsync(_scan.Token);
            _entries.Clear();
            foreach (ContextMenuEntry item in items) _entries.Add(item);
            _view = CollectionViewSource.GetDefaultView(_entries);
            _view.Filter = MatchesFilter;
            _view.Refresh();
            UpdateMetrics();
            UpdateEmptyState();
            SetStatus($"검색 완료 · {_entries.Count}개 등록 항목", "B.Ok");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _entries.Clear();
            EmptyState.Visibility = Visibility.Visible;
            EmptyDescription.Text = ex.Message;
            SetStatus("우클릭 메뉴를 읽지 못했습니다", "B.Bad");
        }
    }

    void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (_view is null) return;
        _view.Refresh();
        UpdateMetrics();
        UpdateEmptyState();
    }

    bool MatchesFilter(object value)
    {
        if (value is not ContextMenuEntry entry) return false;
        if (ThirdPartyOnlyBox.IsChecked == true && entry.IsMicrosoft) return false;
        string query = SearchBox.Text.Trim();
        if (query.Length == 0) return true;
        return new[] { entry.Name, entry.Publisher, entry.AppliesTo, entry.Detail,
                entry.RegistryLocation, entry.KindLabel }
            .Any(text => text.Contains(query, StringComparison.CurrentCultureIgnoreCase));
    }

    async void OnEntryToggle(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: ContextMenuEntry entry } toggle) return;
        bool requested = entry.Enabled;
        bool previous = !requested;
        toggle.IsEnabled = false;
        SetStatus($"{entry.Name} 항목을 {(requested ? "켜는" : "끄는")} 중…", "B.Accent");
        try
        {
            ContextMenuUpdateResult result = await ContextMenuCatalog.SetEnabledAsync(entry, requested);
            if (!result.Success)
            {
                entry.Enabled = previous;
                SetStatus(result.Message, "B.Bad");
                MessageBox.Show(Window.GetWindow(this), result.Message, "Context Menu Cleaner",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            UpdateMetrics();
            SetStatus($"{entry.Name} · {(requested ? "켜짐" : "꺼짐")} · 새 Explorer 창부터 적용됩니다", "B.Ok");
        }
        catch (Exception ex)
        {
            entry.Enabled = previous;
            SetStatus("변경 실패 · " + ex.Message, "B.Bad");
        }
        finally { toggle.IsEnabled = true; }
    }

    void UpdateMetrics()
    {
        int visible = _view?.Cast<object>().Count() ?? 0;
        TotalCountText.Text = visible.ToString();
        ThirdPartyCountText.Text = _entries.Count(e => !e.IsMicrosoft).ToString();
        DisabledCountText.Text = _entries.Count(e => !e.Enabled).ToString();
    }

    void UpdateEmptyState()
    {
        bool empty = (_view?.IsEmpty ?? true);
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty) EmptyDescription.Text = _entries.Count == 0
            ? "등록된 우클릭 메뉴 항목을 찾지 못했습니다"
            : "현재 검색 및 필터 조건과 일치하는 항목이 없습니다";
    }

    void SetStatus(string text, string brushKey)
    {
        StatusText.Text = text;
        StatusDot.Fill = (Brush)FindResource(brushKey);
    }
}
