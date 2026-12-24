// Every changed rectangle is painted again bottom-up into the back buffer — wallpaper, windows at their visible
// places, the bar and whatever is open above — and then shown.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Compositor
{
    public const int WorkspaceGap = 48;      // between neighbouring workspaces while they slide

    public static Canvas* Back;
    public static Damage* Dirty;
    public static bool Still = true;         // nothing moves: thumbnails may take the time to look good

    // Numbers for `kotatsu -v`
    static ulong _frames, _pixels, _compose, _present;

    // ---------------------------------------------------------------- damage

    public static void Add(Rect r)
    {
        Rect c = r.Intersect(new Rect(0, 0, Shell.Width, Shell.Height));
        if (!c.IsEmpty)
            Dirty->Add(c);
    }

    public static void DamageAll() => Add(new Rect(0, 0, Shell.Width, Shell.Height));

    /// How far a workspace is from the screen's left edge.
    static int Offset(int workspace) =>
        Motion.Round((workspace - Wm.Camera->V) * (Shell.Width + WorkspaceGap));

    /// The window's frame as the user sees it now.
    public static Rect SeenRect(int i) => Motion.Now(&Wm.Wins[i].Seen).Offset(Offset(Wm.Wins[i].Workspace), 0);

    public static void DamageWindow(int i)
    {
        Rect f = SeenRect(i);
        if (!f.IsEmpty)
            Add(Paint.ShadowRect(f).Union(new Rect(f.X, f.Y - Look.EarHeight - 3, f.W, f.H)));
        if (Overview.Amount->V > 0)
            Add(new Rect(f.X - 60, f.Bottom, f.W + 120, 40));   // its label
    }

    /// Part of the content changed; x, y in the client's pixels.
    public static void DamageContent(int i, Rect r)
    {
        if (!Wm.Alive(i) || Wm.Wins[i].Hidden)
            return;
        if (Overview.Amount->V > 0) {
            if (Wm.Wins[i].Workspace == Wm.Current)
                DamageWindow(i);
            Overview.DamageStrip();
            return;
        }
        if (Wm.Wins[i].Moving) {
            DamageWindow(i);
            return;
        }
        ServerWindow* s = WindowServer.Get(i);
        Add(r.Offset(s->X + Offset(Wm.Wins[i].Workspace), s->Y));
    }

    // ---------------------------------------------------------------- frames

    public static void Compose()
    {
        ulong t0 = Time.Cycles();
        for (int k = 0; k < Dirty->Count; k++) {
            Rect r = Dirty->Get(k);
            _pixels += (ulong)r.Area;
            Draw(r, true);
        }
        ulong t1 = Time.Cycles();
        Shell.Output->PresentFrame(Dirty);
        _present += Time.Cycles() - t1;
        _compose += t1 - t0;
        _frames++;
        Dirty->Clear();
    }

    public static void Report(ulong ms, ulong mhz)
    {
        if (_frames > 0)
            Console.WriteLine($"kotatsu: {_frames * 1000 / ms} fps, {_pixels / _frames} px/frame, compose {_compose / _frames / mhz} us, present {_present / _frames / mhz} us");
        _frames = _pixels = _compose = _present = 0;
    }

    /// The windows that need painting under `r`: everything below an opaque one that covers it is invisible.
    static int FirstVisible(Rect r)
    {
        if (Overview.Amount->V > 0 || Wm.Camera->V != Wm.Current)
            return -1;
        for (int k = Wm.StackCount - 1; k >= 0; k--) {
            int i = Wm.Stack[k];
            if (!Wm.Shown(i) || Wm.Wins[i].Moving)
                continue;
            Rect f = Wm.Wins[i].Target;
            if (Wm.Wins[i].Snap != Snap.Max && Wm.Wins[i].Snap != Snap.Full)
                f = f.Inflate(-Look.Radius);
            if (f.Intersect(r).Area == r.Area)
                return k;
        }
        return -1;
    }

    /// Paints `r` of the screen into the back buffer; `overlays`: with the launcher, the switcher and the pointer.
    public static void Draw(Rect r, bool overlays)
    {
        Canvas* b = Back;
        b->SetClip(r);
        if (Lock.Covers) {
            Lock.Draw(b);
            if (overlays)
                Pointer.Draw(b);
            b->ResetClip();
            return;
        }
        int first = FirstVisible(r);
        if (first < 0) {
            uint frost = Motion.Alpha(Overview.Amount->V);
            b->Blit(frost == 255 ? Wallpaper.Frosted : Wallpaper.Sharp, r, r.X, r.Y);
            if (frost > 0 && frost < 255)
                Paint.Fade(b, Wallpaper.Frosted, r, frost);
            first = 0;
        }
        if (Overview.Amount->V > 0)
            Overview.DrawStrip(b);
        for (int k = first; k < Wm.StackCount; k++) {
            int i = Wm.Stack[k];
            if (i == Shell.Dragging)
                Shell.DrawPreview(b);
            DrawWindow(b, r, i);
        }
        if (Overview.Amount->V > 0)
            Overview.DrawLabels(b);
        if (Bar.Visible && r.Y < Look.BarHeight)
            Bar.Draw(b);
        if (overlays) {
            Toasts.Draw(b);
            Sound.Draw(b);
            Launcher.Draw(b);
            Switcher.Draw(b);
            Carry.Draw(b);
            Lock.Draw(b);
            Pointer.Draw(b);
        }
        b->ResetClip();
    }

    // ---------------------------------------------------------------- one window

    static void DrawWindow(Canvas* b, Rect r, int i)
    {
        Win* w = &Wm.Wins[i];
        ServerWindow* s = WindowServer.Get(i);
        uint alpha = Motion.Alpha(w->Alpha.V);
        if (w->Hidden || alpha == 0 || s->Pixels == null)
            return;
        Rect f = SeenRect(i);
        if (!Paint.ShadowRect(f).Union(f.Inflate(Look.EarHeight + 3)).Overlaps(r) || f.W < 8 || f.H < 8)
            return;
        bool focused = i == Wm.Focus, decorated = Wm.Decorated(i);
        bool whole = (w->Snap == Snap.Max || w->Snap == Snap.Full) && Overview.Amount->V == 0;
        int radius = whole ? 0 : Look.Radius;
        if (!whole)
            Paint.Shadow(b, f, (focused ? 170u : 100u) * alpha / 255);

        bool shrunk = Overview.Amount->V > 0 || alpha < 255;
        int title = 0;
        if (decorated) {
            title = shrunk && w->Target.W > 0 ? Look.TitleHeight * f.W / w->Target.W : Look.TitleHeight;
            if (title > Look.TitleHeight)
                title = Look.TitleHeight;
            title = (int)(title * (1 - Maths.Clamp(Overview.Amount->V, 0, 1)));   // the overview has labels instead
            if (title < 1)
                title = 1;
            Paint.Round(b, f, radius, whole ? Look.Frame : focused ? Look.OutlineFocused : Look.Outline, alpha);
            Paint.Round(b, new Rect(f.X + 1, f.Y + 1, f.W - 2, title), radius - 1, Look.Frame, alpha, 3);
            if (w->Ears.V > 0.02 && !whole)
                DrawEars(b, f, w->Ears.V, alpha);
            if (title > Look.TitleHeight - 4)
                DrawTitle(b, i, f, focused, alpha);
        }

        // The content: as it is when the sizes agree, stretched while the client has not caught up yet.
        Rect box = decorated ? new Rect(f.X + 1, f.Y + title, f.W - 2, f.H - title - 1) : f;
        if (box.IsEmpty)
            return;
        Canvas content = new Canvas(s->Pixels, s->Width, s->Height, s->Width);
        Rect target = Wm.Inside(i, w->Target);
        Rect from = content.Bounds, to = box;
        int corners = decorated && title > 1 ? 12 : 15;
        if ((!w->Pending || Shell.Resizing == i) && target.W > 0 && target.H > 0 && (target.W != s->Width || target.H != s->Height)) {
            from.W = s->Width < target.W ? s->Width : target.W;
            from.H = s->Height < target.H ? s->Height : target.H;
            to.W = (int)((long)box.W * from.W / target.W);
            to.H = (int)((long)box.H * from.H / target.H);
            // Smaller than its place (whole characters, a minimum…): its own background fills the rest.
            uint fill = s->Pixels[(long)s->Width * s->Height - 1];
            Paint.Round(b, box, whole ? 0 : radius - 1, fill, alpha, corners);
        }
        Paint.Surface(b, &content, from, to, whole ? 0 : radius - 1, corners, alpha, Still);
    }

    /// The focused window is the one with ears.
    static void DrawEars(Canvas* b, Rect f, double grown, uint alpha)
    {
        double h = Look.EarHeight * grown, y = f.Y;
        double x = f.X + 18;
        Paint.Triangle(b, x - 1, y + 2, x + 3, y - h - 1, x + 17, y + 2, Look.OutlineFocused, alpha);
        Paint.Triangle(b, x + 25, y + 2, x + 39, y - h - 1, x + 43, y + 2, Look.OutlineFocused, alpha);
        Paint.Triangle(b, x + 0.6, y + 3, x + 3.8, y - h + 0.6, x + 14.5, y + 3, Look.Frame, alpha);
        Paint.Triangle(b, x + 27.5, y + 3, x + 38.2, y - h + 0.6, x + 41.4, y + 3, Look.Frame, alpha);
        Paint.Triangle(b, x + 3.6, y + 1, x + 5.2, y - h + 4, x + 9.6, y + 1, Look.Accent, alpha);
        Paint.Triangle(b, x + 32.4, y + 1, x + 36.8, y - h + 4, x + 38.4, y + 1, Look.Accent, alpha);
    }

    /// 0 close, 1 maximise, 2 minimise.
    public static Rect ButtonRect(int i, Rect f, int which)
    {
        int slot = which == 2 && !Wm.Resizable(i) ? 1 : which;   // no maximise: close the gap
        return new Rect(f.Right - 6 - 28 * (slot + 1), f.Y + 5, 28, 24);
    }

    static void DrawTitle(Canvas* b, int i, Rect f, bool focused, uint alpha)
    {
        if (b->Clip.Y >= f.Y + Look.TitleHeight)
            return;
        ServerWindow* s = WindowServer.Get(i);
        int middle = f.Y + Look.TitleHeight / 2;
        Look.Icon(b, Look.IconFor(s->Title), f.X + 21, middle, focused ? Look.Accent : Look.TextQuiet, alpha);
        Look.Ui->Draw(b, f.X + 38, middle, s->Title, focused ? Look.Text : Look.TextQuiet, alpha, f.W - 38 - 100);
        for (int which = 0; which < 3; which++) {
            if (which == 1 && !Wm.Resizable(i))
                continue;
            Rect r = ButtonRect(i, f, which);
            bool hover = Shell.HoverArea == (Area)((int)Area.Close + which) && Shell.HoverIndex == i;
            bool pressed = hover && Shell.Pressed;
            if (hover)
                Paint.Round(b, pressed ? r.Inflate(-1) : r, Look.SmallRadius, which == 0 ? Look.Bad : pressed ? Look.Selected : Look.Hover, alpha);
            uint ink = hover ? (which == 0 ? Look.AccentInk : Look.Text) : Look.TextQuiet;
            double x = r.X + r.W / 2, y = r.Y + r.H / 2;
            if (which == 0) {
                b->LineAA(x - 4, y - 4, x + 4, y + 4, 1.5, ink, alpha);
                b->LineAA(x - 4, y + 4, x + 4, y - 4, 1.5, ink, alpha);
            } else if (which == 1) {
                int size = Wm.Wins[i].Snap == Snap.Max ? 7 : 9;
                Paint.Round(b, new Rect((int)x - size / 2, (int)y - size / 2, size, size), 2, ink, alpha);
                Paint.Round(b, new Rect((int)x - size / 2 + 1, (int)y - size / 2 + 1, size - 2, size - 2), 1,
                    hover ? (pressed ? Look.Selected : Look.Hover) : Look.Frame, alpha);
            } else {
                b->LineAA(x - 4.5, y, x + 4.5, y, 1.5, ink, alpha);
            }
        }
    }
}
