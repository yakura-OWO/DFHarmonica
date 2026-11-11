using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using DFHarmonica.Core;
using DFHarmonica.Interop;
using DFHarmonica.Theme;

namespace DFHarmonica.Overlay;

/// <summary>
/// 8 欄瀑布：每一欄對準遊戲口琴面板的 Z X C V B N M ,，音符由上往下落進底部的判定區（8 個接收框）。
/// 方塊上只畫要按住的滑鼠鍵；顏色跟著主題。懸浮窗與主介面的預覽共用這個元件。
/// </summary>
public sealed class WaterfallView : FrameworkElement
{
    private const double FlashSeconds = 0.25;

    private static readonly Color WrongColor = Color.FromRgb(0xE5, 0x48, 0x4D);
    private static readonly Typeface UiFace = new(new FontFamily("Segoe UI Variable Text, Microsoft JhengHei UI"), // 和主介面的 UiFont 一致
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly double[] _flashFrom = new double[GameKeyMap.LaneCount];
    private readonly bool[] _flashWrong = new bool[GameKeyMap.LaneCount];
    private Brushes? _brushes;

    // 上次重畫時的畫面狀態，用來判斷這一幀需不需要重畫
    private (IReadOnlyList<ChartNote>?, PlayState, double, int, ChartNote?, int) _drawn;
    private bool _wasFlashing;

    // 判定區的鍵名文字：只有大小、筆刷或 DPI 改變時才重建
    private readonly FormattedText?[] _labels = new FormattedText?[GameKeyMap.LaneCount * 2];
    private (Brushes?, double, double) _labelKey;

    public PlaybackEngine? Engine { get; set; }
    public InputPoller? Input { get; set; }
    public bool InputEnabled { get; set; }
    public double LookAheadSeconds { get; set; } = 2.5;
    public double BackgroundOpacity { get; set; } = 0.35;

    /// <summary>音符方塊的不透明度（0~1），讓後面的遊戲畫面透出來。</summary>
    public double NoteOpacity { get; set; } = 0.6;

    /// <summary>滑鼠提示圖示的不透明度（0~1）。</summary>
    public double HintOpacity { get; set; } = 0.8;
    public bool LayoutMode { get; set; }

    /// <summary>嵌在主介面裡的預覽：底色不透明、四周不留與遊戲面板的空隙。</summary>
    public bool Embedded { get; set; }

    public string PlayHotkeyText { get; set; } = "F8";
    public string LayoutHotkeyText { get; set; } = "F7";

    public WaterfallView()
    {
        ThemeManager.Changed += () =>
        {
            _brushes = null;
            InvalidateVisual();
        };
        Array.Fill(_flashFrom, double.NegativeInfinity);
    }

    public void Flash(int lane, bool wrong)
    {
        double now = _clock.Elapsed.TotalSeconds;
        // 錯誤閃光延後一點，若滑鼠鍵稍晚按下而改判正確，就不會先閃紅
        _flashFrom[lane] = wrong ? now + 0.08 : now;
        _flashWrong[lane] = wrong;
    }

    /// <summary>
    /// 每幀呼叫一次：譜面時間、狀態、按鍵或閃光有變化才重畫，暫停或待機時不做事。
    /// 外觀設定（透明度、文字、版面模式）改變時由設定的一方直接呼叫 InvalidateVisual。
    /// </summary>
    public void Tick()
    {
        double now = _clock.Elapsed.TotalSeconds;
        bool flashing = false;
        foreach (double from in _flashFrom) flashing |= now < from + FlashSeconds;

        int keys = 0;
        if (InputEnabled && Input is { } input)
            for (int i = 0; i < GameKeyMap.LaneCount; i++)
                if (input.LaneDown[i]) keys |= 1 << i;

        var e = Engine;
        var state = (e?.Notes, e?.State ?? PlayState.Idle, e?.SongTime ?? 0,
            (int)Math.Ceiling(e?.CountdownLeft ?? 0), e?.WaitingNote, keys);
        // 閃光結束後再畫一幀，把最後的殘影清掉
        if (flashing || _wasFlashing || !state.Equals(_drawn)) InvalidateVisual();
        _wasFlashing = flashing;
        _drawn = state;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 80 || h < 60) return;
        var b = _brushes ??= new Brushes(ThemeManager.Current);
        var theme = ThemeManager.Current;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double now = _clock.Elapsed.TotalSeconds;
        double colW = GamePanel.ColumnWidth(w);
        double x0 = colW * GamePanel.SideMarginInColumns;
        double zoneH = Math.Clamp(colW * 0.78, 26, 70);
        double gap = Embedded ? 8 : Math.Clamp(colW * 0.18, 6, 16); // 判定區與遊戲面板之間的空隙
        var zone = new Rect(x0 - 4, h - gap - zoneH, colW * 8 + 8, zoneH);
        double lineY = zone.Top + zone.Height / 2;

        // 背景：上淡下濃，不擋住遊戲上半部畫面
        if (Embedded)
            dc.DrawRoundedRectangle(b.Solid(ThemeManager.Translucent
                ? ThemeManager.WithAlpha(theme.IsDark ? Colors.Black : Colors.White, ThemeManager.PanelOpacity * 0.5)
                : theme.Control), null, new Rect(0, 0, w, h), 10, 10);
        else
            dc.DrawRectangle(b.Fade(LayoutMode ? Math.Max(BackgroundOpacity, 0.6) : BackgroundOpacity),
                null, new Rect(0, 0, w, h));

        for (int i = 0; i < GameKeyMap.LaneCount; i++)
        {
            var lane = new Rect(x0 + i * colW, 0, colW, zone.Top);
            if (i % 2 == 1) dc.DrawRectangle(b.LaneTint, null, lane);
        }
        for (int i = 0; i <= GameKeyMap.LaneCount; i++)
            dc.DrawLine(b.LanePen, new Point(x0 + i * colW, 0), new Point(x0 + i * colW, zone.Top));

        var engine = Engine;
        ChartNote? next = null;
        if (engine != null && engine.Notes.Count > 0)
        {
            if (engine.State is PlayState.Playing or PlayState.Countdown or PlayState.Paused)
                next = engine.NextTarget();
            DrawNotes(dc, b, theme, engine, x0, colW, lineY);
        }

        DrawJudgeZone(dc, b, theme, zone, x0, colW, next, now, dpi);
        DrawStatus(dc, b, engine, new Rect(0, 0, w, zone.Top), dpi);

        if (LayoutMode)
        {
            dc.DrawRoundedRectangle(null, b.AccentPen, new Rect(1, 1, w - 2, h - 2), 8, 8);
            DrawCenteredText(dc, b, Loc.T("view.layoutMode", LayoutHotkeyText), 15,
                new Rect(0, zone.Top / 2 - 32, w, 70), dpi);
        }
    }

    private void DrawNotes(DrawingContext dc, Brushes b, ThemeColors theme, PlaybackEngine engine,
        double x0, double colW, double lineY)
    {
        double t = engine.SongTime;
        double pxPerSec = lineY / Math.Max(LookAheadSeconds, 0.5);
        double iconW = Math.Clamp(colW * 0.22, 8, 18), iconH = iconW * 1.45;
        double headH = Math.Max(iconH + 14, colW * 0.42);
        var waiting = engine.WaitingNote;

        // 從畫面上還看得到的第一個音開始畫：音符依時間排序，早於 from 的音除了前一個
        // （可能是還沒結束的長音）之外，都已經完全落到判定線以下
        var notes = engine.Notes;
        double from = t - Math.Max(headH / pxPerSec, 0.05);
        int lo = 0, hi = notes.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (notes[mid].Time < from) lo = mid + 1;
            else hi = mid;
        }

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, x0 * 2 + colW * 8, lineY)));
        for (int i = Math.Max(lo - 1, 0); i < notes.Count; i++)
        {
            var n = notes[i];
            double yBottom = lineY - (n.Time - t) * pxPerSec;
            if (yBottom < 0) break; // 之後的音都還在畫面上方

            // 方塊不超過與同一欄下一個音的距離，避免重疊
            double room = (n.NextInLane - n.Time) * pxPerSec - 4;
            double blockH = Math.Min(Math.Max(n.Duration * pxPerSec - 3, headH), room);
            blockH = Math.Max(blockH, 6);
            double yTop = yBottom - blockH;
            if (yTop > lineY || n.Hit) continue;

            var color = n.InRange ? theme.Registers[(int)GameKeyMap.RegisterOf(n.Pitch)] : theme.OutOfRange;
            double left = x0 + n.Combo.Lane * colW + 5, width = colW - 10;
            double hh = Math.Min(headH, blockH);
            if (blockH - hh < 20) hh = blockH; // 尾巴太短就併進頭裡

            // 尾巴：長音的延續，細線
            if (blockH > hh + 2)
                dc.DrawRoundedRectangle(b.Solid(ThemeManager.WithAlpha(color, Math.Min(1, NoteOpacity + 0.1))), null,
                    new Rect(left + width / 2 - 1.5, yTop, 3, blockH - hh + 2), 1.5, 1.5);

            // 頭：淡淡的色塊＋清楚的細框，背景透得過來又不會髒
            var head = new Rect(left, yBottom - hh, width, hh);
            dc.DrawRoundedRectangle(b.Solid(ThemeManager.WithAlpha(color, NoteOpacity * 0.5)),
                ReferenceEquals(n, waiting) ? b.WaitingPen : b.Pen(b.Edge(color), 1.5), head, 6, 6);

            if (n.Combo.Mods != Mods.None && hh >= iconH + 6)
                DrawMouse(dc, b, new Rect(head.Left + (head.Width - iconW) / 2, head.Bottom - iconH - 6, iconW, iconH),
                    n.Combo.Mods, HintOpacity);
        }
        dc.Pop();
    }

    private void DrawJudgeZone(DrawingContext dc, Brushes b, ThemeColors theme, Rect zone, double x0, double colW,
        ChartNote? next, double now, double dpi)
    {
        dc.DrawRoundedRectangle(b.ZoneFill, b.ZonePen, zone, 10, 10);

        for (int lane = 0; lane < GameKeyMap.LaneCount; lane++)
        {
            var r = new Rect(x0 + lane * colW + 5, zone.Top + 5, colW - 10, zone.Height - 10);
            bool pressed = InputEnabled && Input?.LaneDown[lane] == true;
            bool isNext = next != null && next.Combo.Lane == lane;
            var nextColor = isNext ? theme.Registers[(int)GameKeyMap.RegisterOf(next!.Pitch)] : theme.Text;

            dc.DrawRoundedRectangle(pressed ? b.PressedFill : b.ReceptorFill,
                isNext ? b.Pen(b.Edge(nextColor), 1.5) : b.ReceptorPen, r, 7, 7);

            // 判定閃光：命中時發光並向外擴散，按錯時泛紅
            double age = now - _flashFrom[lane];
            if (age >= 0 && age < FlashSeconds)
            {
                double k = age / FlashSeconds;
                var c = _flashWrong[lane] ? WrongColor : (isNext ? nextColor : theme.Accent);
                double grow = 10 * k;
                var glow = new Rect(r.Left - grow, r.Top - grow, r.Width + grow * 2, r.Height + grow * 2);
                dc.DrawRoundedRectangle(b.Solid(ThemeManager.WithAlpha(c, 0.55 * (1 - k))), null, glow, 10, 10);
            }

            if (isNext && next!.Combo.Mods != Mods.None)
            {
                double ih = Math.Min(r.Height - 12, 26), iw = ih / 1.45;
                DrawMouse(dc, b, new Rect(r.Left + (r.Width - iw) / 2, r.Top + (r.Height - ih) / 2, iw, ih),
                    next.Combo.Mods, HintOpacity);
            }
            else
            {
                // 淡淡的鍵名，方便對照下方的遊戲面板
                var text = Label(lane, pressed, Math.Clamp(r.Height * 0.42, 10, 20), b, dpi);
                dc.DrawText(text, new Point(r.Left + (r.Width - text.Width) / 2, r.Top + (r.Height - text.Height) / 2));
            }
        }
    }

    /// <summary>簡約滑鼠圖示：細線外框，要按住的部位（左鍵、右鍵、滾輪）實心填滿。</summary>
    private static void DrawMouse(DrawingContext dc, Brushes b, Rect r, Mods mods, double opacity)
    {
        dc.PushOpacity(opacity);
        var body = new RectangleGeometry(r, r.Width / 2, r.Width / 2);
        double splitY = r.Top + r.Height * 0.42;
        double midX = r.Left + r.Width / 2;

        dc.PushClip(body);
        if (mods.HasFlag(Mods.Low))
            dc.DrawRectangle(b.IconFill, null, new Rect(r.Left, r.Top, r.Width / 2, splitY - r.Top));
        if (mods.HasFlag(Mods.High))
            dc.DrawRectangle(b.IconFill, null, new Rect(midX, r.Top, r.Width / 2, splitY - r.Top));
        dc.Pop();

        dc.DrawGeometry(null, b.IconPen, body);
        dc.DrawLine(b.IconPen, new Point(r.Left, splitY), new Point(r.Right, splitY));
        if (mods.HasFlag(Mods.Sharp))
        {
            // 中鍵：滾輪位置一個實心小膠囊
            double ww = Math.Max(r.Width * 0.26, 2.5);
            dc.DrawRoundedRectangle(b.IconFill, b.IconPen,
                new Rect(midX - ww / 2, r.Top + r.Height * 0.08, ww, r.Height * 0.26), ww / 2, ww / 2);
        }
        else
        {
            dc.DrawLine(b.IconPen, new Point(midX, r.Top), new Point(midX, splitY));
        }
        dc.Pop();
    }

    private void DrawStatus(DrawingContext dc, Brushes b, PlaybackEngine? engine, Rect area, double dpi)
    {
        if (LayoutMode) return;
        var mid = new Rect(area.Left, area.Top + area.Height / 2 - 14, area.Width, 30);
        if (engine == null || engine.Notes.Count == 0)
        {
            DrawCenteredText(dc, b, Loc.T("view.openMidi"), 17, mid, dpi);
            return;
        }

        if (engine.State == PlayState.Countdown)
        {
            int n = (int)Math.Ceiling(engine.CountdownLeft);
            DrawCenteredText(dc, b, n.ToString(CultureInfo.InvariantCulture), 52,
                new Rect(area.Left, area.Top + area.Height / 2 - 36, area.Width, 72), dpi);
            return;
        }
        string? msg = engine.State switch
        {
            PlayState.Idle => Loc.T("view.start", PlayHotkeyText),
            PlayState.Paused => Loc.T("view.paused", PlayHotkeyText),
            PlayState.Finished => Loc.T("view.finished", PlayHotkeyText),
            _ => null,
        };
        if (msg != null) DrawCenteredText(dc, b, msg, 17, mid, dpi);
    }

    private static void DrawCenteredText(DrawingContext dc, Brushes b, string s, double size, Rect area, double dpi)
    {
        var shadow = MakeText(s, size, b.TextShadow, dpi);
        var text = MakeText(s, size, b.Text, dpi);
        foreach (var ft in new[] { shadow, text })
        {
            ft.TextAlignment = TextAlignment.Center;
            ft.MaxTextWidth = Math.Max(area.Width, 1);
        }
        dc.DrawText(shadow, new Point(area.Left + 1, area.Top + 1.5));
        dc.DrawText(text, new Point(area.Left, area.Top));
    }

    private FormattedText Label(int lane, bool pressed, double size, Brushes b, double dpi)
    {
        if (_labelKey != (b, size, dpi))
        {
            Array.Clear(_labels);
            _labelKey = (b, size, dpi);
        }
        return _labels[lane * 2 + (pressed ? 1 : 0)] ??=
            MakeText(GameKeyMap.LaneLabels[lane], size, pressed ? b.PressedText : b.ReceptorText, dpi);
    }

    private static FormattedText MakeText(string s, double size, Brush brush, double dpi) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, UiFace, size, brush, dpi);

    /// <summary>依主題建立並快取筆刷；主題改變時整組重建。</summary>
    private sealed class Brushes
    {
        private readonly Dictionary<Color, Brush> _solid = new();
        private readonly Dictionary<(Color, double), Pen> _pens = new();
        private readonly Dictionary<double, Brush> _fade = new();
        private readonly Color _fadeColor;

        public Brush Text, TextShadow, LaneTint, ZoneFill, ReceptorFill, PressedFill, ReceptorText, PressedText;
        public Brush IconFill;
        public Pen LanePen, ZonePen, ReceptorPen, WaitingPen, AccentPen, IconPen;
        private readonly bool _dark;

        public Brushes(ThemeColors t)
        {
            _fadeColor = t.Background;
            var ink = t.IsDark ? Colors.White : Colors.Black;
            Text = Freeze(new SolidColorBrush(t.Text));
            TextShadow = Freeze(new SolidColorBrush(ThemeManager.WithAlpha(t.IsDark ? Colors.Black : Colors.White, 0.7)));
            LaneTint = Freeze(new SolidColorBrush(ThemeManager.WithAlpha(ink, 0.035)));
            LanePen = FreezePen(new Pen(new SolidColorBrush(ThemeManager.WithAlpha(ink, 0.10)), 1));
            ZoneFill = Freeze(new SolidColorBrush(ThemeManager.WithAlpha(t.Sidebar, 0.55)));
            ZonePen = FreezePen(new Pen(new SolidColorBrush(ThemeManager.WithAlpha(ink, 0.12)), 1));
            ReceptorFill = Freeze(new SolidColorBrush(ThemeManager.WithAlpha(ink, 0.04)));
            ReceptorPen = FreezePen(new Pen(new SolidColorBrush(ThemeManager.WithAlpha(ink, 0.18)), 1));
            PressedFill = Freeze(new SolidColorBrush(ThemeManager.WithAlpha(t.Text, 0.28)));
            ReceptorText = Freeze(new SolidColorBrush(ThemeManager.WithAlpha(t.Text, 0.45)));
            PressedText = Freeze(new SolidColorBrush(t.Text));
            WaitingPen = FreezePen(new Pen(new SolidColorBrush(t.Text), 2));
            AccentPen = FreezePen(new Pen(new SolidColorBrush(t.Accent), 2));
            IconFill = Freeze(new SolidColorBrush(ThemeManager.WithAlpha(t.Text, 0.95)));
            IconPen = FreezePen(new Pen(new SolidColorBrush(ThemeManager.WithAlpha(t.Text, 0.95)), 1.2));
            _dark = t.IsDark;
        }

        public Brush Solid(Color c)
        {
            if (!_solid.TryGetValue(c, out var br)) _solid[c] = br = Freeze(new SolidColorBrush(c));
            return br;
        }

        /// <summary>方塊外框色：深色模式提亮、淺色模式壓暗，讓細框在任何背景都清楚。</summary>
        public Color Edge(Color c) => _dark ? ThemeManager.Mix(c, Colors.White, 0.15) : ThemeManager.Mix(c, Colors.Black, 0.08);

        public Pen Pen(Color c, double thickness)
        {
            if (!_pens.TryGetValue((c, thickness), out var p))
                _pens[(c, thickness)] = p = FreezePen(new Pen(new SolidColorBrush(c), thickness));
            return p;
        }

        /// <summary>懸浮窗背景：頂端只有一半濃度，往下漸濃。</summary>
        public Brush Fade(double opacity)
        {
            opacity = Math.Round(Math.Clamp(opacity, 0, 1), 2);
            if (!_fade.TryGetValue(opacity, out var br))
                _fade[opacity] = br = Freeze(new LinearGradientBrush(ThemeManager.WithAlpha(_fadeColor, opacity * 0.4),
                    ThemeManager.WithAlpha(_fadeColor, opacity), 90));
            return br;
        }

        private static Brush Freeze(Brush br)
        {
            br.Freeze();
            return br;
        }

        private static Pen FreezePen(Pen p)
        {
            p.Freeze();
            return p;
        }
    }
}
