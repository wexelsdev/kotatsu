// Where windows are. Each has a target — the rectangle its workspace, snapping, tiling or the overview gives it —
// and a visible rectangle on springs that is always on its way there. Policy only ever changes targets
// (Arrange); movement follows by itself, whatever the reason was.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public enum Snap { None, Left, Right, TopLeft, TopRight, BottomLeft, BottomRight, Max, Full }

/// The desktop's side of a window (same index as WindowServer's).
public unsafe struct Win
{
    public int Workspace;
    public Rect Float;        // frame when nothing else places it
    public Snap Snap;
    public bool KeepFloating; // not part of the tiling
    public Rect Target;       // frame on its workspace
    public Rect Aim;          // where the visible frame goes: Target, or its place in the overview…
    public SpringRect Seen;   // the visible frame
    public Spring Alpha;
    public Spring Ears;       // 0…1: cat ears of the focused window
    public bool Moving;       // some spring is not at rest
    public bool Pending;      // asked the client for a size, no answer yet
    public ulong PendingSince;
    public int AskedW, AskedH;
    public int Questions;     // sizes asked for and not answered
    public bool Hidden;       // minimised and gone from sight
}

public static unsafe class Wm
{
    public const int MinWidth = 200, MinHeight = 120;

    public static Win* Wins;
    public static int* Stack;          // bottom first
    public static int StackCount;
    public static int* Tiles;          // tiling order: the first is the master
    public static int TileCount;
    public static int Focus = -1;
    public static int Current;         // workspace
    public static bool* Tiled;         // per workspace
    public static double* Ratio;       // master's share, per workspace
    public static Spring* Camera;      // the workspace in view, sliding between them

    public static void Start()
    {
        Wins = Memory.NewArray<Win>(WindowServer.MaxWindows);
        Stack = Memory.NewArray<int>(WindowServer.MaxWindows);
        Tiles = Memory.NewArray<int>(WindowServer.MaxWindows);
        Tiled = Memory.NewArray<bool>(9);
        Ratio = Memory.NewArray<double>(9);
        Camera = Memory.New<Spring>();
        for (int i = 0; i < 9; i++) {
            Tiled[i] = Config.Tiling;
            Ratio[i] = 0.55;
        }
    }

    // ---------------------------------------------------------------- facts

    public static bool Alive(int i)
    {
        ServerWindow* w = WindowServer.Get(i);
        return w != null && w->Used && !w->Dying && w->Visible;
    }

    public static bool Decorated(int i) =>
        (WindowServer.Get(i)->Flags & Protocol.FlagNoDecorations) == 0 && Wins[i].Snap != Snap.Full;

    public static bool Resizable(int i) => (WindowServer.Get(i)->Flags & Protocol.FlagFixedSize) == 0;

    /// On the current workspace and not minimised.
    public static bool Shown(int i) => Alive(i) && !WindowServer.Get(i)->Minimized && Wins[i].Workspace == Current;

    public static bool InTiling(int i) =>
        Alive(i) && Tiled[Wins[i].Workspace] && !Wins[i].KeepFloating && Resizable(i) && Decorated(i)
        && !WindowServer.Get(i)->Minimized && Wins[i].Snap != Snap.Max;

    /// Content of a frame.
    public static Rect Inside(int i, Rect f) =>
        Decorated(i) ? new Rect(f.X + 1, f.Y + Look.TitleHeight, f.W - 2, f.H - Look.TitleHeight - 1) : f;

    public static Rect FrameFor(int i, int x, int y, int contentW, int contentH) =>
        Decorated(i) ? new Rect(x, y, contentW + 2, contentH + Look.TitleHeight + 1) : new Rect(x, y, contentW, contentH);

    /// The screen without the bar and the outer gap.
    public static Rect WorkArea()
    {
        int g = Config.Gap;
        return new Rect(g, Look.BarHeight + g, Shell.Width - 2 * g, Shell.Height - Look.BarHeight - 2 * g);
    }

    public static Rect SnapRect(Snap snap)
    {
        Rect a = WorkArea();
        int g = Config.Gap;
        int half = (a.W - g) / 2, tall = (a.H - g) / 2;
        int right = a.X + a.W - half, low = a.Y + a.H - tall;
        return snap switch
        {
            Snap.Left => new Rect(a.X, a.Y, half, a.H),
            Snap.Right => new Rect(right, a.Y, half, a.H),
            Snap.TopLeft => new Rect(a.X, a.Y, half, tall),
            Snap.TopRight => new Rect(right, a.Y, half, tall),
            Snap.BottomLeft => new Rect(a.X, low, half, tall),
            Snap.BottomRight => new Rect(right, low, half, tall),
            Snap.Full => new Rect(0, 0, Shell.Width, Shell.Height),
            _ => new Rect(0, Look.BarHeight, Shell.Width, Shell.Height - Look.BarHeight),
        };
    }

    // ---------------------------------------------------------------- layout

    /// The place of tile `slot` out of `count`: a master column and a stack beside it.
    static Rect TileRect(int workspace, int slot, int count)
    {
        Rect a = WorkArea();
        int g = Config.Gap;
        if (count == 1)
            return a;
        int master = (int)((a.W - g) * Ratio[workspace]);
        if (slot == 0)
            return new Rect(a.X, a.Y, master, a.H);
        int rows = count - 1, row = slot - 1;
        int y0 = a.Y + (a.H + g) * row / rows, y1 = a.Y + (a.H + g) * (row + 1) / rows - g;
        return new Rect(a.X + master + g, y0, a.W - master - g, y1 - y0);
    }

    /// Gives every window its target and sends it there.
    public static void Arrange()
    {
        int* total = stackalloc int[9];
        int* used = stackalloc int[9];
        for (int k = 0; k < TileCount; k++) {
            if (InTiling(Tiles[k]))
                total[Wins[Tiles[k]].Workspace]++;
        }
        for (int k = 0; k < TileCount; k++) {
            int i = Tiles[k];
            if (!Alive(i))
                continue;
            Win* w = &Wins[i];
            if (InTiling(i))
                w->Target = TileRect(w->Workspace, used[w->Workspace]++, total[w->Workspace]);
            else if (w->Snap != Snap.None)
                w->Target = SnapRect(w->Snap);
            else
                w->Target = w->Float;
            Rect inside = Inside(i, w->Target);
            ServerWindow* s = WindowServer.Get(i);
            s->X = inside.X;
            s->Y = inside.Y;
            Ask(i, inside.W, inside.H);
        }
        if (Overview.Open)
            Overview.Layout();
        for (int k = 0; k < StackCount; k++)
            Aim(Stack[k]);
        Shell.Wake();
    }

    /// Asks the client for a content size, unless it has it or has been asked already.
    static void Ask(int i, int width, int height)
    {
        Win* w = &Wins[i];
        ServerWindow* s = WindowServer.Get(i);
        if (s->Width == width && s->Height == height && !w->Pending) {
            w->AskedW = width;
            w->AskedH = height;
            return;
        }
        if (w->AskedW == width && w->AskedH == height)
            return;
        // While the user drags an edge: one question at a time, so a slow client is not flooded.
        if (w->Pending && Shell.Resizing == i && Time.UptimeMs() - w->PendingSince < 250)
            return;
        w->AskedW = width;
        w->AskedH = height;
        ulong now = Time.UptimeMs();
        w->Questions = now - w->PendingSince > 1000 ? 1 : w->Questions + 1;
        w->Pending = true;
        w->PendingSince = now;
        WindowServer.SendConfigure(i, width, height);
    }

    /// Where the visible frame goes and how visible it is.
    public static void Aim(int i)
    {
        Win* w = &Wins[i];
        ServerWindow* s = WindowServer.Get(i);
        double alpha = 1;
        if (s->Dying) {
            w->Aim = Scaled(Motion.Now(&w->Seen), 0.94);
            alpha = 0;
            if (w->Alpha.To == 0)
                return;   // already on its way out
        } else if (s->Minimized) {
            w->Aim = Bar.TaskSpot(i);
            alpha = 0;
        } else if (Overview.Open && w->Workspace == Current) {
            w->Aim = Overview.Place(i);
        } else {
            w->Aim = w->Target;
        }
        w->Hidden = false;
        Motion.Go(&w->Seen, w->Aim);
        Motion.Go(&w->Alpha, alpha);
        Motion.Go(&w->Ears, i == Focus && !s->Dying && !Overview.Open && w->Snap != Snap.Max && w->Snap != Snap.Full ? 1 : 0);
        w->Moving = true;
    }

    public static Rect Scaled(Rect r, double s)
    {
        int w = (int)(r.W * s), h = (int)(r.H * s);
        return new Rect(r.X + (r.W - w) / 2, r.Y + (r.H - h) / 2, w, h);
    }

    /// Moves the springs of all windows; true while something still moves.
    public static bool Step(double seconds)
    {
        bool any = false;
        for (int k = StackCount - 1; k >= 0; k--) {
            int i = Stack[k];
            Win* w = &Wins[i];
            if (!w->Moving)
                continue;
            Compositor.DamageWindow(i);
            bool seen = Motion.Step(&w->Seen, seconds);
            bool alpha = Motion.Step(&w->Alpha, seconds, 0.01);
            bool ears = Motion.Step(&w->Ears, seconds, 0.02);
            w->Moving = seen || alpha || ears;
            Compositor.DamageWindow(i);
            any = true;
            ServerWindow* s = WindowServer.Get(i);
            if (w->Alpha.To == 0 && w->Alpha.V < 0.02) {
                if (s->Dying)
                    Forget(i);
                else
                    w->Hidden = true;
                w->Moving = false;
            }
        }
        return any;
    }

    // ---------------------------------------------------------------- lists

    static int Remove(int* list, int count, int i)
    {
        int n = 0;
        for (int k = 0; k < count; k++) {
            if (list[k] != i)
                list[n++] = list[k];
        }
        return n;
    }

    static void Raise(int i)
    {
        StackCount = Remove(Stack, StackCount, i);
        Stack[StackCount++] = i;
        Compositor.DamageWindow(i);
    }

    /// The topmost window of the current workspace other than `except`, or -1.
    public static int Top(int except)
    {
        for (int k = StackCount - 1; k >= 0; k--) {
            if (Stack[k] != except && Shown(Stack[k]))
                return Stack[k];
        }
        return -1;
    }

    // ---------------------------------------------------------------- focus

    public static void SetFocus(int i)
    {
        if (i == Focus)
            return;
        int old = Focus;
        Focus = i;
        if (old >= 0) {
            WindowServer.SendFocus(old, false);
            Compositor.DamageWindow(old);
            Aim(old);
        }
        if (i >= 0) {
            WindowServer.SendFocus(i, true);
            Compositor.DamageWindow(i);
            Aim(i);
        }
        Bar.Changed();
        Shell.Wake();
    }

    /// Shows a window wherever it is: its workspace, unminimised, on top, focused.
    public static void Activate(int i)
    {
        if (!Alive(i))
            return;
        ServerWindow* s = WindowServer.Get(i);
        bool arrange = s->Minimized;
        s->Minimized = false;
        if (Wins[i].Workspace != Current)
            GoTo(Wins[i].Workspace);
        Raise(i);
        SetFocus(i);
        if (arrange)
            Arrange();
    }

    /// The next (1) or previous (-1) window in tiling order.
    public static void Cycle(int step)
    {
        int at = -1;
        for (int k = 0; k < TileCount; k++) {
            if (Tiles[k] == Focus)
                at = k;
        }
        for (int n = 1; n <= TileCount; n++) {
            int k = (at + n * step + 2 * TileCount) % TileCount;
            if (Shown(Tiles[k])) {
                Activate(Tiles[k]);
                return;
            }
        }
    }

    // ---------------------------------------------------------------- workspaces

    public static void GoTo(int workspace)
    {
        if (workspace < 0 || workspace >= Config.Workspaces || workspace == Current)
            return;
        Shell.EndDrag();
        Current = workspace;
        Motion.Go(Camera, workspace);
        SetFocus(Top(-1));
        Arrange();
        Bar.Changed();
        Compositor.DamageAll();
    }

    public static int Resolve(int number) =>
        number == Config.StepBack ? Current - 1 : number == Config.StepOn ? Current + 1 : number;

    public static void SendTo(int i, int workspace)
    {
        if (!Alive(i) || workspace < 0 || workspace >= Config.Workspaces || Wins[i].Workspace == workspace)
            return;
        Win* w = &Wins[i];
        // Its springs live on its workspace: carry the visible place over, so it slides out instead of jumping.
        double shift = (w->Workspace - workspace) * (double)(Shell.Width + Compositor.WorkspaceGap);
        w->Seen.X.V += shift;
        w->Seen.R.V += shift;
        w->Workspace = workspace;
        if (Focus == i)
            SetFocus(Top(i));
        Arrange();
        Bar.Changed();
        Compositor.DamageAll();
    }

    // ---------------------------------------------------------------- windows come and go

    static void Place(int i)
    {
        ServerWindow* s = WindowServer.Get(i);
        Rect a = WorkArea();
        int open = 0;
        for (int k = 0; k < StackCount; k++) {
            if (Shown(Stack[k]) && Stack[k] != i)
                open++;
        }
        Rect f = FrameFor(i, 0, 0, s->Width, s->Height);
        f.X = a.X + (a.W - f.W) / 2;
        f.Y = a.Y + (a.H - f.H) / 2;
        if (open > 0 && (s->Flags & Protocol.FlagCentered) == 0) {
            // Try the corners and the middle; take the place that covers the least of what is already there.
            long best = -1;
            Rect at = f;
            for (int n = 0; n < 9; n++) {
                Rect r = new Rect(a.X + (a.W - f.W) * (n % 3) / 2, a.Y + (a.H - f.H) * (n / 3) / 2, f.W, f.H);
                long covered = 0;
                for (int k = 0; k < StackCount; k++) {
                    if (Shown(Stack[k]) && Stack[k] != i)
                        covered += r.Intersect(Wins[Stack[k]].Target).Area;
                }
                if (best < 0 || covered < best) {
                    best = covered;
                    at = r;
                }
            }
            f = at;
        }
        f.X = Shell.Clamp(f.X, a.X, a.Right - f.W);
        f.Y = Shell.Clamp(f.Y, a.Y, a.Bottom - f.H);
        Wins[i].Float = f;
    }

    public static void Opened(int i)
    {
        ServerWindow* s = WindowServer.Get(i);
        Win* w = &Wins[i];
        *w = default;
        w->Workspace = Current;
        s->Visible = true;
        Place(i);
        TileCount = Remove(Tiles, TileCount, i);
        Tiles[TileCount++] = i;
        Raise(i);
        w->Target = w->Float;
        Arrange();
        // It grows out of the middle of its place.
        Motion.Jump(&w->Seen, Scaled(w->Target, 0.92));
        Motion.Jump(&w->Alpha, 0);
        if (Overview.Open)
            Overview.Close();
        SetFocus(i);
        Aim(i);
        Bar.Changed();
    }

    public static void Closed(int i)
    {
        Shell.WindowLeft(i);
        TileCount = Remove(Tiles, TileCount, i);
        if (Focus == i) {
            Focus = -1;
            SetFocus(Top(i));
        }
        Wins[i].Alpha.To = 1;   // so that Aim starts the way out
        if (Wins[i].Hidden || !WindowServer.Get(i)->Visible)
            Forget(i);
        Arrange();
        Bar.Changed();
    }

    /// The closing animation is over: the buffer can go.
    static void Forget(int i)
    {
        Compositor.DamageWindow(i);
        StackCount = Remove(Stack, StackCount, i);
        WindowServer.Release(i);
    }

    /// The client attached a buffer of a new size.
    public static void Resized(int i)
    {
        Win* w = &Wins[i];
        ServerWindow* s = WindowServer.Get(i);
        if (w->Questions > 0)
            w->Questions--;
        w->Pending = w->Questions > 0 && Shell.Resizing != i;
        if (w->Pending) {
            // an answer to an older question: the one that counts is still to come
        } else if (Shell.Resizing == i) {
            Arrange();   // the pointer may have moved on: ask again
        } else if (w->Snap == Snap.None && !InTiling(i)) {
            // A floating window is as big as its content — a terminal rounds to whole characters.
            Rect f = FrameFor(i, w->Float.X, w->Float.Y, s->Width, s->Height);
            if ((Shell.ResizedEdges & Shell.EdgeLeft) != 0)
                f.X = w->Float.Right - f.W;
            if ((Shell.ResizedEdges & Shell.EdgeTop) != 0)
                f.Y = w->Float.Bottom - f.H;
            Shell.ResizedEdges = 0;
            w->Float = f;
            w->AskedW = s->Width;
            w->AskedH = s->Height;
            Arrange();
        }
        Compositor.DamageWindow(i);
        Shell.Wake();
    }

    // ---------------------------------------------------------------- what the user can do to a window

    public static void Minimize(int i)
    {
        if (!Alive(i))
            return;
        WindowServer.Get(i)->Minimized = true;
        if (Focus == i)
            SetFocus(Top(i));
        Arrange();
        Bar.Changed();
    }

    public static void SetSnap(int i, Snap snap)
    {
        if (!Alive(i) || !Resizable(i) && snap != Snap.None)
            return;
        Wins[i].Snap = snap;
        Compositor.DamageWindow(i);
        Arrange();
        Aim(i);
        Bar.Changed();
    }

    public static void Toggle(int i, Snap snap)
    {
        if (Alive(i))
            SetSnap(i, Wins[i].Snap == snap ? Snap.None : snap);
    }

    public static void ToggleTiling()
    {
        Tiled[Current] = !Tiled[Current];
        for (int k = 0; k < TileCount; k++) {
            Win* w = &Wins[Tiles[k]];
            if (w->Workspace == Current && w->Snap != Snap.Max && w->Snap != Snap.Full)
                w->Snap = Snap.None;
        }
        Arrange();
        Bar.Changed();
    }

    public static void ToggleFloat(int i)
    {
        if (!Alive(i))
            return;
        Wins[i].KeepFloating = !Wins[i].KeepFloating;
        Raise(i);
        Arrange();
    }

    public static void Swap(int a, int b)
    {
        int at = -1, bt = -1;
        for (int k = 0; k < TileCount; k++) {
            if (Tiles[k] == a)
                at = k;
            if (Tiles[k] == b)
                bt = k;
        }
        if (at < 0 || bt < 0)
            return;
        Tiles[at] = b;
        Tiles[bt] = a;
        Arrange();
    }

    /// The tile that lies in a direction from window `i`.
    static int Neighbour(int i, int dx, int dy)
    {
        Rect f = Wins[i].Target;
        int best = -1;
        long nearest = 0;
        for (int k = 0; k < TileCount; k++) {
            int o = Tiles[k];
            if (o == i || !Shown(o) || !InTiling(o))
                continue;
            Rect t = Wins[o].Target;
            int x = t.X + t.W / 2 - f.X - f.W / 2, y = t.Y + t.H / 2 - f.Y - f.H / 2;
            bool there = dx != 0 ? (dx > 0 ? t.X >= f.Right : t.Right <= f.X) : (dy > 0 ? t.Y >= f.Bottom : t.Bottom <= f.Y);
            long d = (long)x * x + (long)y * y;
            if (there && (best < 0 || d < nearest)) {
                best = o;
                nearest = d;
            }
        }
        return best;
    }

    /// Mod + arrow: swap tiles, or walk through the snap positions.
    public static void Move(int i, int dx, int dy)
    {
        if (!Alive(i))
            return;
        if (InTiling(i)) {
            int other = Neighbour(i, dx, dy);
            if (other >= 0)
                Swap(i, other);
            return;
        }
        Snap now = Wins[i].Snap;
        Snap next = now;
        if (dx != 0) {
            bool right = dx > 0;
            next = now switch
            {
                Snap.TopLeft or Snap.TopRight => right ? Snap.TopRight : Snap.TopLeft,
                Snap.BottomLeft or Snap.BottomRight => right ? Snap.BottomRight : Snap.BottomLeft,
                Snap.Left => right ? Snap.None : Snap.Left,
                Snap.Right => right ? Snap.Right : Snap.None,
                _ => right ? Snap.Right : Snap.Left,
            };
        } else if (dy < 0) {
            next = now switch
            {
                Snap.Left => Snap.TopLeft,
                Snap.Right => Snap.TopRight,
                Snap.BottomLeft => Snap.Left,
                Snap.BottomRight => Snap.Right,
                Snap.None => Snap.Max,
                _ => now,
            };
        } else {
            next = now switch
            {
                Snap.Left => Snap.BottomLeft,
                Snap.Right => Snap.BottomRight,
                Snap.TopLeft => Snap.Left,
                Snap.TopRight => Snap.Right,
                Snap.Max or Snap.Full => Snap.None,
                _ => now,
            };
        }
        SetSnap(i, next);
    }

    /// Mod + minus / equal: the master column, or the floating window about its centre.
    public static void Grow(int i, int step)
    {
        if (!Alive(i))
            return;
        if (InTiling(i)) {
            SetRatio(Ratio[Current] + step * 0.05);
            return;
        }
        if (Wins[i].Snap != Snap.None || !Resizable(i))
            return;
        Rect f = Wins[i].Float;
        int w = Shell.Clamp(f.W + step * 64, MinWidth, WorkArea().W), h = Shell.Clamp(f.H + step * 48, MinHeight, WorkArea().H);
        Wins[i].Float = Reachable(new Rect(f.X - (w - f.W) / 2, f.Y - (h - f.H) / 2, w, h));
        Arrange();
    }

    public static void SetRatio(double r)
    {
        Ratio[Current] = Maths.Clamp(r, 0.25, 0.75);
        Arrange();
    }

    /// Keeps enough of a floating frame on screen to get hold of it again.
    public static Rect Reachable(Rect f)
    {
        f.X = Shell.Clamp(f.X, 60 - f.W, Shell.Width - 60);
        f.Y = Shell.Clamp(f.Y, Look.BarHeight, Shell.Height - Look.TitleHeight);
        return f;
    }
}
