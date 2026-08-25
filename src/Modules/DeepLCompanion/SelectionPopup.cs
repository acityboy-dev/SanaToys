using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace DeepLCompanion;

/// <summary>
/// 텍스트 드래그 후 우클릭 시 커서 옆에 뜨는 작은 메뉴.
/// WS_EX_NOACTIVATE라서 클릭해도 대상 앱의 포커스를 뺏지 않는다 (Ctrl+C 전송을 위해 필수).
/// </summary>
public sealed class SelectionPopup : Form
{
    public event Action? TranslateClicked;

    const int WS_EX_NOACTIVATE = 0x08000000;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_TOPMOST = 0x00000008;
    const int CS_DROPSHADOW = 0x20000;
    const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    const int DWMWCP_ROUND = 2;

    // DeepL 웹과 같은 화이트 테마
    static readonly Color Bg = Color.White;
    static readonly Color Border = Color.FromArgb(226, 229, 234);
    static readonly Color Fg = Color.FromArgb(32, 35, 41);
    static readonly Color FgDim = Color.FromArgb(92, 99, 112);
    static readonly Color Hover = Color.FromArgb(241, 243, 246);
    static readonly Color Accent = Color.FromArgb(36, 70, 222); // DeepL 블루

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // 페이드인 + 살짝 떠오르는 애니메이션
    readonly System.Windows.Forms.Timer _fade = new() { Interval = 15 };
    int _fadeStep;
    Point _targetLoc;
    const int FadeSteps = 8;
    const int SlidePx = 6;

    public SelectionPopup()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Bg;

        // 수동 배치: AutoSize/FlowLayout의 폭 계산이 좌우 여백을 비대칭으로 만들기 때문
        const int itemW = 210, itemH = 38, pad = 6;
        int y = pad;

        var translate = new PopupItem("DeepL로 번역", DrawDeepLGlyph, Fg, true,
            () => { HideMenu(); TranslateClicked?.Invoke(); });
        translate.SetBounds(pad, y, itemW, itemH);
        y += itemH;

        Controls.Add(translate);
        ClientSize = new Size(itemW + pad * 2, y + pad);

        _fade.Tick += (_, _) =>
        {
            _fadeStep++;
            float t = Math.Min(1f, _fadeStep / (float)FadeSteps);
            float ease = 1f - (1f - t) * (1f - t) * (1f - t); // ease-out cubic
            Opacity = ease;
            Location = new Point(_targetLoc.X, _targetLoc.Y - (int)(SlidePx * (1f - ease)));
            if (t >= 1f) _fade.Stop();
        };
    }

    // ---- 아이콘 그리기 ----

    static void DrawDeepLGlyph(Graphics g, Rectangle r)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var b = new SolidBrush(Accent);
        g.FillEllipse(b, r);
        using var f = new Font("Segoe UI", r.Height * 0.55f, FontStyle.Bold, GraphicsUnit.Pixel);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("D", f, Brushes.White, new RectangleF(r.X, r.Y + 0.5f, r.Width, r.Height), sf);
    }

    // ---- 메뉴 항목 (둥근 호버 하이라이트를 직접 그림) ----

    sealed class PopupItem : Control
    {
        readonly Action<Graphics, Rectangle> _glyph;
        readonly Action _onClick;
        readonly bool _primary;
        bool _hot;

        public PopupItem(string text, Action<Graphics, Rectangle> glyph, Color fg, bool primary, Action onClick)
        {
            _glyph = glyph;
            _onClick = onClick;
            _primary = primary;
            Text = text;
            ForeColor = fg;
            BackColor = Bg;
            Size = new Size(210, 38);
            Margin = Padding.Empty;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location)) _onClick();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Bg);

            if (_hot)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var hb = new SolidBrush(Hover);
                using var path = Rounded(new Rectangle(2, 2, Width - 4, Height - 4), 9);
                g.FillPath(hb, path);
            }

            var iconRect = new Rectangle(12, (Height - 18) / 2, 18, 18);
            _glyph(g, iconRect);

            using var font = new Font("Segoe UI", 9.75f, _primary ? FontStyle.Bold : FontStyle.Regular);
            var textRect = new Rectangle(iconRect.Right + 10, 0, Width - iconRect.Right - 14, Height);
            TextRenderer.DrawText(g, Text, font, textRect, _hot ? Fg : ForeColor,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
        }

        static GraphicsPath Rounded(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // ---- 창 스타일 ----

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
            cp.ClassStyle |= CS_DROPSHADOW;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int pref = DWMWCP_ROUND;
        DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
    }

    public void ShowAt(Point screenPt)
    {
        var wa = Screen.FromPoint(screenPt).WorkingArea;
        PerformLayout();
        int x = Math.Min(screenPt.X + 6, wa.Right - Width - 4);
        int y = Math.Min(screenPt.Y + 6, wa.Bottom - Height - 4);
        _targetLoc = new Point(Math.Max(wa.Left, x), Math.Max(wa.Top, y));

        // 위에서 살짝 내려오며 페이드인
        _fade.Stop();
        _fadeStep = 0;
        Opacity = 0;
        Location = new Point(_targetLoc.X, _targetLoc.Y - SlidePx);
        Show();
        _fade.Start();
    }

    public void HideMenu()
    {
        _fade.Stop();
        if (Visible) Hide();
        Opacity = 0; // 다음 표시 때 완전 불투명 상태로 번쩍이는 것 방지
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}
