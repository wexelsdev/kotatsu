// The bar along the top: the cat (launcher), workspaces, the windows of this one, layout, overview, clock.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Bar
{
    const int CatX = 6, CatWidth = 40, SpacesX = 54, SpaceWidth = 28, TaskMax = 190, TaskGap = 4;
    const int LookSteps = 16;

    static Canvas* _ground;       // blurred wallpaper with the bar's tint: only wallpaper is ever behind the bar
    static Rect* _tasks;          // window → its button
    static int _look = -1;        // direction of the cat's eyes, 0…15; -1 straight ahead
    static bool _asleep;          // eyes closed (a blink)
    static ulong _nextBlink = 5000;

    public static Rect Area() => new Rect(0, 0, Shell.Width, Look.BarHeight);

    /// A fullscreen window has the whole screen to itself.
    public static bool Visible => Overview.Open || Wm.Focus < 0 || Wm.Wins[Wm.Focus].Snap != Snap.Full;

    public static void Start()
    {
        _tasks = Memory.NewArray<Rect>(WindowServer.MaxWindows);
        _ground = Memory.New<Canvas>();
        *_ground = Canvas.Create(Shell.Width, Look.BarHeight);
        NewWallpaper();
    }

    public static void NewWallpaper()
    {
        Paint.Frost(Wallpaper.Sharp, Area(), _ground, Look.Bar, 190);
    }

    public static void Changed() => Compositor.Add(Area());

    // ---------------------------------------------------------------- places

    public static Rect CatRect() => new Rect(CatX, 4, CatWidth, Look.BarHeight - 8);

    static Rect SpaceRect(int n) => new Rect(SpacesX + n * SpaceWidth, 4, SpaceWidth, Look.BarHeight - 8);

    static int TasksX() => SpacesX + Config.Workspaces * SpaceWidth + 12;

    static Rect ClockRect() => new Rect(Shell.Width - 150, 0, 150, Look.BarHeight);

    public static Rect VolumeRect() => new Rect(Shell.Width - 150 - 32, 4, 32, Look.BarHeight - 8);

    /// The buttons left of the clock; without a sound device they move up.
    static Rect ButtonRect(int n) => new Rect(Shell.Width - 150 - 32 * (n + (Sound.Available ? 1 : 0)), 4, 32, Look.BarHeight - 8);

    static Rect OverviewRect() => ButtonRect(1);

    static Rect LayoutRect() => ButtonRect(2);

    static bool Listed(int i) => Wm.Alive(i) && Wm.Wins[i].Workspace == Wm.Current;

    /// As wide as its title, up to a limit.
    static int TaskWidth(int i)
    {
        int w = Look.Ui->Measure(WindowServer.Get(i)->Title) + 30 + 12;
        return w > TaskMax ? TaskMax : w;
    }

    /// The buttons' places, all at once; they share the room equally when it is short.
    static void LayOut()
    {
        int x = TasksX(), room = LayoutRect().X - 12 - x, sum = 0, count = 0;
        for (int k = 0; k < Wm.TileCount; k++) {
            if (Listed(Wm.Tiles[k])) {
                sum += TaskWidth(Wm.Tiles[k]) + TaskGap;
                count++;
            }
        }
        for (int k = 0; k < Wm.TileCount; k++) {
            int i = Wm.Tiles[k];
            if (!Listed(i))
                continue;
            int w = sum > room ? room / count - TaskGap : TaskWidth(i);
            _tasks[i] = new Rect(x, 4, w, Look.BarHeight - 8);
            x += w + TaskGap;
        }
    }

    /// Where window `i` goes when it is minimised.
    public static Rect TaskSpot(int i)
    {
        LayOut();
        return Listed(i) ? _tasks[i] : new Rect(TasksX(), 4, 80, Look.BarHeight - 8);
    }

    public static Area HitTest(int x, int y, out int index)
    {
        index = -1;
        // Up to the screen's edge: targets at the top need no aim.
        if (y < 0 || y >= Look.BarHeight)
            return Kotatsu.Area.None;
        if (x < CatRect().Right)
            return Kotatsu.Area.Cat;
        for (int n = 0; n < Config.Workspaces; n++) {
            Rect r = SpaceRect(n);
            if (x >= r.X && x < r.Right) {
                index = n;
                return Kotatsu.Area.Space;
            }
        }
        if (Sound.Available && x >= VolumeRect().X && x < VolumeRect().Right)
            return Kotatsu.Area.Volume;
        if (x >= LayoutRect().X && x < LayoutRect().Right)
            return Kotatsu.Area.Layout;
        if (x >= OverviewRect().X && x < OverviewRect().Right)
            return Kotatsu.Area.OverviewButton;
        LayOut();
        for (int k = 0; k < Wm.TileCount; k++) {
            if (!Listed(Wm.Tiles[k]))
                continue;
            Rect r = _tasks[Wm.Tiles[k]];
            if (x >= r.X && x < r.Right) {
                index = Wm.Tiles[k];
                return Kotatsu.Area.Task;
            }
        }
        return Kotatsu.Area.Bar;
    }

    // ---------------------------------------------------------------- the cat

    /// Eyes follow the pointer.
    public static void PointerMoved(int x, int y)
    {
        double dx = x - (CatX + CatWidth / 2), dy = y - Look.BarHeight / 2;
        int look = -1;
        if (dx * dx + dy * dy > 20 * 20)
            look = (int)(Maths.Atan2(dy, dx) / (2 * Maths.Pi) * LookSteps + LookSteps + 0.5) % LookSteps;
        if (look == _look)
            return;
        _look = look;
        Compositor.Add(CatRect());
    }

    /// Milliseconds until the cat wants to blink or to open its eyes again.
    public static long Tick(ulong now)
    {
        if (!Motion.Enabled)
            return 1000;
        if (now >= _nextBlink) {
            _asleep = !_asleep;
            _nextBlink = now + (_asleep ? 130ul : 4000 + now % 5000);
            Compositor.Add(CatRect());
        }
        return (long)(_nextBlink - now);
    }

    // ---------------------------------------------------------------- drawing

    static void Back(Canvas* b, Rect r, Area area, int index, bool on)
    {
        bool hover = Shell.HoverArea == area && Shell.HoverIndex == index;
        if (hover && Shell.Pressed)
            Paint.Round(b, r.Inflate(-1), Look.SmallRadius, Look.Selected);
        else if (on || hover)
            Paint.Round(b, r, Look.SmallRadius, on ? Look.Selected : Look.Hover);
    }

    public static void Draw(Canvas* b)
    {
        Rect all = Area();
        b->Blit(_ground, all, 0, 0);
        int middle = Look.BarHeight / 2;

        Rect cat = CatRect();
        if (b->Clip.Overlaps(cat)) {
            Back(b, cat, Kotatsu.Area.Cat, -1, Launcher.Open);
            double a = _look * 2 * Maths.Pi / LookSteps;
            double lx = _look < 0 ? 0 : Maths.Cos(a) * 1.5, ly = _look < 0 ? 0 : Maths.Sin(a) * 1.3;
            Look.Cat(b, cat.X + cat.W / 2, middle + 2.5, 8.5, Look.Accent, Look.AccentInk, lx, ly, _asleep ? 0 : 1);
        }

        // workspaces: the marker slides with the view
        double at = Maths.Clamp(Wm.Camera->V, 0, Config.Workspaces - 1);
        Rect marker = new Rect(SpacesX + Motion.Round(at * SpaceWidth) + 2, middle - 12, SpaceWidth - 4, 24);
        for (int n = 0; n < Config.Workspaces; n++) {
            if (Shell.HoverArea == Kotatsu.Area.Space && Shell.HoverIndex == n)
                Paint.Round(b, new Rect(SpaceRect(n).X + 2, middle - 12, SpaceWidth - 4, 24), Look.SmallRadius, Look.Hover);
        }
        Paint.Round(b, marker, Look.SmallRadius, Look.Accent);
        byte* digit = stackalloc byte[2];
        for (int n = 0; n < Config.Workspaces; n++) {
            digit[0] = (byte)('1' + n);
            Rect r = SpaceRect(n);
            bool here = Maths.Abs(at - n) < 0.5;
            bool used = false;
            for (int k = 0; k < Wm.TileCount && !used; k++)
                used = Wm.Alive(Wm.Tiles[k]) && Wm.Wins[Wm.Tiles[k]].Workspace == n;
            Look.Ui->DrawCentered(b, r, digit, here ? Look.AccentInk : used ? Look.Text : 0x8782A0);
            if (used && !here)
                Paint.Round(b, new Rect(r.X + r.W / 2 - 2, r.Bottom - 3, 4, 2), 1, Look.Accent);
        }

        // windows
        LayOut();
        for (int k = 0; k < Wm.TileCount; k++) {
            int i = Wm.Tiles[k];
            if (!Listed(i))
                continue;
            Rect r = _tasks[i];
            if (r.W < 28 || !r.Overlaps(b->Clip))
                continue;
            ServerWindow* s = WindowServer.Get(i);
            Back(b, r, Kotatsu.Area.Task, i, i == Wm.Focus);
            Look.Icon(b, Look.IconFor(s->Title), r.X + 15, middle, i == Wm.Focus ? Look.Accent : Look.TextQuiet, s->Minimized ? 130u : 255u);
            if (r.W > 60)
                Look.Ui->Draw(b, r.X + 30, middle, s->Title, i == Wm.Focus ? Look.Text : Look.TextQuiet, s->Minimized ? 170u : 255u, r.W - 40);
        }

        Rect layout = LayoutRect(), overview = OverviewRect();
        Back(b, layout, Kotatsu.Area.Layout, -1, false);
        Look.Icon(b, Wm.Tiled[Wm.Current] ? Look.IconTiled : Look.IconFloating, layout.X + 16, middle, Wm.Tiled[Wm.Current] ? Look.Accent : Look.TextQuiet);
        Back(b, overview, Kotatsu.Area.OverviewButton, -1, Overview.Open);
        Look.Icon(b, Look.IconOverview, overview.X + 16, middle, Overview.Open ? Look.Accent : Look.TextQuiet);

        if (Sound.Available) {
            Rect volume = VolumeRect();
            Back(b, volume, Kotatsu.Area.Volume, -1, Sound.Open);
            Look.Icon(b, Sound.Icon(), volume.X + 16, middle, Sound.Open ? Look.Accent : Look.TextQuiet);
        }

        // clock
        byte* text = stackalloc byte[32];
        Text t = new Text(text, 32);
        DateTime now = Clock.Today();
        t.Write($"{now.Hour:D2}:{now.Minute:D2}");
        int right = Shell.Width - 14;
        int w = Look.Ui->Measure(text);
        Look.Ui->Draw(b, right - w, middle, text, Look.Text);
        Text d = new Text(text, 32);
        byte* day = Str.Bytes(Clock.DayName(now.WeekDay));
        byte* month = Str.Bytes(Clock.MonthName(now.Month));
        for (int i = 0; i < 3; i++)
            d.WriteChar(day[i]);
        d.Write($" {now.Day} ");
        for (int i = 0; i < 3; i++)
            d.WriteChar(month[i]);
        int dw = Look.Ui->Measure(text);
        Look.Ui->Draw(b, right - w - 10 - dw, middle, text, Look.TextQuiet);
    }
}
