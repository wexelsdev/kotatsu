// The volume: a speaker on the bar and a small panel under it. The panel opens by a click, and for a moment when the
// volume changes by the wheel or a key. The volume belongs to the sound device: `volume` in a shell changes the same one.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Sound
{
    const int Width = 250, Height = 46, TrackX = 46, TrackWidth = 146;
    const int Step5 = 5;
    const ulong Glance = 1600;       // ms the panel stays after a change

    public static bool Available;
    public static int Level;
    public static bool Open;
    public static bool Holding;      // the slider follows the pointer
    static int _before = 50;         // the volume to come back to from silence
    static ulong _until;             // when a panel nobody asked for goes; 0 = it was asked for
    static ulong _nextLook;
    static Spring* _amount;

    public static void Start()
    {
        _amount = Memory.New<Spring>();
        Read();
    }

    /// The device is open only for a moment: it has few places, and they are for programs that play.
    static void Read()
    {
        long fd = Audio.Open();
        if (fd < 0) {
            if (fd == Process.ErrNotFound)
                Available = false;
            return;
        }
        long v = Audio.Volume((int)fd);
        File.Close((int)fd);
        Available = v >= 0;
        if (v >= 0 && v != Level) {
            Level = (int)v;
            Changed();
        }
    }

    /// Notifications make room for the open panel.
    public static int Room => Open ? Height + 12 : 0;

    static void Changed()
    {
        Bar.Changed();
        Damage();
    }

    static void Set(int level)
    {
        level = Shell.Clamp(level, 0, 100);
        long fd = Audio.Open();
        if (fd < 0)
            return;
        if (Audio.SetVolume((int)fd, (uint)level) >= 0)
            Level = level;
        File.Close((int)fd);
        Changed();
    }

    // ---------------------------------------------------------------- what the user does

    /// Louder (1) or quieter (-1).
    public static void Change(int direction)
    {
        if (!Available)
            return;
        Set(Level + direction * Step5);
        Show(false);
    }

    public static void Mute()
    {
        if (!Available)
            return;
        if (Level > 0) {
            _before = Level;
            Set(0);
        } else {
            Set(_before);
        }
        Show(false);
    }

    public static void Toggle()
    {
        if (Open && _until == 0)
            Close();
        else
            Show(true);
    }

    static void Show(bool stay)
    {
        if (stay || !Open)
            _until = stay ? 0 : Time.UptimeMs() + Glance;
        else if (_until != 0)
            _until = Time.UptimeMs() + Glance;
        Open = true;
        Motion.Go(_amount, 1);
        Toasts.Arrange();
        Changed();
        Shell.Wake();
    }

    public static void Close()
    {
        if (!Open)
            return;
        Open = Holding = false;
        Motion.Go(_amount, 0);
        Toasts.Arrange();
        Changed();
        Shell.Wake();
    }

    static Rect Box()
    {
        Rect icon = Bar.VolumeRect();
        int x = Shell.Clamp(icon.X + icon.W / 2 - Width / 2, 8, Shell.Width - Width - 8);
        return new Rect(x, Look.BarHeight + 8 + (int)((1 - _amount->V) * -10), Width, Height);
    }

    static void Damage() => Compositor.Add(Paint.ShadowRect(Box().Inflate(12)));

    public static bool Contains(int x, int y) => Open && Box().Contains(x, y);

    public static void Press(int x)
    {
        if (x < Box().X + TrackX - 8) {
            Mute();
            return;
        }
        Holding = true;
        Drag(x);
    }

    public static void Drag(int x)
    {
        int level = Shell.Clamp((x - Box().X - TrackX) * 100 / TrackWidth, 0, 100);
        if (level != Level)
            Set(level);
        if (_until != 0)
            _until = Time.UptimeMs() + Glance;
    }

    // ---------------------------------------------------------------- time and drawing

    /// Milliseconds until there is something to do.
    public static long Tick(ulong now)
    {
        if (now >= _nextLook) {      // another program may have changed it
            _nextLook = now + 1000;
            if (!Holding)
                Read();
        }
        if (!Open || _until == 0 || Holding)
            return 1000;
        if (Contains(Shell.PointerX, Shell.PointerY))
            _until = now + Glance;
        if (now >= _until) {
            Close();
            return 0;
        }
        return (long)(_until - now);
    }

    public static bool Step(double seconds)
    {
        Rect before = Box();
        if (!Motion.Step(_amount, seconds, 0.01))
            return false;
        Compositor.Add(Paint.ShadowRect(before.Inflate(2)));
        Damage();
        return true;
    }

    public static int Icon() => Level == 0 ? Look.IconSilent : Level < 50 ? Look.IconQuiet : Look.IconLoud;

    public static void Draw(Canvas* b)
    {
        uint alpha = Motion.Alpha(_amount->V);
        Rect box = Box();
        if (alpha == 0 || !Paint.ShadowRect(box).Overlaps(b->Clip))
            return;
        Paint.Shadow(b, box, 170 * alpha / 255);
        Paint.Panel(b, box.Inflate(1), Look.Radius, Look.Frame, 0x5A5376, alpha);
        int middle = box.Y + Height / 2;
        Look.Icon(b, Icon(), box.X + 24, middle, Level == 0 ? Look.TextQuiet : Look.Accent, alpha);
        Rect track = new Rect(box.X + TrackX, middle - 3, TrackWidth, 6);
        Paint.Round(b, track, 3, Look.Selected, alpha);
        int filled = TrackWidth * Level / 100;
        Paint.Round(b, new Rect(track.X, track.Y, filled, 6), 3, Look.Accent, alpha);
        b->FillCircle(track.X + filled, middle, Holding ? 8 : 7, Look.Text, alpha);
        byte* text = stackalloc byte[8];
        Text t = new Text(text, 8);
        t.WriteDec((long)Level);
        Look.Ui->Draw(b, box.Right - 16 - Look.Ui->Measure(text), middle, text, Look.Text, alpha);
    }
}
