// All windows of a workspace side by side, and the workspaces below: click to go there, drag a window to another
// workspace. The windows themselves fly to their places (Wm.Aim), nothing is a picture of them.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Overview
{
    const int CellHeight = 92, CellGap = 16, Margin = 22, Label = 30, Space = 26;

    public static bool Open;
    public static Spring* Amount;      // 0 closed … 1 open
    public static int Selected = -1;   // window
    public static int Dragged = -1;
    static Rect* _places;

    public static void Start()
    {
        Amount = Memory.New<Spring>();
        _places = Memory.NewArray<Rect>(WindowServer.MaxWindows);
    }

    public static void Toggle()
    {
        if (Open)
            Close();
        else
            Show();
    }

    static void Show()
    {
        Shell.EndDrag();
        Open = true;
        Selected = Wm.Focus;
        Motion.Go(Amount, 1);
        Wm.Arrange();
        Bar.Changed();
        Shell.UpdateHover();
    }

    public static void Close()
    {
        Open = false;
        Dragged = -1;
        Motion.Go(Amount, 0);
        Wm.Arrange();
        Bar.Changed();
        Compositor.DamageAll();
        Shell.UpdateHover();
    }

    static int CellWidth()
    {
        int n = Config.Workspaces, fits = (Shell.Width - 96 - (n - 1) * CellGap) / n;
        int w = CellHeight * Shell.Width / Shell.Height;
        return w < fits ? w : fits;
    }

    public static Rect Cell(int workspace)
    {
        int w = CellWidth(), n = Config.Workspaces;
        int x = (Shell.Width - n * w - (n - 1) * CellGap) / 2;
        int h = w * Shell.Height / Shell.Width;
        return new Rect(x + workspace * (w + CellGap), Shell.Height - Margin - (CellHeight + h) / 2, w, h);
    }

    public static void DamageStrip() =>
        Compositor.Add(new Rect(0, Shell.Height - CellHeight - Margin - 4, Shell.Width, CellHeight + 8));

    /// Finds the grid in which the smallest picture is as large as possible.
    public static void Layout()
    {
        int n = 0;
        for (int k = 0; k < Wm.TileCount; k++) {
            if (Wm.Shown(Wm.Tiles[k]))
                n++;
        }
        if (n == 0)
            return;
        Rect a = new Rect(48, Look.BarHeight + 28, Shell.Width - 96, Shell.Height - Look.BarHeight - 28 - CellHeight - Margin - 24);
        int bestColumns = 1;
        double best = -1;
        for (int columns = 1; columns <= n; columns++) {
            double least = 1;
            for (int k = 0; k < Wm.TileCount; k++) {
                if (Wm.Shown(Wm.Tiles[k]))
                    least = Maths.Min(least, Fit(Bare(Wm.Tiles[k]), a, columns, (n + columns - 1) / columns));
            }
            if (least > best) {
                best = least;
                bestColumns = columns;
            }
        }
        int rows = (n + bestColumns - 1) / bestColumns, at = 0;
        int cw = (a.W - (bestColumns - 1) * Space) / bestColumns, ch = (a.H - (rows - 1) * Space) / rows;
        for (int k = 0; k < Wm.TileCount; k++) {
            int i = Wm.Tiles[k];
            if (!Wm.Shown(i))
                continue;
            int row = at / bestColumns, column = at % bestColumns;
            int inRow = row == rows - 1 ? n - row * bestColumns : bestColumns;
            int x0 = a.X + (a.W - inRow * cw - (inRow - 1) * Space) / 2;
            Rect t = Bare(i);
            double s = Fit(t, a, bestColumns, rows);
            int w = (int)(t.W * s), h = (int)(t.H * s);
            _places[i] = new Rect(x0 + column * (cw + Space) + (cw - w) / 2, a.Y + row * (ch + Space) + (ch - Label - h) / 2, w, h);
            at++;
        }
        if (Selected >= 0 && !Wm.Shown(Selected))
            Selected = Wm.Top(-1);
    }

    /// The window without its title bar: only the content shows here.
    static Rect Bare(int i) => Wm.Inside(i, Wm.Wins[i].Target).Inflate(1);

    static double Fit(Rect t, Rect a, int columns, int rows)
    {
        double cw = (a.W - (columns - 1) * Space) / columns, ch = (a.H - (rows - 1) * Space) / rows - Label;
        return Maths.Min(0.85, Maths.Min(cw / t.W, ch / t.H));
    }

    public static Rect Place(int i)
    {
        if (i != Dragged)
            return _places[i];
        // carried by the pointer, small enough to see where it goes
        Rect t = Wm.Wins[i].Target;
        int w = 110, h = t.W > 0 ? 110 * t.H / t.W : 80;
        return new Rect(Shell.PointerX - w / 2, Shell.PointerY - h / 2, w, h);
    }

    public static Rect CloseRect(int i)
    {
        Rect f = _places[i];
        return new Rect(f.Right - 14, f.Y - 12, 26, 26);
    }

    public static Area HitTest(int x, int y, out int index)
    {
        index = -1;
        for (int n = 0; n < Config.Workspaces; n++) {
            if (Cell(n).Contains(x, y)) {
                index = n;
                return Area.Cell;
            }
        }
        for (int k = Wm.StackCount - 1; k >= 0; k--) {
            int i = Wm.Stack[k];
            if (!Wm.Shown(i))
                continue;
            if (CloseRect(i).Contains(x, y)) {
                index = i;
                return Area.ThumbClose;
            }
            Rect f = _places[i];
            if (new Rect(f.X, f.Y, f.W, f.H + Label).Contains(x, y)) {
                index = i;
                return Area.Thumb;
            }
        }
        return Area.None;
    }

    // ---------------------------------------------------------------- keyboard

    public static void OnKey(ushort code)
    {
        if (code == Keys.Escape) {
            Close();
        } else if (code == Keys.Enter) {
            int i = Selected;
            Close();
            if (i >= 0)
                Wm.Activate(i);
        } else if (code == Keys.Delete) {
            if (Selected >= 0)
                WindowServer.SendClose(Selected);
        } else if (code >= 2 && code < 2 + Config.Workspaces) {
            Wm.GoTo(code - 2);
        } else if (code == Keys.Left || code == Keys.Right || code == Keys.Up || code == Keys.Down) {
            Select(code);
        }
    }

    static void Select(ushort code)
    {
        if (Selected < 0) {
            Selected = Wm.Top(-1);
            Compositor.DamageAll();
            return;
        }
        Rect f = _places[Selected];
        int fx = f.X + f.W / 2, fy = f.Y + f.H / 2, best = -1;
        long nearest = 0;
        for (int k = 0; k < Wm.TileCount; k++) {
            int i = Wm.Tiles[k];
            if (i == Selected || !Wm.Shown(i))
                continue;
            long dx = _places[i].X + _places[i].W / 2 - fx, dy = _places[i].Y + _places[i].H / 2 - fy;
            long along = code == Keys.Left ? -dx : code == Keys.Right ? dx : code == Keys.Up ? -dy : dy;
            long aside = code == Keys.Left || code == Keys.Right ? dy : dx;
            long d = along * along + 4 * aside * aside;
            if (along > 20 && (best < 0 || d < nearest)) {
                best = i;
                nearest = d;
            }
        }
        if (best >= 0) {
            Selected = best;
            Compositor.DamageAll();
        }
    }

    // ---------------------------------------------------------------- drawing

    public static void DrawStrip(Canvas* b)
    {
        uint alpha = Motion.Alpha(Amount->V);
        for (int n = 0; n < Config.Workspaces; n++) {
            Rect c = Cell(n);
            c.Y += (int)((1 - Amount->V) * 60);   // comes up from the edge
            if (!c.Inflate(3).Overlaps(b->Clip))
                continue;
            bool hover = Shell.HoverArea == Area.Cell && Shell.HoverIndex == n;
            bool here = n == Wm.Current;
            Paint.Round(b, c.Inflate(here || hover ? 3 : 1), 10, here ? Look.Accent : hover ? 0x8C86A8 : Look.Outline, alpha);
            Paint.Surface(b, Wallpaper.Small, Wallpaper.Small->Bounds, c, 8, 15, alpha, false);
            Rect clip = b->Clip;
            b->Clip = clip.Intersect(c);
            for (int k = 0; k < Wm.StackCount; k++) {
                int i = Wm.Stack[k];
                ServerWindow* s = WindowServer.Get(i);
                if (!Wm.Alive(i) || s->Minimized || Wm.Wins[i].Workspace != n || i == Dragged)
                    continue;
                Rect t = Wm.Wins[i].Target;
                Rect m = new Rect(c.X + t.X * c.W / Shell.Width, c.Y + t.Y * c.H / Shell.Height, t.W * c.W / Shell.Width, t.H * c.H / Shell.Height);
                Canvas content = new Canvas(s->Pixels, s->Width, s->Height, s->Width);
                Paint.Round(b, m, 3, i == Wm.Focus ? Look.OutlineFocused : Look.Outline, alpha);
                Paint.Surface(b, &content, content.Bounds, m.Inflate(-1), 2, 15, alpha, true);
            }
            b->Clip = clip;
        }
    }

    public static void DrawLabels(Canvas* b)
    {
        uint alpha = Motion.Alpha(Amount->V * 2 - 1);   // once the windows are nearly there
        if (alpha == 0 || !Open)
            return;
        int shown = 0;
        for (int k = 0; k < Wm.TileCount; k++) {
            int i = Wm.Tiles[k];
            if (!Wm.Shown(i))
                continue;
            shown++;
            if (i == Dragged)
                continue;
            Rect f = Compositor.SeenRect(i);
            bool hover = (Shell.HoverArea == Area.Thumb || Shell.HoverArea == Area.ThumbClose) && Shell.HoverIndex == i;
            bool selected = i == Selected;
            byte* title = WindowServer.Get(i)->Title;
            int w = Look.Ui->Measure(title);
            int room = f.W > 160 ? f.W : 160;
            if (w > room)
                w = room;
            Rect label = new Rect(f.X + f.W / 2 - w / 2 - 10, f.Bottom + 8, w + 20, 24);
            if (selected || hover)
                Paint.Round(b, label, Look.SmallRadius, selected ? Look.Accent : Look.Hover, alpha);
            Look.Ui->Draw(b, label.X + 10, label.Y + 12, title, selected ? Look.AccentInk : Look.Text, alpha, w + 1);
            if (hover) {
                Rect c = CloseRect(i);
                bool on = Shell.HoverArea == Area.ThumbClose;
                Paint.Panel(b, c, 13, on ? Look.Bad : Look.Selected, on ? Look.Bad : 0x6A6386, alpha);
                uint ink = on ? Look.AccentInk : Look.Text;
                double x = c.X + 13, y = c.Y + 13;
                b->LineAA(x - 4, y - 4, x + 4, y + 4, 1.6, ink, alpha);
                b->LineAA(x - 4, y + 4, x + 4, y - 4, 1.6, ink, alpha);
            }
        }
        if (shown == 0)
            Look.Ui->DrawCentered(b, new Rect(0, Look.BarHeight, Shell.Width, Cell(0).Y - Look.BarHeight), Str.Bytes("No windows on this workspace"), Look.TextQuiet, alpha);
    }
}
