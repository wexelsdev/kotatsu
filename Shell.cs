// kotatsu — a hybrid desktop: windows float, snap to edges or tile, on several workspaces, with an overview.
//
//   Shell       this file: start-up, the loop, input and dragging
//   Wm          where windows are: workspaces, snapping, tiling, focus
//   Motion      springs; Compositor and Paint: drawing; Look: colours, sizes, fonts, icons
//   Bar, Launcher, Switcher, Overview, Pointer, Wallpaper: what is on screen besides windows
//   Sound, Toasts, Carry, Lock: the volume, notifications, dragging between programs, the lock screen
//   Picture, Secret: PNG and BMP files; the lock screen's password
//   Config      /etc/kotatsu/config, /mnt/kotatsu.conf
//
// Applications talk to it by the window protocol (sdk/Nekotia.Gui/Protocol.cs), like to nekowm.
// `kotatsu -v` prints frame statistics.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

/// What the pointer can be over. Close, Maximize and Minimize are in the order of the title's buttons.
public enum Area
{
    None, Content, Title, Close, Maximize, Minimize, Edge, Bar, Cat, Space, Task, Volume, Layout, OverviewButton, Thumb, ThumbClose, Cell,
    Toast, SoundPanel,
}

public static unsafe class Shell
{
    public const int EdgeLeft = 1, EdgeRight = 2, EdgeTop = 4, EdgeBottom = 8;
    const int EdgeOutside = 5, EdgeInside = 3, CornerReach = 16, DragThreshold = 5;

    public static Screen* Output;
    public static int Width, Height;
    static InputDevice* _input;
    static bool _quit;

    // pointer and keys
    public static int PointerX, PointerY;
    public static Area HoverArea;
    public static int HoverIndex = -1;
    public static bool Pressed;          // the left button is down on what is hovered
    static int _hoverEdges;
    static uint _buttons;
    static bool _super;
    static byte _mods;
    static bool _superAlone;
    static ushort _swallowed;            // key whose press was ours: its release is too
    static int _grab = -1;               // window that gets the pointer while a button is held in it
    static int _over = -1;               // window the pointer is in (Enter / Leave)
    static ulong _lastClick;
    static int _lastClickWindow = -1;

    // dragging a window
    public static int Dragging = -1;     // moving
    static int _candidate = -1;          // pressed, but has not moved far enough to be a drag
    static int _pressX, _pressY;
    static double _holdX;                // where the window is held: share of its width, and pixels from its top
    static int _holdY;
    static Snap _dropSnap;
    static int _dropTile = -1;
    static SpringRect* _preview;
    static Spring* _previewAlpha;

    // resizing
    public static int Resizing = -1;
    public static int ResizedEdges;      // edges of the resize that just ended, until the client has answered
    static int _edges;
    static Rect _resizeFrom;
    static bool _resizeRatio;            // the divider of a tiled workspace

    static ulong _lastInput;             // for `lock-after`

    static bool _awake;                  // something may move: take a step

    public static int Clamp(int v, int min, int max) => max < min || v < min ? min : v > max ? max : v;

    public static void Wake() => _awake = true;

    // ---------------------------------------------------------------- start

    static int Fail(string what, long error)
    {
        Console.WriteError("kotatsu: ");
        Console.WriteError(what);
        if (error < 0) {
            Console.WriteError(": ");
            Console.WriteError(Process.ErrorText(error));
        }
        Console.WriteError("\n");
        return 1;
    }

    public static int Main()
    {
        bool stats = Process.ArgCount() > 1 && Str.Equals(Process.Arg(1), "-v");
        Output = Memory.New<Screen>();
        long r = Screen.Open(0, out *Output);
        if (r < 0)
            return Fail("cannot open /dev/fb0", r);
        Width = Output->Width;
        Height = Output->Height;
        _input = Memory.New<InputDevice>();
        r = InputDevice.Open(out *_input);
        if (r < 0) {
            Output->Close();
            return Fail("cannot open /dev/input", r);
        }
        Paint.Start(Width);
        WindowServer.Name = "kotatsu";
        if (!Look.Start() || !WindowServer.Start(Width, Height)) {
            bool fonts = Look.Large != null;
            _input->Close();
            Output->Close();
            return Fail(fonts ? "another display server is running" : "fonts are missing in /usr/share/fonts (rubik-*.nkf)", 0);
        }
        Compositor.Back = &Output->Back;
        Compositor.Dirty = Memory.New<Damage>();
        _preview = Memory.New<SpringRect>();
        _previewAlpha = Memory.New<Spring>();
        PointerX = Width / 2;
        PointerY = Height / 2;
        Wallpaper.Start(Width, Height);
        Pointer.Start();
        Overview.Start();
        Sound.Start();
        Toasts.Start();
        Lock.Start();
        Bar.Start();
        Launcher.Start();
        Switcher.Start();
        Config.Load(true);
        Wallpaper.Apply();
        Wm.Start();
        Compositor.DamageAll();
        Run(stats);
        _input->Close();
        Output->Close();
        return 0;
    }

    /// "cpu MHz" of /proc/cpuinfo, to turn cycles into time.
    static ulong CpuMhz()
    {
        byte* text = Config.ReadText("/proc/cpuinfo");
        ulong mhz = 0;
        for (byte* p = text; p != null && *p != 0 && mhz == 0; p++) {
            if (!Str.StartsWith(p, "cpu MHz:"))
                continue;
            for (p += 8; *p == ' '; p++) { }
            for (; *p >= '0' && *p <= '9'; p++)
                mhz = mhz * 10 + (ulong)(*p - '0');
        }
        Memory.Free(text);
        return mhz > 0 ? mhz : 1000;
    }

    // ---------------------------------------------------------------- the loop

    static void Run(bool stats)
    {
        PollFd* fds = stackalloc PollFd[WindowServer.MaxClients + 2];
        InputEvent* events = stackalloc InputEvent[64];
        ulong mhz = stats ? CpuMhz() : 1;
        ulong now = Time.UptimeMs(), nextFrame = 0, lastStep = now, reported = now;
        long minute = -1;
        _lastInput = now;
        while (!_quit) {
            now = Time.UptimeMs();
            bool busy = _awake || !Compositor.Dirty->IsEmpty;
            long timeout = Bar.Tick(now), sound = Sound.Tick(now), toasts = Toasts.Tick(now);
            if (sound < timeout)
                timeout = sound;
            if (toasts < timeout)
                timeout = toasts;
            if (Config.LockAfter > 0 && !Lock.Open && now - _lastInput >= (ulong)Config.LockAfter * 60000)
                Lock.Engage();
            if (timeout > 1000)
                timeout = 1000;
            busy |= _awake || !Compositor.Dirty->IsEmpty;
            if (busy)
                timeout = now >= nextFrame ? 0 : (long)(nextFrame - now);   // gather input until the next vblank
            fds[0].Fd = _input->Fd;
            fds[0].Events = Poll.In;
            fds[0].Ready = 0;
            int n = WindowServer.FillPoll(fds, 1);
            Poll.Wait(fds, (uint)n, timeout);
            if (fds[0].Ready != 0) {
                int got = _input->Read(events, 64);
                for (int i = 0; i < got; i++)
                    OnInput(&events[i]);
            }
            WindowServer.Dispatch(fds, n);
            ServerEvent e = default;
            while (WindowServer.NextEvent(out e))
                OnServerEvent(&e);
            if (WindowServer.TakeOverflow())
                Compositor.DamageAll();
            if (Clock.Now() / 60 != minute) {
                minute = Clock.Now() / 60;
                Bar.Changed();
                Lock.MinutePassed();
            }

            now = Time.UptimeMs();
            if (now < nextFrame || !_awake && Compositor.Dirty->IsEmpty) {
                if (!_awake)
                    lastStep = now;
                continue;
            }
            if (_awake) {
                ulong ms = now - lastStep;
                Step(ms < 1 ? 0.001 : ms > 64 ? 0.064 : ms / 1000.0);
            }
            lastStep = now;
            if (!Compositor.Dirty->IsEmpty) {
                Compositor.Compose();
                WindowServer.SendFrames();
            }
            nextFrame = Output->NextVblankMs();
            if (stats && now - reported >= 2000) {
                Compositor.Report(now - reported, mhz);
                reported = now;
            }
        }
    }

    /// One step of everything that moves.
    static void Step(double seconds)
    {
        bool moving = Wm.Step(seconds);
        bool camera = Motion.Step(Wm.Camera, seconds, 0.0008), overview = Motion.Step(Overview.Amount, seconds, 0.004);
        if (camera || overview) {
            Compositor.DamageAll();
            moving = true;
        }
        moving |= Launcher.Step(seconds);
        moving |= Switcher.Step(seconds);
        moving |= Sound.Step(seconds);
        moving |= Toasts.Step(seconds);
        moving |= Lock.Step(seconds);
        Rect before = PreviewRect();
        bool preview = Motion.Step(_preview, seconds), shade = Motion.Step(_previewAlpha, seconds, 0.02);
        if (preview || shade) {
            Compositor.Add(before);
            Compositor.Add(PreviewRect());
            moving = true;
        }
        if (!moving && !Compositor.Still && Overview.Amount->V > 0)
            Compositor.DamageAll();   // once more, with the good scaling
        Compositor.Still = !moving;
        _awake = moving;
    }

    // ---------------------------------------------------------------- applications

    static void OnServerEvent(ServerEvent* e)
    {
        int i = e->Window;
        switch (e->Type)
        {
            case ServerEvent.WindowNew:
                Wm.Opened(i);
                UpdateHover();
                break;
            case ServerEvent.WindowGone:
                Wm.Closed(i);
                UpdateHover();
                break;
            case ServerEvent.Damage:
                Compositor.DamageContent(i, e->Rect);
                break;
            case ServerEvent.Title:
                Compositor.DamageWindow(i);
                Bar.Changed();
                break;
            case ServerEvent.Resized:
                Wm.Resized(i);
                break;
            case ServerEvent.Notify: {
                ServerNote* note = WindowServer.Note(i);
                Toasts.Add(note->Title, note->Body, Look.IconBell, note->Window);
                break;
            }
            case ServerEvent.DragStart:
                // Only the window the pointer is held in: nobody can start one behind the user's back.
                if (_grab == i && (_buttons & 1) != 0 && !Lock.Open && !Carry.Active) {
                    SendPointer(i, Protocol.PointerButton, 0, 0);
                    _grab = -1;
                    Carry.Begin();
                }
                break;
            case ServerEvent.MoveRequest:
                if (Wm.Alive(i)) {
                    Rect f = Wm.Wins[i].Float;
                    Wm.Wins[i].Float = Wm.Reachable(new Rect(e->Rect.X, e->Rect.Y, f.W, f.H));
                    Wm.Arrange();
                }
                break;
        }
    }

    /// The window is closing: nothing may hold on to it.
    public static void WindowLeft(int i)
    {
        if (_grab == i)
            _grab = -1;
        if (_over == i)
            _over = -1;
        if (Dragging == i || Resizing == i || _candidate == i || Overview.Dragged == i)
            EndDrag();
        if (_dropTile == i)
            _dropTile = -1;
        if (_lastClickWindow == i)
            _lastClickWindow = -1;
        if (Overview.Selected == i)
            Overview.Selected = -1;
        Switcher.Forget(i);
        Carry.Forget(i);
        Toasts.Forget(i);
    }

    /// Ends everything that is under way with the pointer or open over the windows: the screen is being locked.
    public static void LetGo()
    {
        EndDrag();
        Carry.Cancel();
        if (Launcher.Open)
            Launcher.Close();
        if (Overview.Open)
            Overview.Close();
        Switcher.Finish(false);
        Sound.Close();
        if (_grab >= 0)
            SendPointer(_grab, Protocol.PointerButton, 0, 0);
        if (_over >= 0)
            WindowServer.SendPointer(_over, Protocol.PointerLeave, 0, 0, 0, 0, _mods);
        _grab = _over = -1;
        Pressed = _superAlone = false;
        HoverArea = Area.None;
        HoverIndex = -1;
        Pointer.SetShape(Pointer.Arrow);
    }

    /// Starts a program; a thread waits for it, so that it does not stay behind as a zombie.
    public static bool Launch(byte* path, byte* args)
    {
        long pid = Process.Start(path, args != null && *args != 0 ? args : null);
        if (pid < 0)
            return false;
        Thread.Start(&Reap, (ulong)pid);
        return true;
    }

    static void Reap(ulong pid) => Process.Wait((uint)pid);

    // ---------------------------------------------------------------- actions

    public static void Do(Act action, int number)
    {
        int f = Wm.Focus;
        switch (action)
        {
            case Act.Launcher: Launcher.Toggle(); break;
            case Act.Overview: Overview.Toggle(); break;
            case Act.Close:
                if (f >= 0)
                    WindowServer.SendClose(f);
                break;
            case Act.Tiling: Wm.ToggleTiling(); break;
            case Act.Float: Wm.ToggleFloat(f); break;
            case Act.Maximize: Wm.Toggle(f, Snap.Max); break;
            case Act.Fullscreen:
                Wm.Toggle(f, Snap.Full);
                Compositor.DamageAll();
                break;
            case Act.Minimize: Wm.Minimize(f); break;
            case Act.Left: Wm.Move(f, -1, 0); break;
            case Act.Right: Wm.Move(f, 1, 0); break;
            case Act.Up: Wm.Move(f, 0, -1); break;
            case Act.Down: Wm.Move(f, 0, 1); break;
            case Act.Shrink: Wm.Grow(f, -1); break;
            case Act.Grow: Wm.Grow(f, 1); break;
            case Act.Next: Wm.Cycle(1); break;
            case Act.Previous: Wm.Cycle(-1); break;
            case Act.Workspace: Wm.GoTo(Wm.Resolve(number)); break;
            case Act.Send: Wm.SendTo(f, Wm.Resolve(number)); break;
            case Act.Reload:
                Config.Load(false);
                Launcher.LoadEntries();
                Wallpaper.Apply();
                Wm.Arrange();
                Compositor.DamageAll();
                break;
            case Act.Exit: _quit = true; break;
            case Act.Lock: Lock.Engage(); break;
            case Act.Password: Lock.ChoosePassword(); break;
            case Act.Louder: Sound.Change(1); break;
            case Act.Quieter: Sound.Change(-1); break;
            case Act.Mute: Sound.Mute(); break;
            default: break;
        }
        UpdateHover();
    }

    // ---------------------------------------------------------------- keyboard

    static void OnInput(InputEvent* e)
    {
        _lastInput = Time.UptimeMs();
        switch (e->Type)
        {
            case InputEvent.Key:
                OnKey(e);
                break;
            case InputEvent.Motion:
                MovePointer(PointerX + e->X, PointerY + e->Y);
                break;
            case InputEvent.Absolute:
                MovePointer((int)((long)e->X * (Width - 1) / 32767), (int)((long)e->Y * (Height - 1) / 32767));
                break;
            case InputEvent.Button:
                OnButton((int)e->Code, e->Pressed != 0);
                break;
            case InputEvent.Wheel:
                OnWheel(e->Y);
                break;
        }
    }

    static void OnKey(InputEvent* e)
    {
        bool down = e->Pressed != 0;
        ushort code = e->Code;
        _mods = (byte)(e->Mods & (Keys.ModShift | Keys.ModCtrl | Keys.ModAlt));
        if (Lock.Open) {
            // Nothing but the lock screen hears the keyboard; the key that opens it does not reach a window either.
            if (code == Keys.LeftSuper || code == Keys.RightSuper) {
                _super = down;
            } else if (down) {
                _swallowed = code;
                Lock.OnKey(code, e->Codepoint, (byte)(_mods | (_super ? Keys.ModSuper : 0)));
            } else if (code == _swallowed) {
                _swallowed = 0;
            }
            _superAlone = false;
            return;
        }
        if (code == Keys.LeftSuper || code == Keys.RightSuper) {
            if (down && !_super)
                _superAlone = true;
            _super = down;
            if (down)
                _mods |= Keys.ModSuper;   // for Mod + mouse
            if (!down && _superAlone)
                Launcher.Toggle();   // Super by itself
            return;
        }
        if (_super)
            _mods |= Keys.ModSuper;
        if (down)
            _superAlone = false;
        if (Switcher.Open && (_mods & Keys.ModAlt) == 0)
            Switcher.Finish(true);
        if (!down) {
            if (code == _swallowed)
                _swallowed = 0;
            else if (Wm.Focus >= 0 && !Launcher.Open && !Overview.Open)
                WindowServer.SendKey(Wm.Focus, e);
            return;
        }
        bool repeat = code == _swallowed;
        _swallowed = code;
        if (code == Keys.Tab && (_mods & Keys.ModAlt) != 0 && !Launcher.Open) {
            if (Overview.Open)
                Overview.Close();
            Switcher.Next((_mods & Keys.ModShift) != 0 ? -1 : 1);
            return;
        }
        if (Switcher.Open) {
            if (code == Keys.Escape)
                Switcher.Finish(false);
            else if (code == Keys.Down || code == Keys.Up)
                Switcher.Next(code == Keys.Down ? 1 : -1);
            return;
        }
        if (code == Keys.Escape && (Dragging >= 0 || Resizing >= 0)) {
            CancelDrag();
            return;
        }
        if (code == Keys.Escape && Carry.Active) {
            Carry.Cancel();
            UpdateHover();
            return;
        }
        for (int k = 0; k < Config.BindingCount; k++) {
            Binding* b = &Config.Bindings[k];
            if (!Config.Matches(b, code, _mods))
                continue;
            if (Launcher.Open) {
                Launcher.Close();
                if (b->Action == Act.Launcher)
                    return;
            }
            // Holding the key down repeats what is done in steps, nothing else.
            if (repeat && b->Action != Act.Shrink && b->Action != Act.Grow && b->Action != Act.Next && b->Action != Act.Previous
                && b->Action != Act.Louder && b->Action != Act.Quieter)
                return;
            if (b->Action == Act.Spawn)
                Launch(b->Path, b->Args);
            else
                Do(b->Action, b->Number);
            return;
        }
        if (Launcher.Open) {
            Launcher.OnKey(code, e->Codepoint, _mods);
            return;
        }
        if (Overview.Open) {
            Overview.OnKey(code);
            return;
        }
        _swallowed = 0;
        if (Wm.Focus >= 0 && !_super)
            WindowServer.SendKey(Wm.Focus, e);
    }

    // ---------------------------------------------------------------- pointer

    public static Area AreaAt(int x, int y, out int index)
    {
        int edges = 0;
        return HitTest(x, y, out index, out edges);
    }

    /// What is under the pointer.
    static Area HitTest(int x, int y, out int index, out int edges)
    {
        index = -1;
        edges = 0;
        if (Bar.Visible && y < Look.BarHeight)
            return Bar.HitTest(x, y, out index);
        if (Sound.Contains(x, y))
            return Area.SoundPanel;
        index = Toasts.At(x, y);
        if (index >= 0)
            return Area.Toast;
        if (Overview.Open)
            return Overview.HitTest(x, y, out index);
        for (int k = Wm.StackCount - 1; k >= 0; k--) {
            int i = Wm.Stack[k];
            if (!Wm.Shown(i))
                continue;
            Rect f = Wm.Wins[i].Target;
            Snap snap = Wm.Wins[i].Snap;
            bool edgy = Wm.Resizable(i) && snap != Snap.Max && snap != Snap.Full;
            if (!f.Inflate(edgy ? EdgeOutside : 0).Contains(x, y))
                continue;
            index = i;
            if (edgy) {
                bool left = x < f.X + EdgeInside, right = x >= f.Right - EdgeInside;
                bool top = y < f.Y + EdgeInside, bottom = y >= f.Bottom - EdgeInside;
                if (left || right || top || bottom) {   // near a corner both sides count
                    left |= x < f.X + CornerReach;
                    right |= x >= f.Right - CornerReach;
                    top |= y < f.Y + CornerReach;
                    bottom |= y >= f.Bottom - CornerReach;
                    edges = (left ? EdgeLeft : right ? EdgeRight : 0) | (top ? EdgeTop : bottom ? EdgeBottom : 0);
                    return Area.Edge;
                }
            }
            if (Wm.Decorated(i) && y < f.Y + Look.TitleHeight) {
                for (int which = 0; which < 3; which++) {
                    if ((which != 1 || Wm.Resizable(i)) && Compositor.ButtonRect(i, f, which).Contains(x, y))
                        return (Area)((int)Area.Close + which);
                }
                return Area.Title;
            }
            return Area.Content;
        }
        return Area.None;
    }

    static void DamageHover()
    {
        if (HoverArea >= Area.Bar && HoverArea <= Area.OverviewButton) {
            Bar.Changed();
        } else if (HoverArea == Area.Cell) {
            Overview.DamageStrip();
        } else if (HoverArea == Area.Toast) {
            Toasts.DamageAt(HoverIndex);
        } else if (HoverArea == Area.Thumb || HoverArea == Area.ThumbClose) {
            Compositor.Add(Compositor.SeenRect(HoverIndex).Inflate(44));
        } else if (HoverArea >= Area.Close && HoverArea <= Area.Minimize && HoverIndex >= 0) {
            Rect f = Compositor.SeenRect(HoverIndex);
            Compositor.Add(new Rect(f.X, f.Y, f.W, Look.TitleHeight));
        }
    }

    static int EdgeShape(int edges)
    {
        if (edges == (EdgeLeft | EdgeTop) || edges == (EdgeRight | EdgeBottom))
            return Pointer.Falling;
        if (edges == (EdgeRight | EdgeTop) || edges == (EdgeLeft | EdgeBottom))
            return Pointer.Rising;
        return (edges & (EdgeLeft | EdgeRight)) != 0 ? Pointer.EastWest : Pointer.NorthSouth;
    }

    public static void UpdateHover()
    {
        if (Dragging >= 0 || Resizing >= 0 || _grab >= 0 || Carry.Active || Sound.Holding || Lock.Open)
            return;
        int index = -1, edges = 0;
        Area area = Launcher.Contains(PointerX, PointerY) ? Area.None : HitTest(PointerX, PointerY, out index, out edges);
        if (area != HoverArea || index != HoverIndex) {
            DamageHover();
            HoverArea = area;
            HoverIndex = index;
            DamageHover();
        }
        _hoverEdges = edges;
        Pointer.SetShape(area == Area.Edge ? EdgeShape(edges) : Pointer.Arrow);
        int over = area == Area.Content ? index : -1;
        if (over != _over) {
            if (_over >= 0)
                WindowServer.SendPointer(_over, Protocol.PointerLeave, 0, 0, 0, 0, _mods);
            _over = over;
            if (over >= 0)
                SendPointer(over, Protocol.PointerEnter, 0, 0);
        }
    }

    static void SendPointer(int i, uint kind, uint code, uint value)
    {
        ServerWindow* s = WindowServer.Get(i);
        WindowServer.SendPointer(i, kind, PointerX - s->X, PointerY - s->Y, code, value, _mods);
    }

    static void MovePointer(int x, int y)
    {
        x = Clamp(x, 0, Width - 1);
        y = Clamp(y, 0, Height - 1);
        if (x == PointerX && y == PointerY)
            return;
        Carry.PointerMoves();
        Compositor.Add(Pointer.Bounds());
        PointerX = x;
        PointerY = y;
        Compositor.Add(Pointer.Bounds());
        Carry.PointerMoves();
        if (Lock.Open)
            return;
        Bar.PointerMoved(x, y);
        if (Carry.Active) {
            Carry.Move();
            return;
        }
        if (Sound.Holding) {
            Sound.Drag(x);
            return;
        }

        if (_candidate >= 0 && (Distance(x, _pressX) > DragThreshold || Distance(y, _pressY) > DragThreshold))
            BeginMove();
        if (Overview.Dragged >= 0) {
            Wm.Aim(Overview.Dragged);
            Wake();
            HoverDrop();
        } else if (Dragging >= 0) {
            DragMove();
        } else if (Resizing >= 0) {
            DragResize();
        } else if (_grab >= 0) {
            SendPointer(_grab, Protocol.PointerMove, 0, _buttons);
        } else {
            if (Launcher.Open)
                Launcher.PointerMoved(x, y);
            UpdateHover();
            if (_over >= 0)
                SendPointer(_over, Protocol.PointerMove, 0, _buttons);
        }
    }

    static int Distance(int a, int b) => a > b ? a - b : b - a;

    static void OnWheel(int notches)
    {
        if (Lock.Open)
            return;
        if (Launcher.Open)
            Launcher.Wheel(notches);
        else if (HoverArea == Area.Volume || HoverArea == Area.SoundPanel)
            Sound.Change(notches > 0 ? -1 : 1);
        else if (Overview.Open || HoverArea >= Area.Bar && HoverArea <= Area.OverviewButton)
            Wm.GoTo(Wm.Current + (notches > 0 ? 1 : -1));
        else if (_over >= 0)
            SendPointer(_over, Protocol.PointerWheel, 0, (uint)notches);
    }

    static void OnButton(int button, bool down)
    {
        uint bit = 1u << button;
        _buttons = down ? _buttons | bit : _buttons & ~bit;
        if (Lock.Open)
            return;
        if (down)
            Press(button);
        else
            Release(button);
    }

    static void Press(int button)
    {
        _superAlone = false;
        if (Switcher.Open)
            Switcher.Finish(false);
        if (Launcher.Open) {
            if (Launcher.Contains(PointerX, PointerY)) {
                if (button == 0)
                    Launcher.Click(PointerX, PointerY);
                return;
            }
            Launcher.Close();
            if (HoverArea == Area.Cat)
                return;   // the cat closes what it opened
        }
        if (Dragging >= 0 || Resizing >= 0 || Overview.Dragged >= 0 || Carry.Active || Sound.Holding)
            return;
        UpdateHover();
        int i = HoverIndex;
        if (HoverArea != Area.Volume && HoverArea != Area.SoundPanel)
            Sound.Close();
        if (button == 0 && HoverArea != Area.Content && HoverArea != Area.None) {
            Pressed = true;
            DamageHover();
        }
        // Mod + drag anywhere in a window: left moves it, right resizes from the nearest corner.
        bool mod = (_mods & Config.Mod) != 0;
        if (mod && HoverArea >= Area.Content && HoverArea <= Area.Edge && button <= 1) {
            Wm.Activate(i);
            if (button == 0) {
                Hold(i);
            } else if (Wm.Resizable(i)) {
                Rect f = Wm.Wins[i].Target;
                BeginResize(i, (PointerX < f.X + f.W / 2 ? EdgeLeft : EdgeRight) | (PointerY < f.Y + f.H / 2 ? EdgeTop : EdgeBottom));
            }
            return;
        }
        switch (HoverArea)
        {
            case Area.Content:
                Wm.Activate(i);
                _grab = i;
                SendPointer(i, Protocol.PointerButton, (uint)button, 1);
                break;
            case Area.Title: {
                Wm.Activate(i);
                if (button != 0)
                    break;
                ulong now = Time.UptimeMs();
                if (_lastClickWindow == i && now - _lastClick < 400) {
                    _lastClickWindow = -1;
                    Wm.Toggle(i, Snap.Max);
                    UpdateHover();
                    break;
                }
                _lastClick = now;
                _lastClickWindow = i;
                Hold(i);
                break;
            }
            case Area.Close:
            case Area.Maximize:
            case Area.Minimize:
                Wm.Activate(i);
                break;
            case Area.Edge:
                Wm.Activate(i);
                if (button == 0)
                    BeginResize(i, _hoverEdges);
                break;
            case Area.SoundPanel:
                if (button == 0)
                    Sound.Press(PointerX);
                break;
            case Area.Volume:
                if (button == 2)
                    Sound.Mute();
                break;
            case Area.Task:
                if (button == 2)
                    WindowServer.SendClose(i);
                break;
            case Area.Thumb:
                if (button == 2)
                    WindowServer.SendClose(i);
                else if (button == 0)
                    Hold(i);
                break;
            default:
                break;
        }
    }

    /// Buttons act when they are let go, and only when the pointer is still on them.
    static void Release(int button)
    {
        if (button == 0 && Pressed) {
            Pressed = false;
            DamageHover();
        }
        if (Carry.Active) {
            if (button == 0) {
                Carry.Drop();
                UpdateHover();
            }
            return;
        }
        if (Sound.Holding) {
            if (button == 0) {
                Sound.Holding = false;
                Compositor.DamageAll();
                UpdateHover();
            }
            return;
        }
        if (_grab >= 0) {
            SendPointer(_grab, Protocol.PointerButton, (uint)button, 0);
            if (_buttons == 0) {
                _grab = -1;
                UpdateHover();
            }
            return;
        }
        if (Overview.Dragged >= 0) {
            DropThumb();
            return;
        }
        if (Dragging >= 0 || Resizing >= 0) {
            if (_buttons == 0)
                Drop();
            return;
        }
        _candidate = -1;
        if (button != 0 || Launcher.Open)
            return;
        Area area = HoverArea;
        int i = HoverIndex;
        UpdateHover();
        if (area != HoverArea || i != HoverIndex)
            return;
        switch (area)
        {
            case Area.Close:
            case Area.ThumbClose:
                WindowServer.SendClose(i);
                break;
            case Area.Maximize:
                Wm.Toggle(i, Snap.Max);
                break;
            case Area.Minimize:
                Wm.Minimize(i);
                break;
            case Area.Cat:
                Launcher.Toggle();
                break;
            case Area.Volume:
                Sound.Toggle();
                break;
            case Area.Toast:
                Toasts.Click(i);
                break;
            case Area.Layout:
                Wm.ToggleTiling();
                break;
            case Area.OverviewButton:
                Overview.Toggle();
                break;
            case Area.Space:
            case Area.Cell:
                if (area == Area.Cell && i == Wm.Current)
                    Overview.Close();
                Wm.GoTo(i);
                break;
            case Area.Task:
                if (i == Wm.Focus && !Overview.Open)
                    Wm.Minimize(i);
                else
                    ShowWindow(i);
                break;
            case Area.Thumb:
                ShowWindow(i);
                break;
            case Area.None:
                if (Overview.Open)
                    Overview.Close();
                break;
            default:
                break;
        }
        UpdateHover();
    }

    static void ShowWindow(int i)
    {
        if (Overview.Open)
            Overview.Close();
        Wm.Activate(i);
    }

    // ---------------------------------------------------------------- moving a window

    static void Hold(int i)
    {
        _candidate = i;
        _pressX = PointerX;
        _pressY = PointerY;
        Rect f = Compositor.SeenRect(i);
        _holdX = f.W > 0 ? Maths.Clamp((PointerX - f.X) / (double)f.W, 0, 1) : 0.5;
        _holdY = PointerY - f.Y;
    }

    static void BeginMove()
    {
        int i = _candidate;
        _candidate = -1;
        if (!Wm.Alive(i))
            return;
        Pressed = false;
        _lastClickWindow = -1;
        if (Overview.Open) {
            Overview.Dragged = i;
            Compositor.DamageAll();
            return;
        }
        Dragging = i;
        Pointer.SetShape(Pointer.Move);
        Win* w = &Wm.Wins[i];
        _dropSnap = Snap.None;
        _dropTile = -1;
        if (w->Snap != Snap.None) {   // comes off the edge at its own size
            w->Snap = Snap.None;
            Bar.Changed();
        }
        if (_holdY > w->Float.H - 10)
            _holdY = w->Float.H / 2;
        Motion.Jump(_preview, w->Target);
        DragMove();
    }

    static void DragMove()
    {
        int i = Dragging;
        Win* w = &Wm.Wins[i];
        // Held at the same share of its width whatever its size: a maximised window shrinks towards the pointer.
        Rect f = w->Float;
        w->Float = Wm.Reachable(new Rect(PointerX - (int)(_holdX * f.W), PointerY - _holdY, f.W, f.H));
        Snap snap = Snap.None;
        int tile = -1;
        if (Wm.InTiling(i)) {
            for (int k = 0; k < Wm.TileCount; k++) {
                int o = Wm.Tiles[k];
                if (o != i && Wm.Shown(o) && Wm.InTiling(o) && Wm.Wins[o].Target.Contains(PointerX, PointerY))
                    tile = o;
            }
        } else if (Wm.Resizable(i)) {
            bool high = PointerY < Look.BarHeight + 90, low = PointerY > Height - 90;
            if (PointerX <= 3)
                snap = high ? Snap.TopLeft : low ? Snap.BottomLeft : Snap.Left;
            else if (PointerX >= Width - 4)
                snap = high ? Snap.TopRight : low ? Snap.BottomRight : Snap.Right;
            else if (PointerY <= Look.BarHeight / 2)
                snap = Snap.Max;
        }
        if (snap != _dropSnap || tile != _dropTile) {
            _dropSnap = snap;
            _dropTile = tile;
            bool some = snap != Snap.None || tile >= 0;
            if (some) {
                if (_previewAlpha->V < 0.05)
                    Motion.Jump(_preview, w->Float);   // grows out of the window
                Rect goal = tile >= 0 ? Wm.Wins[tile].Target : Wm.SnapRect(snap);
                Motion.Go(_preview, snap == Snap.Max ? goal.Inflate(-6) : goal);
            }
            Motion.Go(_previewAlpha, some ? 1 : 0);
        }
        Wm.Arrange();
        if (Wm.InTiling(i)) {   // its tile stays free while it is carried
            Motion.Go(&w->Seen, new Rect(PointerX - (int)(_holdX * w->Target.W), PointerY - _holdY, w->Target.W, w->Target.H));
        }
        Stick(w);
    }

    /// The carried window sticks to the pointer; only its size may still be changing.
    static void Stick(Win* w)
    {
        double wide = w->Seen.R.V - w->Seen.X.V, tall = w->Seen.B.V - w->Seen.Y.V;
        double toWide = w->Seen.R.To - w->Seen.X.To, toTall = w->Seen.B.To - w->Seen.Y.To;
        if (Maths.Abs(wide - toWide) > 1 || Maths.Abs(tall - toTall) > 1)
            return;
        Compositor.DamageWindow(Dragging);
        Motion.Jump(&w->Seen.X, w->Seen.X.To);
        Motion.Jump(&w->Seen.Y, w->Seen.Y.To);
        Motion.Jump(&w->Seen.R, w->Seen.R.To);
        Motion.Jump(&w->Seen.B, w->Seen.B.To);
        Compositor.DamageWindow(Dragging);
    }

    static Rect PreviewRect() => _previewAlpha->V > 0 ? Motion.Now(_preview).Inflate(2) : new Rect(0, 0, 0, 0);

    /// Where the window will land when it is let go.
    public static void DrawPreview(Canvas* b)
    {
        uint alpha = Motion.Alpha(_previewAlpha->V);
        if (alpha == 0)
            return;
        Rect r = Motion.Now(_preview);
        Paint.Round(b, r, Look.Radius, Look.Accent, alpha * 90 / 255);
        b->DrawRoundRect(r, Look.Radius, Look.Accent);
    }

    // ---------------------------------------------------------------- resizing

    static void BeginResize(int i, int edges)
    {
        Win* w = &Wm.Wins[i];
        _resizeRatio = Wm.InTiling(i);
        if (_resizeRatio && (edges & (EdgeLeft | EdgeRight)) == 0)
            return;   // rows of the stack are equal
        Resizing = i;
        _edges = edges;
        _pressX = PointerX;
        _pressY = PointerY;
        _resizeFrom = w->Target;
        if (!_resizeRatio) {
            w->Float = w->Target;
            w->Snap = Snap.None;
        }
        Pointer.SetShape(EdgeShape(edges));
        Bar.Changed();
    }

    static void DragResize()
    {
        Win* w = &Wm.Wins[Resizing];
        if (_resizeRatio) {
            Rect a = Wm.WorkArea();
            Wm.SetRatio((PointerX - a.X) / (double)a.W);
        } else {
            Rect f = _resizeFrom;
            int dx = PointerX - _pressX, dy = PointerY - _pressY;
            if ((_edges & EdgeRight) != 0)
                f.W = Clamp(f.W + dx, Wm.MinWidth, Width);
            if ((_edges & EdgeBottom) != 0)
                f.H = Clamp(f.H + dy, Wm.MinHeight, Height);
            if ((_edges & EdgeLeft) != 0) {
                f.W = Clamp(f.W - dx, Wm.MinWidth, Width);
                f.X = _resizeFrom.Right - f.W;
            }
            if ((_edges & EdgeTop) != 0) {
                f.H = Clamp(f.H - dy, Wm.MinHeight, _resizeFrom.Bottom - Look.BarHeight);
                f.Y = _resizeFrom.Bottom - f.H;
            }
            w->Float = f;
            Wm.Arrange();
        }
        // The edge is under the pointer, not on its way there.
        for (int k = 0; k < Wm.TileCount; k++) {
            int i = Wm.Tiles[k];
            if (i != Resizing && !(_resizeRatio && Wm.Shown(i) && Wm.InTiling(i)))
                continue;
            Compositor.DamageWindow(i);
            Motion.Jump(&Wm.Wins[i].Seen, Wm.Wins[i].Aim);
            Compositor.DamageWindow(i);
        }
    }

    // ---------------------------------------------------------------- letting go

    static void Drop()
    {
        int moved = Dragging, resized = Resizing;
        Snap snap = _dropSnap;
        int tile = _dropTile;
        int edges = _edges;
        EndDrag();
        if (moved >= 0) {
            if (tile >= 0)
                Wm.Swap(moved, tile);
            else if (snap != Snap.None)
                Wm.SetSnap(moved, snap);
        }
        if (resized >= 0) {
            ResizedEdges = edges;
            Wm.Arrange();   // ask for the final size
            if (!Wm.Wins[resized].Pending)
                ResizedEdges = 0;
        }
        UpdateHover();
    }

    static void CancelDrag()
    {
        if (Resizing >= 0 && !_resizeRatio)
            Wm.Wins[Resizing].Float = _resizeFrom;
        EndDrag();
        Wm.Arrange();
        UpdateHover();
    }

    /// Stops whatever is being dragged where it is.
    public static void EndDrag()
    {
        bool some = Dragging >= 0 || Resizing >= 0 || Overview.Dragged >= 0;
        Dragging = Resizing = _candidate = -1;
        _dropSnap = Snap.None;
        _dropTile = -1;
        Overview.Dragged = -1;
        if (!some)
            return;
        Compositor.Add(PreviewRect());
        Motion.Jump(_previewAlpha, 0);
        Pointer.SetShape(Pointer.Arrow);
        Wm.Arrange();
    }

    // ---------------------------------------------------------------- the overview's windows

    static void HoverDrop()
    {
        int index = -1;
        Area area = Overview.HitTest(PointerX, PointerY, out index);
        if (area != Area.Cell)
            index = -1;
        if (area == Area.Cell ? HoverArea == Area.Cell && HoverIndex == index : HoverArea == Area.None)
            return;
        DamageHover();
        HoverArea = area == Area.Cell ? Area.Cell : Area.None;
        HoverIndex = index;
        DamageHover();
    }

    static void DropThumb()
    {
        int i = Overview.Dragged;
        int to = HoverArea == Area.Cell ? HoverIndex : -1;
        EndDrag();
        if (to >= 0)
            Wm.SendTo(i, to);
        Compositor.DamageAll();
        UpdateHover();
    }
}
