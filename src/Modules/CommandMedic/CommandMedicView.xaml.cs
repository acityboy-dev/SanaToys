using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SanaToys.CommandMedic;

public partial class CommandMedicView : UserControl
{
    private readonly ObservableCollection<CommandFinding> _findings = [];
    private CancellationTokenSource? _operation;

    public CommandMedicView()
    {
        InitializeComponent();
        ResultsGrid.ItemsSource = _findings;
        ResultsGrid.SelectionChanged += (_, _) => UpdateSelectionState();
        CommandBox.TextChanged += (_, _) => UpdateInputMetrics();
        Unloaded += (_, _) => _operation?.Cancel();
        CommandBox.PreviewKeyDown += OnCommandBoxKeyDown;

        UpdateInputMetrics();
        UpdateEmptyState("분석 결과가 여기에 표시됩니다", "PowerShell 명령을 붙여넣고 ‘명령 분석’을 선택하세요");
        UpdateSelectionState();
    }

    private async void OnAnalyze(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(CommandBox.Text))
        {
            SetStatus("분석할 PowerShell 명령을 입력해 주세요.", brushKey: "B.Warn");
            SummaryText.Text = "입력을 기다리는 중";
            return;
        }

        _operation?.Cancel();
        _operation = new CancellationTokenSource();
        var token = _operation.Token;
        AnalyzeButton.IsEnabled = false;
        InstallButton.IsEnabled = false;
        _findings.Clear();
        EmptyState.Visibility = Visibility.Collapsed;
        UpdateSelectionState();

        try
        {
            SetStatus("PowerShell 구문과 명령 카탈로그를 분석하는 중입니다.", busy: true, brushKey: "B.Accent");
            SummaryText.Text = "명령 추출 중";
            foreach (var finding in await CommandAnalyzer.AnalyzeAsync(CommandBox.Text, token))
                _findings.Add(finding);
            if (_findings.Count == 0)
            {
                SetStatus("실행 명령으로 해석되는 항목을 찾지 못했습니다.", brushKey: "B.Warn");
                SummaryText.Text = "명령 0개";
                UpdateEmptyState("실행 명령이 발견되지 않았습니다", "PowerShell 문법을 확인하고 다시 분석해 보세요");
                return;
            }

            var unresolved = _findings.Where(f => f.Availability == CommandAvailability.Missing && f.PackageId is null).Take(6).ToArray();
            SetStatus(unresolved.Length == 0
                ? "명령 분류가 완료되었습니다."
                : $"winget 패키지 후보를 검색하는 중입니다 · 0/{unresolved.Length}",
                busy: unresolved.Length > 0, brushKey: "B.Accent");
            for (int i = 0; i < unresolved.Length; i++)
            {
                var result = await WingetClient.SearchAsync(unresolved[i].Command, token);
                if (result is not null)
                {
                    unresolved[i].PackageName = result.Name;
                    unresolved[i].PackageId = result.Id;
                }
                ResultsGrid.Items.Refresh();
                SetStatus($"winget 패키지 후보를 검색하는 중입니다 · {i + 1}/{unresolved.Length}",
                    busy: true, brushKey: "B.Accent");
            }
            var ready = _findings.Count(f => f.Availability == CommandAvailability.Available);
            var withPackage = _findings.Count(f => f.PackageId is not null);
            var missing = _findings.Count(f => f.Availability == CommandAvailability.Missing && f.PackageId is null);
            SummaryText.Text = $"전체 {_findings.Count} · 사용 가능 {ready} · 설치 후보 {withPackage} · 미확인 {missing}";
            SetStatus("분석이 완료되었습니다.", brushKey: missing > 0 ? "B.Warn" : "B.Ok");
            UpdateEmptyState();
            UpdateSelectionState();
        }
        catch (OperationCanceledException) { SetStatus("분석 작업을 취소했습니다."); }
        catch (Exception ex) { SetStatus($"분석 오류 · {ex.Message}", brushKey: "B.Bad"); }
        finally
        {
            AnalyzeButton.IsEnabled = true;
            BusyIndicator.Visibility = Visibility.Collapsed;
            UpdateEmptyState();
        }
    }

    private async void OnInstall(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is not CommandFinding { PackageId: not null } finding) return;
        var answer = MessageBox.Show(Window.GetWindow(this),
            $"다음 패키지를 winget으로 설치할까요?\n\n{finding.PackageName ?? finding.Command}\n{finding.PackageId}\n\n붙여넣은 명령은 실행되지 않습니다.",
            "패키지 설치 확인", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        _operation?.Cancel();
        _operation = new CancellationTokenSource();
        AnalyzeButton.IsEnabled = false;
        InstallButton.IsEnabled = false;
        SetStatus($"winget으로 {finding.PackageId} 패키지를 설치하는 중입니다.", busy: true, brushKey: "B.Accent");
        try
        {
            var result = await WingetClient.InstallAsync(finding.PackageId, _operation.Token);
            if (result.ExitCode == 0)
                SetStatus($"설치가 완료되었습니다 · {finding.PackageId}", brushKey: "B.Ok");
            else
                SetStatus($"설치 실패 (exit {result.ExitCode}) · {LastUsefulLine(result.Output)}", brushKey: "B.Bad");
        }
        catch (OperationCanceledException) { SetStatus("패키지 설치를 취소했습니다."); }
        catch (Exception ex) { SetStatus($"설치 오류 · {ex.Message}", brushKey: "B.Bad"); }
        finally
        {
            BusyIndicator.Visibility = Visibility.Collapsed;
            AnalyzeButton.IsEnabled = true;
            UpdateSelectionState();
        }
    }

    private static string LastUsefulLine(string text) => text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? "winget 오류";
    private void OnPaste(object sender, RoutedEventArgs e)
    {
        if (Clipboard.ContainsText()) CommandBox.Text = Clipboard.GetText();
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        _operation?.Cancel();
        CommandBox.Clear();
        _findings.Clear();
        SetStatus("분석 대기 중");
        SummaryText.Text = "아직 분석하지 않았습니다";
        UpdateEmptyState("분석 결과가 여기에 표시됩니다", "PowerShell 명령을 붙여넣고 ‘명령 분석’을 선택하세요");
        UpdateSelectionState();
    }

    private void UpdateSelectionState()
    {
        if (ResultsGrid.SelectedItem is CommandFinding { PackageId: not null, PackageName: not null and not "" } finding)
        {
            InstallButton.IsEnabled = true;
            SelectionText.Text = $"{finding.Command}에 추천됨 · {finding.PackageName} ({finding.PackageId})";
            InstallButton.Content = "선택한 패키지 설치";
        }
        else if (ResultsGrid.SelectedItem is CommandFinding { PackageId: not null, PackageName: null } packageFinding)
        {
            InstallButton.IsEnabled = true;
            SelectionText.Text = $"{packageFinding.Command}에 추천됨 · {packageFinding.PackageId}";
            InstallButton.Content = "선택한 패키지 설치";
        }
        else
        {
            InstallButton.IsEnabled = false;
            InstallButton.Content = "선택한 패키지 설치";
            SelectionText.Text = _findings.Count == 0
                ? "설치할 패키지를 포함한 결과 행을 선택하세요"
                : "설치 후보가 있는 결과 행을 선택하면 설치할 수 있습니다";
        }
    }

    private void UpdateInputMetrics()
    {
        int lineCount = string.IsNullOrWhiteSpace(CommandBox.Text) ? 0 :
            CommandBox.Text.Replace("\r", "").Split('\n').Length;
        InputMetrics.Text = $"{lineCount}줄 · {CommandBox.Text.Length}자";
        AnalyzeButton.Content = "명령 분석";
    }

    private void SetStatus(string text, bool busy = false, string brushKey = "B.TextFaint")
    {
        StatusText.Text = text;
        BusyIndicator.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StatusDot.Fill = (Brush)FindResource(brushKey);
    }

    private void UpdateEmptyState(string? title = null, string? description = null)
    {
        EmptyState.Visibility = _findings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (title is not null) EmptyTitle.Text = title;
        if (description is not null) EmptyDescription.Text = description;
    }

    private void OnCommandBoxKeyDown(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control && e.Key == Key.Enter)
        {
            e.Handled = true;
            OnAnalyze(sender, new RoutedEventArgs());
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            OnClear(sender, new RoutedEventArgs());
        }
    }
}
