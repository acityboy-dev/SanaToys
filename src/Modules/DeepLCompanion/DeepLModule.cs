using System.Runtime.InteropServices;

namespace DeepLCompanion;

/// <summary>
/// Host-owned DeepL feature module. The original windows, hooks and interactions are
/// preserved; tray, startup and process lifetime intentionally belong to SanaToys.
/// </summary>
public sealed class DeepLModule : IDisposable
{
    readonly MouseHook _mouseHook;
    readonly KeyboardHook _keyboardHook;
    readonly SelectionPopup _popup = new();
    readonly CompanionForm _companion = new();
    bool _mouseDown, _dragging, _isDoubleClick, _armed, _disposed;
    Point _downPoint, _menuPoint, _lastDownPoint;
    int _lastDownTick;
    volatile int _selectionGeneration;
    SelectionReader.State _selectionState = SelectionReader.State.Unknown;
    string? _selectionText;
    const int DragThreshold = 8;
    const int VkMenu = 0x12;

    public event Action<string, string, ToolTipIcon>? NotificationRequested;

    public DeepLModule()
    {
        _popup.TranslateClicked += OnTranslateClicked;
        _mouseHook = new MouseHook();
        _mouseHook.MouseEvent += OnMouse;
        _keyboardHook = new KeyboardHook();
        _keyboardHook.SelectAllPressed += () => { _armed = true; QuerySelectionAsync(null); };
        _companion.Prewarm();
        _ = _popup.Handle;
    }

    public void ShowWindow() => _companion.ShowEmpty();

    void OnMouse(int message, Point point, ref bool handled)
    {
        bool overOurs = IsOverOurWindows(point);
        switch (message)
        {
            case MouseHook.WM_LBUTTONDOWN:
                if (_popup.Visible && !_popup.Bounds.Contains(point)) _popup.HideMenu();
                if (overOurs) { _mouseDown = false; break; }
                int now = Environment.TickCount;
                _isDoubleClick = now - _lastDownTick <= SystemInformation.DoubleClickTime
                    && Math.Abs(point.X - _lastDownPoint.X) <= 6
                    && Math.Abs(point.Y - _lastDownPoint.Y) <= 6;
                _lastDownTick = now;
                _lastDownPoint = point;
                _mouseDown = true;
                _dragging = false;
                _downPoint = point;
                _armed = false;
                ResetSelectionState();
                break;
            case MouseHook.WM_MOUSEMOVE:
                if (_mouseDown && !_dragging &&
                    (Math.Abs(point.X - _downPoint.X) > DragThreshold || Math.Abs(point.Y - _downPoint.Y) > DragThreshold))
                    _dragging = true;
                break;
            case MouseHook.WM_LBUTTONUP:
                if (_mouseDown && !overOurs && (_dragging || _isDoubleClick))
                {
                    _armed = true;
                    QuerySelectionAsync(_downPoint);
                }
                _mouseDown = false;
                break;
            case MouseHook.WM_RBUTTONDOWN:
                if (_popup.Visible && !_popup.Bounds.Contains(point)) _popup.HideMenu();
                if (!overOurs && IsAltDown()) handled = true;
                break;
            case MouseHook.WM_RBUTTONUP:
                if (!overOurs && IsAltDown())
                {
                    handled = true;
                    if (_armed || _selectionState == SelectionReader.State.HasText)
                    {
                        _armed = false;
                        _menuPoint = point;
                        _popup.ShowAt(point);
                    }
                }
                break;
        }
    }

    bool IsOverOurWindows(Point point) =>
        (_popup.Visible && _popup.Bounds.Contains(point)) ||
        (_companion.Visible && _companion.Bounds.Contains(point));
    static bool IsAltDown() => (GetAsyncKeyState(VkMenu) & 0x8000) != 0;

    void ResetSelectionState()
    {
        _selectionGeneration++;
        _selectionState = SelectionReader.State.Unknown;
        _selectionText = null;
    }

    void QuerySelectionAsync(Point? gesturePoint)
    {
        int generation = ++_selectionGeneration;
        _selectionState = SelectionReader.State.Unknown;
        _selectionText = null;
        Task.Run(() =>
        {
            var (state, text) = SelectionReader.Query();
            if (state == SelectionReader.State.Unknown)
            {
                bool textLike = gesturePoint.HasValue
                    ? SelectionReader.IsTextLikeAt(gesturePoint.Value)
                    : SelectionReader.IsFocusTextLike();
                if (!textLike) state = SelectionReader.State.EmptySelection;
            }
            if (_selectionGeneration == generation)
            {
                _selectionText = text;
                _selectionState = state;
            }
        });
    }

    async void OnTranslateClicked()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(_selectionText))
            {
                _companion.ShowTranslate(_selectionText, _menuPoint);
                return;
            }
            uint before = GetClipboardSequenceNumber();
            string? oldClipboard = TryGetClipboardText();
            SendCtrlC();
            string? text = null;
            for (int i = 0; i < 14; i++)
            {
                await Task.Delay(50);
                if (GetClipboardSequenceNumber() != before) { text = TryGetClipboardText(); break; }
            }
            text ??= TryGetClipboardText();
            if (string.IsNullOrWhiteSpace(text))
            {
                Notify("DeepL Companion", "선택한 텍스트를 가져오지 못했습니다. 텍스트를 선택한 상태에서 다시 시도해 주세요.", ToolTipIcon.Warning);
                return;
            }
            if (!string.IsNullOrEmpty(oldClipboard) && oldClipboard != text)
                try { Clipboard.SetText(oldClipboard); } catch { }
            _companion.ShowTranslate(text, _menuPoint);
        }
        catch (Exception ex) { Notify("DeepL Companion", "오류: " + ex.Message, ToolTipIcon.Error); }
    }

    void Notify(string title, string message, ToolTipIcon icon) => NotificationRequested?.Invoke(title, message, icon);
    static string? TryGetClipboardText()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch { return null; }
    }
    static void SendCtrlC()
    {
        INPUT[] inputs = [Key(VkMenu, true), Key(0x11, false), Key(0x43, false), Key(0x43, true), Key(0x11, true)];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }
    static INPUT Key(int key, bool up) => new()
    {
        type = 1,
        union = new InputUnion { keyboard = new KEYBDINPUT { virtualKey = (ushort)key, flags = up ? 2u : 0u } },
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _keyboardHook.Dispose();
        _mouseHook.Dispose();
        _popup.Dispose();
        _companion.ForceClose();
    }

    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public InputUnion union; }
    [StructLayout(LayoutKind.Explicit)] struct InputUnion { [FieldOffset(0)] public KEYBDINPUT keyboard; }
    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT
    {
        public ushort virtualKey, scanCode;
        public uint flags, time;
        public IntPtr extraInfo;
    }
}
