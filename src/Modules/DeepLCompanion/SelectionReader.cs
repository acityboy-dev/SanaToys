using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace DeepLCompanion;

/// <summary>UI 오토메이션으로 포커스된 컨트롤의 실제 선택 텍스트를 조회한다.</summary>
public static class SelectionReader
{
    public enum State
    {
        HasText,        // 선택된 텍스트가 실제로 있음
        EmptySelection, // 텍스트 컨트롤이지만 선택이 비어 있음
        Unknown,        // UIA 미지원(게임 등) → 판단 불가
    }

    const int MaxLength = 4000;

    /// <summary>백그라운드 스레드에서 호출할 것. 훅 콜백에서 직접 부르면 입력이 밀린다.</summary>
    public static (State State, string? Text) Query()
    {
        try
        {
            var el = AutomationElement.FocusedElement;
            if (el == null) return (State.Unknown, null);

            if (el.TryGetCurrentPattern(TextPattern.Pattern, out object? pat) && pat is TextPattern tp)
            {
                TextPatternRange[]? ranges = null;
                try { ranges = tp.GetSelection(); } catch { }
                if (ranges is { Length: > 0 })
                {
                    string text = string.Concat(ranges.Select(r =>
                    {
                        try { return r.GetText(MaxLength) ?? ""; } catch { return ""; }
                    }));
                    if (!string.IsNullOrWhiteSpace(text)) return (State.HasText, text);
                }
                return (State.EmptySelection, null);
            }

            return (State.Unknown, null);
        }
        catch
        {
            return (State.Unknown, null);
        }
    }

    /// <summary>화면 좌표의 UI 요소가 텍스트 성격인지 확인 (허공/빈 패널 드래그 오탐 차단용).
    /// Chromium 계열(Electron 포함)은 접근성 트리가 기본 비활성이라 첫 UIA 조회는 빈 Pane만 보이지만,
    /// 그 조회 자체가 접근성 활성화 트리거가 되므로 잠시 기다렸다 재시도하면 실제 텍스트 요소가 보인다.
    /// 백그라운드 스레드에서 호출할 것 (재시도 대기 포함).</summary>
    public static bool IsTextLikeAt(System.Drawing.Point pt)
    {
        int attempts = IsChromiumWindowAt(pt) ? 4 : 1;
        for (int i = 0; i < attempts; i++)
        {
            if (i > 0) Thread.Sleep(150); // 접근성 트리 구축 대기
            try
            {
                if (IsTextLike(AutomationElement.FromPoint(new System.Windows.Point(pt.X, pt.Y))))
                    return true;
            }
            catch { }
        }
        return false;
    }

    static bool IsChromiumWindowAt(System.Drawing.Point pt)
    {
        try
        {
            IntPtr h = WindowFromPoint(new POINT { x = pt.X, y = pt.Y });
            if (h == IntPtr.Zero) return false;
            IntPtr root = GetAncestor(h, GA_ROOT);
            var sb = new System.Text.StringBuilder(64);
            if (GetClassName(root == IntPtr.Zero ? h : root, sb, sb.Capacity) == 0) return false;
            return sb.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    const uint GA_ROOT = 2;
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct POINT { public int x; public int y; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT pt);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder lpClassName, int nMaxCount);

    /// <summary>포커스된 요소가 텍스트 성격인지 확인 (Ctrl+A 제스처용).</summary>
    public static bool IsFocusTextLike()
    {
        try { return IsTextLike(AutomationElement.FocusedElement); }
        catch { return false; }
    }

    static bool IsTextLike(AutomationElement? el)
    {
        // 지점 요소 "자신"이 Text/Edit일 때만 인정한다.
        // - Document/"TextPattern 보유" 허용 → 브라우저/Electron은 페이지 조상이 항상 걸려 빈 곳도 통과 (제거됨)
        // - 부모 걷기 허용 → 문단 사이 여백의 히트테스트가 텍스트 컨테이너에 걸려 빈 곳도 통과 (제거됨)
        // 실제 글자 위에서 시작한 드래그는 거의 항상 뭔가 선택되므로 이 경우만 허용하면 오탐이 없다.
        // (TextPattern이 온전한 앱은 어차피 Query()의 HasText/EmptySelection에서 정확히 처리된다.)
        if (el == null) return false;
        try
        {
            var ct = el.Current.ControlType;
            return ct == ControlType.Edit || ct == ControlType.Text;
        }
        catch { return false; }
    }
}
