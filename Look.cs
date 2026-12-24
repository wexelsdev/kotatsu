// The look, in one place. Colours that programs share come from Theme ("Neko Night"); these are the desktop's own.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Look
{
    // surfaces
    public const uint Bar = 0x15131E, Frame = Theme.Window, Selected = 0x3A3454, Hover = Theme.SurfaceHover;
    public const uint Outline = 0x37324C, OutlineFocused = 0x8C6681;
    // text on them
    public const uint Text = Theme.Text, TextQuiet = 0xA9A4C0, Accent = Theme.Accent, AccentInk = 0x2A1826, Bad = Theme.Bad;

    // sizes
    public const int BarHeight = 34, TitleHeight = 34;
    public const int Radius = 12, SmallRadius = 7;
    public const int EarHeight = 9;

    public static SmoothFont* Small;    // 12 px
    public static SmoothFont* Ui;       // 14 px
    public static SmoothFont* Large;    // 22 px
    public static SmoothFont* Digits;   // 84 px, 0…9 and the colon: the lock screen's clock

    // icons: 20 × 20 masks
    public const int IconSize = 20;
    public const int IconApp = 0, IconTerminal = 1, IconFiles = 2, IconBrowser = 3, IconMonitor = 4, IconClock = 5,
        IconPaint = 6, IconTiled = 7, IconFloating = 8, IconOverview = 9, IconExit = 10, IconReload = 11, IconSearch = 12,
        IconRun = 13, IconSilent = 14, IconQuiet = 15, IconLoud = 16, IconLock = 17, IconPicture = 18, IconBell = 19,
        IconCount = 20;
    static Canvas* _icons;

    static SmoothFont* LoadFont(string path)
    {
        SmoothFont* f = Memory.New<SmoothFont>();
        return SmoothFont.Load(path, out *f) ? f : null;
    }

    public static bool Start()
    {
        Small = LoadFont("/usr/share/fonts/rubik-12.nkf");
        Ui = LoadFont("/usr/share/fonts/rubik-14.nkf");
        Large = LoadFont("/usr/share/fonts/rubik-22.nkf");
        if (Small == null || Ui == null || Large == null)
            return false;
        Digits = LoadFont("/usr/share/fonts/kotatsu-clock-84.nkf");
        if (Digits == null)
            Digits = Large;
        _icons = Memory.NewArray<Canvas>(IconCount);
        for (int i = 0; i < IconCount; i++) {
            _icons[i] = Canvas.Create(IconSize, IconSize);
            DrawIcon(&_icons[i], i);
        }
        return true;
    }

    public static void Icon(Canvas* c, int icon, int cx, int cy, uint color, uint alpha = 255) =>
        Paint.Mask(c, &_icons[icon], cx - IconSize / 2, cy - IconSize / 2, color, alpha);

    static void DrawIcon(Canvas* c, int icon)
    {
        const uint W = 0xFFFFFF;
        const double S = 1.7;   // stroke
        switch (icon)
        {
            case IconTerminal:
                c->LineAA(4, 5.5, 8.5, 10, S, W);
                c->LineAA(8.5, 10, 4, 14.5, S, W);
                c->LineAA(10.5, 15, 16, 15, S, W);
                break;
            case IconFiles:
                c->LineAA(3, 5, 8, 5, S, W);
                c->LineAA(8, 5, 10, 7.5, S, W);
                c->LineAA(10, 7.5, 17, 7.5, S, W);
                c->LineAA(17, 7.5, 17, 15.5, S, W);
                c->LineAA(17, 15.5, 3, 15.5, S, W);
                c->LineAA(3, 15.5, 3, 5, S, W);
                break;
            case IconBrowser:
                c->DrawCircle(10, 10, 7, S, W);
                c->LineAA(3, 10, 17, 10, 1.4, W);
                c->LineAA(10, 3, 7.2, 10, 1.4, W);
                c->LineAA(7.2, 10, 10, 17, 1.4, W);
                c->LineAA(10, 3, 12.8, 10, 1.4, W);
                c->LineAA(12.8, 10, 10, 17, 1.4, W);
                break;
            case IconMonitor:
                c->LineAA(2.5, 11, 6, 11, S, W);
                c->LineAA(6, 11, 8.5, 4.5, S, W);
                c->LineAA(8.5, 4.5, 12, 15.5, S, W);
                c->LineAA(12, 15.5, 14, 11, S, W);
                c->LineAA(14, 11, 17.5, 11, S, W);
                break;
            case IconClock:
                c->DrawCircle(10, 10, 7, S, W);
                c->LineAA(10, 6, 10, 10.3, S, W);
                c->LineAA(10, 10.3, 13, 12, S, W);
                break;
            case IconPaint:
                c->LineAA(16.5, 3.5, 9.5, 10.5, 2.4, W);
                c->FillCircle(6.8, 13.4, 3, W);
                c->LineAA(5.5, 15, 3, 16.3, 1.8, W);
                break;
            case IconTiled:
                Frame3(c, true);
                break;
            case IconFloating:
                Box(c, 3, 3.5, 12, 11.5, S);
                Box(c, 8.5, 9, 17, 16.5, S);
                break;
            case IconOverview:
                Box(c, 3.5, 3.5, 8.5, 8.5, S);
                Box(c, 11.5, 3.5, 16.5, 8.5, S);
                Box(c, 3.5, 11.5, 8.5, 16.5, S);
                Box(c, 11.5, 11.5, 16.5, 16.5, S);
                break;
            case IconExit:
                c->LineAA(9, 3.5, 4, 3.5, S, W);
                c->LineAA(4, 3.5, 4, 16.5, S, W);
                c->LineAA(4, 16.5, 9, 16.5, S, W);
                c->LineAA(8.5, 10, 16.5, 10, S, W);
                c->LineAA(13.5, 7, 16.5, 10, S, W);
                c->LineAA(13.5, 13, 16.5, 10, S, W);
                break;
            case IconReload:
                c->DrawCircle(10, 10, 6, S, W);
                c->FillRect(new Rect(11, 2, 7, 6), 0);
                c->LineAA(15.8, 8.5, 16, 4.2, S, W);
                c->LineAA(15.8, 8.5, 11.8, 8, S, W);
                break;
            case IconSearch:
                c->DrawCircle(8.8, 8.8, 5.2, S, W);
                c->LineAA(12.8, 12.8, 16.8, 16.8, 2, W);
                break;
            case IconRun:
                Paint.Triangle(c, 6, 4, 16, 10, 6, 16, W);
                break;
            case IconSilent:
            case IconQuiet:
            case IconLoud:
                c->FillRoundRect(new Rect(2, 7, 5, 6), 1, W);
                Paint.Triangle(c, 4, 10, 10.5, 3.6, 10.5, 16.4, W);
                if (icon == IconSilent) {
                    c->LineAA(13, 8, 17, 12, S, W);
                    c->LineAA(13, 12, 17, 8, S, W);
                    break;
                }
                for (int ring = 0; ring < (icon == IconLoud ? 2 : 1); ring++) {
                    double r = 4 + ring * 3.2;
                    for (int n = -3; n < 3; n++) {
                        double a0 = n * 0.3, a1 = (n + 1) * 0.3;
                        c->LineAA(9.5 + r * Maths.Cos(a0), 10 + r * Maths.Sin(a0), 9.5 + r * Maths.Cos(a1), 10 + r * Maths.Sin(a1), 1.5, W);
                    }
                }
                break;
            case IconLock:
                c->FillRoundRect(new Rect(4, 9, 12, 8), 2, W);
                c->LineAA(6.5, 9, 6.5, 6.5, S, W);
                c->LineAA(13.5, 9, 13.5, 6.5, S, W);
                c->LineAA(6.5, 6.5, 8.4, 3.9, S, W);
                c->LineAA(13.5, 6.5, 11.6, 3.9, S, W);
                c->LineAA(8.4, 3.9, 11.6, 3.9, S, W);
                break;
            case IconPicture:
                Box(c, 3, 4, 17, 16, S);
                c->FillCircle(7.3, 8, 1.5, W);
                c->LineAA(4, 14.5, 8.5, 10.5, S, W);
                c->LineAA(8.5, 10.5, 11, 13, S, W);
                c->LineAA(11, 13, 13.2, 10.8, S, W);
                c->LineAA(13.2, 10.8, 16.5, 14, S, W);
                break;
            case IconBell:
                c->FillCircle(10, 8, 4.4, W);
                Paint.Triangle(c, 10, 1, 3.4, 14, 16.6, 14, W);
                c->FillCircle(10, 16, 1.8, W);
                break;
            default:   // a paw
                c->FillCircle(10, 13, 3.8, W);
                c->FillCircle(4.4, 9.6, 1.9, W);
                c->FillCircle(8, 5.6, 2, W);
                c->FillCircle(12, 5.6, 2, W);
                c->FillCircle(15.6, 9.6, 1.9, W);
                break;
        }
    }

    static void Box(Canvas* c, double x0, double y0, double x1, double y1, double stroke)
    {
        c->LineAA(x0, y0, x1, y0, stroke, 0xFFFFFF);
        c->LineAA(x1, y0, x1, y1, stroke, 0xFFFFFF);
        c->LineAA(x1, y1, x0, y1, stroke, 0xFFFFFF);
        c->LineAA(x0, y1, x0, y0, stroke, 0xFFFFFF);
    }

    static void Frame3(Canvas* c, bool split)
    {
        Box(c, 3, 4, 17, 16, 1.7);
        c->LineAA(10, 4, 10, 16, 1.7, 0xFFFFFF);
        if (split)
            c->LineAA(10, 10, 17, 10, 1.7, 0xFFFFFF);
    }

    static bool Has(byte* text, string word)
    {
        int n = (int)Str.Length(word);
        for (byte* p = text; *p != 0; p++) {
            int i = 0;
            while (i < n && Lower(p[i]) == Str.Bytes(word)[i])
                i++;
            if (i == n)
                return true;
        }
        return false;
    }

    public static byte Lower(byte b) => b >= 'A' && b <= 'Z' ? (byte)(b + 32) : b;

    /// An icon for a program, by its window title or name.
    public static int IconFor(byte* name)
    {
        if (Has(name, "term"))
            return IconTerminal;
        if (Has(name, "files"))
            return IconFiles;
        if (Has(name, "browser") || Has(name, "netsurf"))
            return IconBrowser;
        if (Has(name, "monitor"))
            return IconMonitor;
        if (Has(name, "clock"))
            return IconClock;
        if (Has(name, "paint"))
            return IconPaint;
        return IconApp;
    }

    /// The cat's face: `look` moves its eyes, `open` 1…0 closes them.
    public static void Cat(Canvas* c, double cx, double cy, double s, uint color, uint eyes, double lookX, double lookY, double open,
        uint alpha = 255)
    {
        Paint.Triangle(c, cx - s * 0.98, cy - s * 0.1, cx - s * 0.86, cy - s * 1.35, cx - s * 0.12, cy - s * 0.8, color, alpha);
        Paint.Triangle(c, cx + s * 0.98, cy - s * 0.1, cx + s * 0.86, cy - s * 1.35, cx + s * 0.12, cy - s * 0.8, color, alpha);
        c->FillCircle(cx, cy, s, color, alpha);
        for (int side = -1; side <= 1; side += 2) {
            double ex = cx + side * s * 0.4 + lookX, ey = cy - s * 0.02 + lookY;
            if (open > 0.5)
                c->FillCircle(ex, ey, s * 0.17, eyes, alpha);
            else
                c->LineAA(ex - s * 0.18, ey, ex + s * 0.18, ey, s < 20 ? 1.2 : s * 0.07, eyes, alpha);
        }
    }
}
