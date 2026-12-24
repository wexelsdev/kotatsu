// Notifications: cards that slide in under the bar on the right and go by themselves. A click sends one away and
// brings up the window of the program it came from. While the screen is locked they wait.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public unsafe struct Toast
{
    public bool Used;
    public bool Leaving;
    public int Window;               // who sent it, or -1
    public int Icon;
    public int Lines;                // of the text
    public ulong Until;
    public Spring Shown;             // 0 off the screen … 1 in place
    public Spring Y;
    public fixed byte Title[64];
    public fixed byte Body[Protocol.MaxNote];
}

public static unsafe class Toasts
{
    const int Max = 4, Width = 330, Pad = 14, TextX = 44, LineHeight = 17, MaxLines = 4, Gap = 10;
    const ulong Life = 5000, LifePerLine = 1200;

    static Toast* _toasts;
    static int* _order;              // newest first
    static int _count;

    public static void Start()
    {
        _toasts = Memory.NewArray<Toast>(Max);
        _order = Memory.NewArray<int>(Max);
    }

    // ---------------------------------------------------------------- coming and going

    /// Something the desktop itself has to say.
    public static void Say(string title, byte* body, int icon) => Add(Str.Bytes(title), body, icon, -1);

    public static void Say(string title, string body, int icon) => Add(Str.Bytes(title), Str.Bytes(body), icon, -1);

    public static void Add(byte* title, byte* body, int icon, int window)
    {
        if (_count == Max)
            Remove(_order[Max - 1]);   // the oldest makes room
        int slot = 0;
        while (_toasts[slot].Used)
            slot++;
        Toast* t = &_toasts[slot];
        *t = default;
        t->Used = true;
        t->Window = window;
        t->Icon = icon;
        Text head = new Text(t->Title, 64), text = new Text(t->Body, Protocol.MaxNote);
        head.Write(title);
        text.Write(body);
        byte* line = stackalloc byte[Protocol.MaxNote];
        byte* p = t->Body;
        while (t->Lines < MaxLines && Line(ref p, line, false))
            t->Lines++;
        t->Until = Time.UptimeMs() + Life + (ulong)t->Lines * LifePerLine;
        for (int k = _count; k > 0; k--)
            _order[k] = _order[k - 1];
        _order[0] = slot;
        _count++;
        Motion.Jump(&t->Shown, 0);
        Motion.Go(&t->Shown, 1);
        Motion.Jump(&t->Y, Look.BarHeight + 12 + Sound.Room);
        Arrange();
        Damage(t);
    }

    static void Remove(int slot)
    {
        Damage(&_toasts[slot]);
        _toasts[slot].Used = false;
        int n = 0;
        for (int k = 0; k < _count; k++) {
            if (_order[k] != slot)
                _order[n++] = _order[k];
        }
        _count = n;
        Arrange();
    }

    static void Leave(int slot)
    {
        _toasts[slot].Leaving = true;
        Motion.Go(&_toasts[slot].Shown, 0);
        Arrange();
        Damage(&_toasts[slot]);
        Shell.Wake();
    }

    /// The window is gone: a click cannot lead there any more.
    public static void Forget(int window)
    {
        for (int i = 0; i < Max; i++) {
            if (_toasts[i].Window == window)
                _toasts[i].Window = -1;
        }
    }

    static int Height(Toast* t) => 40 + (t->Lines > 0 ? t->Lines * LineHeight + 6 : 0);

    public static void Arrange()
    {
        int y = Look.BarHeight + 12 + Sound.Room;
        for (int k = 0; k < _count; k++) {
            Toast* t = &_toasts[_order[k]];
            if (t->Leaving)
                continue;
            Motion.Go(&t->Y, y);
            y += Height(t) + Gap;
        }
        Shell.Wake();
    }

    // ---------------------------------------------------------------- places and time

    static Rect Box(Toast* t) =>
        new Rect(Shell.Width - 12 - Width + (int)((1 - t->Shown.V) * 40), Motion.Round(t->Y.V), Width, Height(t));

    static void Damage(Toast* t) => Compositor.Add(Paint.ShadowRect(Box(t).Inflate(3)));

    /// The card at a place on the screen, or -1.
    public static int At(int x, int y)
    {
        for (int k = 0; k < _count; k++) {
            Toast* t = &_toasts[_order[k]];
            if (!t->Leaving && Box(t).Contains(x, y))
                return _order[k];
        }
        return -1;
    }

    public static void DamageAt(int slot)
    {
        if (slot >= 0 && _toasts[slot].Used)
            Damage(&_toasts[slot]);
    }

    public static void Click(int slot)
    {
        int window = _toasts[slot].Window;
        Leave(slot);
        if (window >= 0 && Wm.Alive(window)) {
            if (Overview.Open)
                Overview.Close();
            Wm.Activate(window);
        }
    }

    /// Milliseconds until the next one goes.
    public static long Tick(ulong now)
    {
        long next = 1000;
        for (int i = 0; i < Max; i++) {
            Toast* t = &_toasts[i];
            if (!t->Used || t->Leaving)
                continue;
            // Not while it cannot be seen or is being read.
            if ((Lock.Open || Shell.HoverArea == Area.Toast && Shell.HoverIndex == i) && t->Until < now + 2000)
                t->Until = now + 2000;
            if (now >= t->Until)
                Leave(i);
            else if ((long)(t->Until - now) < next)
                next = (long)(t->Until - now);
        }
        return next;
    }

    public static bool Step(double seconds)
    {
        bool moving = false;
        for (int i = 0; i < Max; i++) {
            Toast* t = &_toasts[i];
            if (!t->Used)
                continue;
            Rect before = Box(t);
            bool shown = Motion.Step(&t->Shown, seconds, 0.01), y = Motion.Step(&t->Y, seconds, 0.4);
            if (shown || y) {
                Compositor.Add(Paint.ShadowRect(before.Inflate(3)));
                Damage(t);
                moving = true;
            }
            if (t->Leaving && t->Shown.V <= 0.01)
                Remove(i);
        }
        return moving;
    }

    // ---------------------------------------------------------------- drawing

    /// Cuts the next line that fits off `p` into `line`, between words where it can. `last`: everything that is left.
    static bool Line(ref byte* p, byte* line, bool last)
    {
        const int Room = Width - TextX - Pad;
        while (*p == ' ')
            p++;
        if (*p == 0)
            return false;
        int n = 0, space = 0;
        byte* s = p;
        while (*s != 0 && *s != '\n') {
            byte* next = s;
            Font.NextCodepoint(ref next);
            if (*s == ' ')
                space = n;
            int before = n;
            while (s < next)
                line[n++] = *s++;
            line[n] = 0;
            if (last || Look.Small->Measure(line) <= Room)
                continue;
            n = space > 0 ? space : before > 0 ? before : n;
            line[n] = 0;
            p += n;
            return true;
        }
        line[n] = 0;
        p = *s == '\n' ? s + 1 : s;
        return true;
    }

    public static void Draw(Canvas* b)
    {
        byte* line = stackalloc byte[Protocol.MaxNote];
        for (int k = _count - 1; k >= 0; k--) {
            int slot = _order[k];
            Toast* t = &_toasts[slot];
            uint alpha = Motion.Alpha(t->Shown.V);
            Rect box = Box(t);
            if (alpha == 0 || !Paint.ShadowRect(box).Overlaps(b->Clip))
                continue;
            bool hover = Shell.HoverArea == Area.Toast && Shell.HoverIndex == slot;
            Paint.Shadow(b, box, 170 * alpha / 255);
            Paint.Panel(b, box.Inflate(1), Look.Radius, hover ? Look.Hover : Look.Frame, 0x5A5376, alpha);
            Look.Icon(b, t->Icon, box.X + 23, box.Y + 20, Look.Accent, alpha);
            Look.Ui->Draw(b, box.X + TextX, box.Y + 20, t->Title, Look.Text, alpha, Width - TextX - Pad);
            byte* p = t->Body;
            for (int n = 0; n < t->Lines && Line(ref p, line, n == MaxLines - 1); n++)
                Look.Small->Draw(b, box.X + TextX, box.Y + 44 + n * LineHeight, line, Look.TextQuiet, alpha, Width - TextX - Pad);
        }
    }
}
