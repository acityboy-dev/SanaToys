using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DeepLCompanion;

/// <summary>
/// DeepL을 내장(WebView2)한 작은 컴패니언 창. 항상 위, 닫아도 숨기기만 하고 상주.
/// </summary>
public sealed class CompanionForm : Form
{
    WebView2 _web = new();
    bool _initStarted;
    bool _ready;
    string? _pendingUrl;
    string? _pendingText;
    bool _allowClose;
    bool _shuttingDown;
    readonly CancellationTokenSource _lifetime = new();

    const int MaxTextLength = 3000; // URL 길이 보호
    const int BarHeight = 28; // 슬림 타이틀바

    // DeepL 웹과 같은 화이트 테마
    static readonly Color Bg = Color.White;
    static readonly Color BarBg = Color.White; // 웹페이지와 동일한 화이트로 통일
    static readonly Color BarFg = Color.FromArgb(58, 63, 75);
    static readonly Color BarFgDim = Color.FromArgb(150, 155, 165);
    static readonly Color BarHover = Color.FromArgb(240, 242, 245);

    public CompanionForm()
    {
        Text = "DeepL Companion";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        // 원본/번역문이 가로로 배치되도록 데스크톱 브레이크포인트 이상의 폭으로 시작
        Size = new Size(1000, 640);
        MinimumSize = new Size(640, 360);
        TopMost = true;
        ShowInTaskbar = false;
        KeyPreview = true;
        BackColor = Bg;
        Padding = new Padding(1); // 리사이즈 그립 겸 얇은 테두리

        // ---- 커스텀 타이틀바 ----
        var bar = new Panel { Dock = DockStyle.Top, Height = BarHeight, BackColor = BarBg };

        var title = new Label
        {
            Text = "DeepL Companion",
            ForeColor = BarFg,
            Font = new Font("Segoe UI", 9f, FontStyle.Regular),
            AutoSize = false,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(12, 0, 0, 0),
        };

        // Segoe MDL2 Assets: E8BB=닫기, E718=핀, E77A=핀 해제 (이모지와 달리 ForeColor가 적용된다)
        var iconFont = new Font("Segoe MDL2 Assets", 9f);
        var accent = Color.FromArgb(36, 70, 222); // DeepL 블루

        var close = MakeBarButton("");
        close.Font = iconFont;
        close.ForeColor = BarFgDim;
        close.FlatAppearance.MouseOverBackColor = Color.FromArgb(196, 43, 28); // Windows 표준 닫기 레드
        close.FlatAppearance.MouseDownBackColor = Color.FromArgb(170, 34, 22);
        close.Click += (_, _) => Hide();
        close.MouseEnter += (_, _) => close.ForeColor = Color.White;
        close.MouseLeave += (_, _) => close.ForeColor = BarFgDim;

        var pin = MakeBarButton("");
        pin.Font = iconFont;
        pin.ForeColor = accent; // 기본: 항상 위 켜짐 → 파란 핀
        var tip = new ToolTip();
        tip.SetToolTip(pin, "항상 위 (클릭해서 끄기/켜기)");
        pin.Click += (_, _) =>
        {
            TopMost = !TopMost;
            pin.Text = TopMost ? "" : "";
            pin.ForeColor = TopMost ? accent : BarFgDim;
        };

        bar.Controls.Add(title);
        bar.Controls.Add(pin);
        bar.Controls.Add(close);
        pin.Dock = close.Dock = DockStyle.Right;

        // 타이틀바 드래그로 창 이동
        void BeginDrag(object? s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
            }
        }
        bar.MouseDown += BeginDrag;
        title.MouseDown += BeginDrag;

        _web.Dock = DockStyle.Fill;
        _web.DefaultBackgroundColor = Bg;
        Controls.Add(_web);
        Controls.Add(bar);
        _web.BringToFront();

        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Hide(); };
        FormClosing += (_, e) =>
        {
            if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }

            BeginShutdown();
        };

        // 창을 숨기면 WebView2를 일시중단해 렌더러 메모리를 반납한다.
        // 페이지 상태는 유지되므로("잠자는 탭"과 동일) 다시 열 때 리로드 없이 즉시 깨어난다.
        VisibleChanged += (_, _) =>
        {
            if (_shuttingDown) return;
            if (Visible) ResumeWeb();
            else SuspendWebAsync();
        };
    }

    /// <summary>창이 숨겨진 동안 WebView2 렌더러를 일시중단해 메모리를 반납.</summary>
    async void SuspendWebAsync()
    {
        if (!_ready || _shuttingDown) return;
        CancellationToken cancellationToken = _lifetime.Token;
        try
        {
            _web.Visible = false; // TrySuspendAsync는 컨트롤이 화면에서 숨겨져 있어야 성공한다
            _web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            await Task.Delay(300, cancellationToken); // 진행 중인 렌더링/입력 처리가 끝난 뒤 중단
            if (!_shuttingDown && !Visible && !IsDisposed)
                await _web.CoreWebView2.TrySuspendAsync();
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    /// <summary>숨김 중 일시중단했던 WebView2를 즉시 재개.</summary>
    void ResumeWeb()
    {
        if (!_ready || _shuttingDown) return;
        try
        {
            _web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            if (_web.CoreWebView2.IsSuspended) _web.CoreWebView2.Resume();
            _web.Visible = true;
        }
        catch { }
    }

    public void ForceClose()
    {
        _allowClose = true;
        BeginShutdown();
        Close();
    }

    void BeginShutdown()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;
        _ready = false;
        _pendingUrl = null;
        _pendingText = null;
        _lifetime.Cancel();

        // VisibleChanged에서 시작한 suspend 작업과 컨트롤 폐기가 겹치면
        // WebView2 런타임이 종료 중 breakpoint 예외를 표시할 수 있다.
        // 새 호출을 막은 뒤 브라우저 작업을 멈추고 컨트롤을 명시적으로 해제한다.
        try { _web.CoreWebView2?.Stop(); } catch { }
        try { Controls.Remove(_web); } catch { }
        try { _web.Dispose(); } catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            BeginShutdown();
            _lifetime.Dispose();
        }
        base.Dispose(disposing);
    }

    static Button MakeBarButton(string text) => new()
    {
        Text = text,
        Width = 46,
        FlatStyle = FlatStyle.Flat,
        ForeColor = BarFg,
        BackColor = BarBg,
        Font = new Font("Segoe UI", 9f),
        TabStop = false,
        FlatAppearance = { BorderSize = 0, MouseOverBackColor = BarHover, MouseDownBackColor = Color.FromArgb(228, 231, 236) },
    };

    // 흰 배경끼리 겹칠 때 창 경계가 보이도록 그림자 추가
    protected override CreateParams CreateParams
    {
        get
        {
            const int CS_DROPSHADOW = 0x20000;
            var cp = base.CreateParams;
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Windows 11 둥근 모서리
        int pref = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
    }

    protected override void WndProc(ref Message m)
    {
        // 테두리(Padding 영역)와 타이틀바 상단에서 크기 조절 허용
        if (m.Msg == WM_NCHITTEST)
        {
            base.WndProc(ref m);
            if ((int)m.Result == HTCLIENT)
            {
                var p = PointToClient(new Point(unchecked((int)(long)m.LParam)));
                const int grip = 6;
                bool left = p.X < grip, right = p.X >= ClientSize.Width - grip;
                bool top = p.Y < grip, bottom = p.Y >= ClientSize.Height - grip;
                int hit =
                    top && left ? HTTOPLEFT : top && right ? HTTOPRIGHT :
                    bottom && left ? HTBOTTOMLEFT : bottom && right ? HTBOTTOMRIGHT :
                    left ? HTLEFT : right ? HTRIGHT : top ? HTTOP : bottom ? HTBOTTOM : HTCLIENT;
                m.Result = (IntPtr)hit;
            }
            return;
        }
        base.WndProc(ref m);
    }

    // ---- Win32 ----
    const int WM_NCHITTEST = 0x84;
    const int WM_NCLBUTTONDOWN = 0xA1;
    const int HTCAPTION = 0x2;
    const int HTCLIENT = 0x1;
    const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14,
              HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
    const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    const int DWMWCP_ROUND = 2;

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>앱 시작 시 미리 호출해 WebView2 초기화 + DeepL 페이지까지 백그라운드 로드
    /// (첫 번역이 페이지 로드 없이 텍스트 주입만으로 즉시 반응).</summary>
    public void Prewarm()
    {
        if (_shuttingDown) return;
        _pendingUrl ??= "https://www.deepl.com/ko/translator";
        EnsureWebViewAsync();
    }

    static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DeepLCompanion", "log.txt");

    static void Log(string msg)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {msg}\r\n");
        }
        catch { }
    }

    async void EnsureWebViewAsync()
    {
        if (_initStarted || _shuttingDown) return;
        _initStarted = true;

        // 창이 아직 표시된 적 없어도(프리웜) WebView2가 붙을 수 있게 핸들 강제 생성
        _ = Handle;
        _ = _web.Handle;

        string baseDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeepLCompanion", "WebView2");

        Exception? first = await TryInitAsync(baseDir);
        if (_shuttingDown) return;
        if (first != null)
        {
            Log("WebView2 초기화 실패(1차, " + baseDir + "): " + first);
            // 데이터 폴더 잠금/손상일 수 있으므로 컨트롤과 폴더를 새로 만들어 한 번 더
            RecreateWebView();
            string altDir = baseDir + "-" + Environment.TickCount;
            Exception? second = await TryInitAsync(altDir);
            if (_shuttingDown) return;
            if (second != null)
            {
                Log("WebView2 초기화 실패(2차, " + altDir + "): " + second);
                _initStarted = false;
                using var owner = new Form { TopMost = true, ShowInTaskbar = false };
                MessageBox.Show(owner,
                    "WebView2 초기화에 실패했습니다.\n\n1차: " + first.Message + "\n2차: " + second.Message +
                    "\n\n로그: " + LogPath,
                    "DeepL Companion", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Log("2차 초기화 성공 (" + altDir + ")");
        }

        _ready = true;
        if (_pendingUrl != null)
        {
            _web.CoreWebView2.Navigate(_pendingUrl);
            _pendingUrl = null;
        }
    }

    void RecreateWebView()
    {
        if (_shuttingDown) return;
        try { Controls.Remove(_web); _web.Dispose(); } catch { }
        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Bg };
        Controls.Add(_web);
        _web.BringToFront();
        _ = _web.Handle;
    }

    async Task<Exception?> TryInitAsync(string dataDir)
    {
        try
        {
            if (_shuttingDown) return new OperationCanceledException();
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir);
            if (_shuttingDown) return new OperationCanceledException();
            await _web.EnsureCoreWebView2Async(env);
            if (_shuttingDown) return new OperationCanceledException();
            _web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            _web.CoreWebView2.Settings.IsStatusBarEnabled = false; // 링크 호버 시 하단 URL 미리보기 숨김

            // DeepL에서 번역기 본체만 남기고 전부 컬링:
            // 상단 메뉴/푸터/쿠키 배너/사전/기업 홍보 등. SPA라 MutationObserver로 계속 재적용.
            await _web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(@"
(function(){
  if (!location.hostname.includes('deepl.com')) return;

  const css = `
    header, footer, nav[role='navigation'],
    [data-testid='cookieBanner'], #cookieBanner, [id*='cookie-banner'],
    [class*='CookieConsent'],
    [data-testid*='dictionary' i], [class*='dictionary' i], [id*='dictionary' i],
    [data-testid*='logo-cloud'], [data-testid='dl-footer'],
    [data-testid*='quick-links'], [aria-label*='사전']
    { display: none !important; }
    main { padding: 18px !important; margin: 0 !important; } /* 상하좌우 균일 마진 */
    html, body, main { background: #ffffff !important; } /* 페이지 회색 배경을 창과 같은 화이트로 통일 */
  `;

  function injectStyle(){
    if (document.getElementById('__companion_css')) return;
    const s = document.createElement('style');
    s.id = '__companion_css';
    s.textContent = css;
    (document.head || document.documentElement).appendChild(s);
  }

  // 원본/번역 에디터(d-textarea 전체)의 공통 조상을 앵커로 잡고,
  // 앵커에서 main까지 올라가며 각 레벨에서 앵커 뒤에 오는 형제를 전부 숨긴다.
  // (사전, 기업 로고, 홍보 섹션 등은 모두 번역기 뒤의 형제들이다.
  //  main 밖은 건드리지 않는다 — 드롭다운 팝업이 body에 포털로 붙기 때문.)
  // 원본/번역 에디터 전체의 공통 조상 = 번역기 본체
  function getAnchor(){
    const main = document.querySelector('main');
    const tas = document.querySelectorAll('d-textarea');
    if (!main || !tas.length) return null;
    let anchor = tas[0];
    const lastTa = tas[tas.length - 1];
    while (anchor && anchor !== main && !anchor.contains(lastTa))
      anchor = anchor.parentElement;
    return (anchor && main.contains(anchor)) ? { main, anchor } : null;
  }

  // 번역기 실제 높이를 호스트(WinForms)에 보고 → 창 높이 자동 조절
  let lastH = 0;
  function report(){
    try{
      const found = getAnchor();
      if (!found) return;
      const r = found.anchor.getBoundingClientRect();
      const h = Math.ceil(r.bottom + window.scrollY) + 18; // 아래쪽 마진 포함
      if (Math.abs(h - lastH) > 1){
        lastH = h;
        window.chrome.webview.postMessage('h:' + h);
      }
    }catch(e){}
  }

  function cull(){
    injectStyle();
    const found = getAnchor();
    if (!found) return;
    const main = found.main, anchor = found.anchor;
    function hideAfter(node){
      for (let sib = node.nextElementSibling; sib; sib = sib.nextElementSibling)
        if (sib.tagName !== 'SCRIPT' && sib.tagName !== 'STYLE' && sib.style.display !== 'none')
          sib.style.setProperty('display', 'none', 'important');
    }
    // 1) main 안: 번역기 뒤의 형제(사전 등)
    for (let node = anchor; node && node !== main; node = node.parentElement)
      hideAfter(node);
    // 2) main 밖: 홍보/로고 클라우드/푸터는 main 조상 래퍼들의 뒷형제다.
    //    body 직계는 건드리지 않는다 — 드롭다운 포털이 body에 붙기 때문.
    for (let node = main; node.parentElement && node.parentElement !== document.body; node = node.parentElement)
      hideAfter(node);
  }

  const mo = new MutationObserver(() => { requestAnimationFrame(() => { cull(); report(); }); });
  function start(){
    cull();
    report();
    mo.observe(document.documentElement, { childList: true, subtree: true });
    setInterval(report, 800); // 관찰 누락 대비 안전망
  }
  if (document.readyState === 'loading')
    document.addEventListener('DOMContentLoaded', start);
  else start();
})();");
            if (_shuttingDown) return new OperationCanceledException();
            // 새 창(팝업)은 같은 창에서 열기
            _web.CoreWebView2.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                _web.CoreWebView2.Navigate(e.Uri);
            };
            // 페이지가 보고하는 번역기 높이에 맞춰 창 높이 자동 조절
            _web.CoreWebView2.WebMessageReceived += (_, e) =>
            {
                try
                {
                    string msg = e.TryGetWebMessageAsString();
                    if (msg.StartsWith("h:") && int.TryParse(msg.AsSpan(2), out int cssH))
                        FitToContent(cssH);
                }
                catch { }
            };
            // 페이지 로드가 끝나면 대기 중인 텍스트를 입력창에 직접 주입
            _web.CoreWebView2.NavigationCompleted += async (_, e) =>
            {
                if (e.IsSuccess && _pendingText != null)
                {
                    string t = _pendingText;
                    _pendingText = null;
                    await InjectTextAsync(t);
                }
                // 프리웜 로드가 창이 숨겨진 채 끝난 경우: 바로 일시중단해 상주 메모리 최소화
                else if (!Visible) SuspendWebAsync();
            };
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <summary>선택 텍스트를 DeepL로 번역해 커서 근처에 창 표시.</summary>
    public async void ShowTranslate(string text, Point near)
    {
        text = text.Trim();
        if (text.Length > MaxTextLength) text = text[..MaxTextLength];

        PositionNear(near);

        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();

        if (!_ready)
        {
            // 첫 실행: DeepL 로드 후 NavigationCompleted에서 텍스트 주입
            _pendingText = text;
            _pendingUrl = BuildUrl(text);
            EnsureWebViewAsync();
            return;
        }

        string src = _web.CoreWebView2.Source ?? "";
        if (src.Contains("deepl.com"))
        {
            // 이미 DeepL 페이지 → 입력창에 바로 주입 (해시 재탐색은 SPA가 무시할 수 있음)
            await InjectTextAsync(text);
        }
        else
        {
            _pendingText = text;
            _web.CoreWebView2.Navigate(BuildUrl(text));
        }
    }

    /// <summary>DeepL 입력 에디터를 찾아 텍스트를 직접 써넣는다. 에디터가 뜰 때까지 폴링.</summary>
    async Task InjectTextAsync(string text)
    {
        string json = System.Text.Json.JsonSerializer.Serialize(text);
        string script = @"
(function(){
  const t = " + json + @";
  function findEditor(){
    return document.querySelector('d-textarea div[contenteditable=""true""]')
        || document.querySelector('div[contenteditable=""true""][role=""textbox""]')
        || document.querySelector('textarea');
  }
  let tries = 0;
  const timer = setInterval(function(){
    const el = findEditor();
    if (el){
      clearInterval(timer);
      el.focus();
      if (el.tagName === 'TEXTAREA'){
        const set = Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set;
        set.call(el, t);
        el.dispatchEvent(new Event('input', {bubbles:true}));
      } else {
        const sel = window.getSelection();
        const range = document.createRange();
        range.selectNodeContents(el);
        sel.removeAllRanges();
        sel.addRange(range);
        document.execCommand('insertText', false, t);
      }
    } else if (++tries > 200){
      clearInterval(timer);
    }
  }, 100);
})();";
        try { await _web.ExecuteScriptAsync(script); } catch { }
    }

    /// <summary>트레이 메뉴 등에서 빈 번역창 열기.</summary>
    public void ShowEmpty()
    {
        if (!Visible)
        {
            var wa = Screen.PrimaryScreen!.WorkingArea;
            Location = new Point(wa.Right - Width - 24, wa.Bottom - Height - 24);
            Show();
        }
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();

        if (_ready)
        {
            if (_web.CoreWebView2.Source == "about:blank")
                _web.CoreWebView2.Navigate("https://www.deepl.com/ko/translator");
        }
        else
        {
            _pendingUrl ??= "https://www.deepl.com/ko/translator";
            EnsureWebViewAsync();
        }
    }

    /// <summary>번역기 콘텐츠 높이(CSS px)에 맞춰 창 높이를 조절.
    /// 상한(작업영역의 85%)을 넘으면 더 키우지 않고 페이지 스크롤에 맡긴다.</summary>
    void FitToContent(int cssHeight)
    {
        float scale = DeviceDpi / 96f;
        // 올림 + 여유 4px: 몇 px 모자라서 스크롤바가 생기는 일을 막는다
        int target = (int)Math.Ceiling(cssHeight * scale) + BarHeight + Padding.Vertical + 4;

        var wa = Screen.FromControl(this).WorkingArea;
        int max = (int)(wa.Height * 0.85);
        target = Math.Clamp(target, MinimumSize.Height, max);

        // 키울 때는 즉시(스크롤바 방지), 줄일 때만 여유를 둬서 떨림 방지
        if (target <= Height && Height - target <= 24) return;

        int top = Top;
        if (top + target > wa.Bottom) top = Math.Max(wa.Top, wa.Bottom - target - 8);
        Bounds = new Rectangle(Left, top, Width, target);
    }

    void PositionNear(Point pt)
    {
        var wa = Screen.FromPoint(pt).WorkingArea;
        int x = pt.X + 16;
        int y = pt.Y + 16;
        if (x + Width > wa.Right) x = pt.X - Width - 16;
        if (y + Height > wa.Bottom) y = wa.Bottom - Height - 8;
        Location = new Point(Math.Max(wa.Left, x), Math.Max(wa.Top, y));
    }

    static string BuildUrl(string text)
    {
        text = text.Trim();
        if (text.Length > MaxTextLength) text = text[..MaxTextLength];

        // 한글이 포함돼 있으면 → 영어, 아니면 → 한국어
        bool hasHangul = text.Any(c =>
            (c >= 0xAC00 && c <= 0xD7A3) || (c >= 0x1100 && c <= 0x11FF) || (c >= 0x3130 && c <= 0x318F));
        string target = hasHangul ? "en" : "ko";

        // DeepL 해시 URL 규칙: \ / | 는 백슬래시로 이스케이프
        string escaped = text.Replace("\\", "\\\\").Replace("/", "\\/").Replace("|", "\\|");
        return $"https://www.deepl.com/ko/translator#auto/{target}/{Uri.EscapeDataString(escaped)}";
    }
}
