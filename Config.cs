// /etc/kotatsu/config, then /mnt/kotatsu.conf over it: settings, key bindings, programs to start. One setting per line.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public enum Act
{
    None, Spawn, Launcher, Overview, Close, Tiling, Float, Maximize, Fullscreen, Minimize, Left, Right, Up, Down, Shrink, Grow,
    Next, Previous, Workspace, Send, Reload, Exit, Lock, Password, Louder, Quieter, Mute,
}

public unsafe struct Binding
{
    public byte Mods;                // may hold Config.ModKey
    public ushort Code;
    public Act Action;
    public int Number;               // Workspace, Send: 0…8, or StepBack / StepOn
    public fixed byte Path[64];      // Spawn
    public fixed byte Args[64];
}

public static unsafe class Config
{
    public const int MaxBindings = 96, StepBack = -1, StepOn = -2;
    const byte ModKey = 128;         // "Mod" in a binding: whichever key `mod` names, also when a later line changes it
    const string UserPath = "/mnt/kotatsu.conf", SystemPath = "/etc/kotatsu/config";

    public static byte Mod = Keys.ModSuper;
    public static int Gap = 10;
    public static int Workspaces = 4;
    public static bool Tiling;
    public static int LockAfter;     // minutes without input, 0 = never
    public static byte* Wallpaper;   // a picture's path, empty = the painted one
    public static Binding* Bindings;
    public static int BindingCount;

    static byte* _word;   // the parser's current word
    static int _bad;      // the first line that made no sense, 0 = none
    static bool _badUser;

    /// A whole small file, NUL-terminated (free it), or null.
    public static byte* ReadText(string path)
    {
        const int Max = 16384;
        long fd = File.Open(path, File.Read);
        if (fd < 0)
            return null;
        byte* text = (byte*)Memory.AllocZeroed(Max);
        long at = 0, n = 0;
        while (at < Max - 1 && (n = File.ReadBytes((int)fd, text + at, (ulong)(Max - 1 - at))) > 0)
            at += n;
        File.Close((int)fd);
        text[at] = 0;
        return text;
    }

    /// `first`: also open the programs of the `start` lines.
    public static void Load(bool first)
    {
        if (Bindings == null) {
            Bindings = Memory.NewArray<Binding>(MaxBindings);
            _word = Memory.NewArray<byte>(64);
            Wallpaper = Memory.NewArray<byte>(64);
        }
        Wallpaper[0] = 0;
        LockAfter = 0;
        _bad = 0;
        BindingCount = 0;
        bool system = Apply(SystemPath, first), user = Apply(UserPath, first);
        if (!system && !user)
            Console.WriteLine("kotatsu: no /etc/kotatsu/config: only the mouse and the Super key work");
        if (_bad > 0) {
            byte* text = stackalloc byte[96];
            Text t = new Text(text, 96);
            t.Write($"line {_bad} of {(_badUser ? UserPath : SystemPath)} is not understood");
            Toasts.Say("Settings", text, Look.IconReload);
        }
    }

    static bool Apply(string path, bool first)
    {
        byte* text = ReadText(path);
        if (text == null)
            return false;
        int number = 1;
        byte* line = text;
        while (*line != 0) {
            byte* end = line;
            bool comment = false;
            while (*end != 0 && *end != '\n') {
                comment |= *end == '#';
                if (comment || *end == '\r')
                    *end = (byte)' ';
                end++;
            }
            byte after = *end;
            *end = 0;
            if (!Line(line, first)) {
                Console.WriteLine($"{path}: line {number} is not understood");
                if (_bad == 0) {
                    _bad = number;
                    _badUser = Str.Equals(Str.Bytes(path), UserPath);
                }
            }
            number++;
            line = after == 0 ? end : end + 1;
        }
        Memory.Free(text);
        return true;
    }

    public static bool Matches(Binding* b, ushort code, byte mods)
    {
        byte want = (b->Mods & ModKey) != 0 ? (byte)(b->Mods & ~ModKey | Mod) : b->Mods;
        return b->Code == code && want == mods;
    }

    /// The next word into _word; false at the end of the line.
    static bool Word(ref byte* p)
    {
        while (*p == ' ' || *p == '\t')
            p++;
        int n = 0;
        while (*p != 0 && *p != ' ' && *p != '\t') {
            if (n < 63)
                _word[n++] = *p;
            p++;
        }
        _word[n] = 0;
        return n > 0;
    }

    static int Number()
    {
        int v = 0;
        for (byte* p = _word; *p >= '0' && *p <= '9' && v < 10000; p++)
            v = v * 10 + (*p - '0');
        return v;
    }

    static bool Line(byte* p, bool first)
    {
        if (!Word(ref p))
            return true;
        if (Str.Equals(_word, "bind"))
            return Bind(p);
        if (Str.Equals(_word, "start")) {
            if (!Word(ref p))
                return false;
            if (first) {
                byte* path = stackalloc byte[64];
                Memory.Copy(path, _word, 64);
                Rest(p, _word);
                Shell.Launch(path, _word);
            }
            return true;
        }
        if (Str.Equals(_word, "mod")) {
            Word(ref p);
            Mod = Str.Equals(_word, "alt") ? Keys.ModAlt : Keys.ModSuper;
            return Str.Equals(_word, "alt") || Str.Equals(_word, "super");
        }
        if (Str.Equals(_word, "gap")) {
            Word(ref p);
            Gap = Shell.Clamp(Number(), 0, 48);
            return true;
        }
        if (Str.Equals(_word, "workspaces")) {
            Word(ref p);
            if (first)   // windows live on them: the number stays while the desktop runs
                Workspaces = Shell.Clamp(Number(), 1, 9);
            return true;
        }
        if (Str.Equals(_word, "animations")) {
            Word(ref p);
            Motion.Enabled = !Str.Equals(_word, "off");
            return true;
        }
        if (Str.Equals(_word, "wallpaper")) {
            Rest(p, Wallpaper);
            if (Str.Equals(Wallpaper, "none"))
                Wallpaper[0] = 0;
            return true;
        }
        if (Str.Equals(_word, "lock-after")) {
            Word(ref p);
            LockAfter = Str.Equals(_word, "never") ? 0 : Shell.Clamp(Number(), 0, 1440);
            return true;
        }
        if (Str.Equals(_word, "tiling")) {
            Word(ref p);
            Tiling = Str.Equals(_word, "on");
            return true;
        }
        return false;
    }

    /// Writes `wallpaper PATH` into the user's settings in place of the old line; everything else there stays.
    public static long SaveWallpaper(byte* path)
    {
        const int Room = 16384;
        FileStat st = default;
        long r = File.Stat(UserPath, out st);
        if (r >= 0 && st.Size > Room - 256)
            return Process.ErrNoMemory;
        byte* old = ReadText(UserPath);
        if (r >= 0 && old == null)
            return Process.ErrNotFound;
        byte* made = (byte*)Memory.AllocZeroed(Room);
        Text t = new Text(made, Room);
        for (byte* p = old; p != null && *p != 0;) {
            byte* word = p;
            while (*word == ' ' || *word == '\t')
                word++;
            bool drop = Str.StartsWith(word, "wallpaper ") || Str.StartsWith(word, "wallpaper\t");
            bool end = false;
            for (; *p != 0 && !end; p++) {
                end = *p == '\n';
                if (!drop)
                    t.WriteChar(*p);
            }
        }
        if (t.Length > 0 && made[t.Length - 1] != '\n')
            t.WriteChar((byte)'\n');
        t.Write("wallpaper ");
        t.Write(path);
        t.WriteChar((byte)'\n');
        long fd = File.Open(UserPath, File.Write | File.Create | File.Truncate);
        r = fd;
        if (fd >= 0) {
            r = File.WriteBytes((int)fd, made, (ulong)t.Length);
            File.Close((int)fd);
            if (r >= 0)
                r = r == t.Length ? 0 : Process.ErrNoMemory;
        }
        Memory.Free(old);
        Memory.Free(made);
        return r;
    }

    static void Rest(byte* p, byte* output)
    {
        while (*p == ' ' || *p == '\t')
            p++;
        int n = 0;
        while (*p != 0 && n < 63)
            output[n++] = *p++;
        while (n > 0 && (output[n - 1] == ' ' || output[n - 1] == '\t'))
            n--;
        output[n] = 0;
    }

    static bool Bind(byte* p)
    {
        if (BindingCount == MaxBindings || !Word(ref p))
            return false;
        Binding* b = &Bindings[BindingCount];
        *b = default;
        // Mod+Ctrl+Key
        byte* part = _word;
        for (byte* s = _word; ; s++) {
            if (*s != 0 && (*s != '+' || s == part))
                continue;
            bool last = *s == 0;
            *s = 0;
            if (last) {
                b->Code = KeyCode(part);
                break;
            }
            if (Str.Equals(part, "Mod"))
                b->Mods |= ModKey;
            else if (Str.Equals(part, "Super"))
                b->Mods |= Keys.ModSuper;
            else if (Str.Equals(part, "Ctrl"))
                b->Mods |= Keys.ModCtrl;
            else if (Str.Equals(part, "Alt"))
                b->Mods |= Keys.ModAlt;
            else if (Str.Equals(part, "Shift"))
                b->Mods |= Keys.ModShift;
            else
                return false;
            part = s + 1;
        }
        if (b->Code == 0 || !Word(ref p))
            return false;
        for (int i = 0; i < BindingCount; i++) {   // a later line replaces an earlier one
            if (Bindings[i].Code == b->Code && Bindings[i].Mods == b->Mods) {
                Binding made = *b;
                BindingCount--;
                Bindings[i] = Bindings[BindingCount];
                b = &Bindings[BindingCount];
                *b = made;
                break;
            }
        }
        if (Str.Equals(_word, "none"))
            return true;
        b->Action = Action(_word);
        if (b->Action == Act.None)
            return false;
        if (b->Action == Act.Spawn) {
            if (!Word(ref p))
                return false;
            Memory.Copy(b->Path, _word, 64);
            Rest(p, b->Args);
        } else if (b->Action == Act.Workspace || b->Action == Act.Send) {
            if (!Word(ref p))
                return false;
            b->Number = Str.Equals(_word, "previous") ? StepBack : Str.Equals(_word, "next") ? StepOn : Number() - 1;
            if (b->Number == -1 && !Str.Equals(_word, "previous"))
                return false;
        }
        BindingCount++;
        return true;
    }

    const string ActionNames = "spawn launcher overview close tiling float maximize fullscreen minimize left right up down shrink grow next previous workspace send reload exit lock password louder quieter mute ";

    static Act Action(byte* name)
    {
        int index = 1, at = 0;
        bool same = true;
        for (int i = 0; i < ActionNames.Length; i++) {
            char c = ActionNames[i];
            if (c == ' ') {
                if (same && name[at] == 0)
                    return (Act)index;
                index++;
                at = 0;
                same = true;
                continue;
            }
            if (same && name[at] == c)
                at++;
            else
                same = false;
        }
        return Act.None;
    }

    // Set 1 scancodes from 0x02 on; a space is a key without a character here.
    public const string KeyLetters = "1234567890-=  qwertyuiop[]  asdfghjkl;'` \\zxcvbnm,./";

    static ushort KeyCode(byte* name)
    {
        if (name[0] != 0 && name[1] == 0) {
            byte c = Look.Lower(name[0]);
            for (int i = 0; i < KeyLetters.Length; i++) {
                if (KeyLetters[i] == c && c != ' ')
                    return (ushort)(i + 2);
            }
            return 0;
        }
        if (name[0] == 'F' && name[1] >= '1' && name[1] <= '9') {
            int n = name[1] - '0';
            if (name[2] != 0)
                n = n * 10 + (name[2] - '0');
            return n <= 10 ? (ushort)(Keys.F1 + n - 1) : n == 11 ? Keys.F11 : n == 12 ? Keys.F12 : (ushort)0;
        }
        if (Str.Equals(name, "Return") || Str.Equals(name, "Enter"))
            return Keys.Enter;
        if (Str.Equals(name, "Space"))
            return Keys.Space;
        if (Str.Equals(name, "Tab"))
            return Keys.Tab;
        if (Str.Equals(name, "Escape"))
            return Keys.Escape;
        if (Str.Equals(name, "Left"))
            return Keys.Left;
        if (Str.Equals(name, "Right"))
            return Keys.Right;
        if (Str.Equals(name, "Up"))
            return Keys.Up;
        if (Str.Equals(name, "Down"))
            return Keys.Down;
        if (Str.Equals(name, "PageUp"))
            return Keys.PageUp;
        if (Str.Equals(name, "PageDown"))
            return Keys.PageDown;
        if (Str.Equals(name, "Home"))
            return Keys.Home;
        if (Str.Equals(name, "End"))
            return Keys.End;
        if (Str.Equals(name, "Delete"))
            return Keys.Delete;
        if (Str.Equals(name, "VolumeUp"))
            return 0x130;
        if (Str.Equals(name, "VolumeDown"))
            return 0x12E;
        if (Str.Equals(name, "VolumeMute"))
            return 0x120;
        if (Str.Equals(name, "Minus"))
            return 0x0C;
        if (Str.Equals(name, "Equal"))
            return 0x0D;
        return 0;
    }
}
