// The launcher: type a few letters, Enter. Programs from /etc/kotatsu/apps and what the desktop itself can do;
// anything else is taken for a command to run.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public unsafe struct Entry
{
    public fixed byte Name[40];
    public fixed byte Path[64];
    public fixed byte Args[64];
    public Act Action;       // Spawn, or something of the desktop's
    public int Icon;
}

public static unsafe class Launcher
{
    const int MaxEntries = 32, MaxRows = 7;
    const int Width = 480, Header = 58, Row = 40, Pad = 8;
    const int MaxHeight = Header + MaxRows * Row + Pad;

    public static bool Open;
    static Spring* _amount;
    static Spring* _height;
    static Spring* _mark;          // the selected row, sliding
    static Entry* _entries;
    static int _count;
    static int* _found;
    static int _foundCount, _selected, _first;
    static byte* _query;           // what was typed
    static byte* _latin;           // the same keys on a Latin keyboard: "еук" finds Terminal too
    static int _queryLength, _latinLength;
    static bool _failed;           // the command did not start
    static Canvas* _ground;        // the blurred screen behind the panel, taken when it opens
    static Canvas* _face;          // the finished panel
    static bool _stale;

    public static void Start()
    {
        _amount = Memory.New<Spring>();
        _height = Memory.New<Spring>();
        _mark = Memory.New<Spring>();
        _entries = Memory.NewArray<Entry>(MaxEntries);
        _found = Memory.NewArray<int>(MaxEntries);
        _query = Memory.NewArray<byte>(128);
        _latin = Memory.NewArray<byte>(128);
        _ground = Memory.New<Canvas>();
        *_ground = Canvas.Create(Width, MaxHeight);
        _face = Memory.New<Canvas>();
        *_face = Canvas.Create(Width, MaxHeight);
        LoadEntries();
    }

    public static void LoadEntries()
    {
        _count = 0;
        byte* text = Config.ReadText("/etc/kotatsu/apps");
        byte* p = text;
        while (p != null && *p != 0 && _count < MaxEntries - 7) {
            Entry* e = &_entries[_count];
            *e = default;
            bool comment = *p == '#';
            int field = 0, at = 0;
            for (; *p != 0 && *p != '\n'; p++) {
                if (*p == ';') {
                    field++;
                    at = 0;
                } else if (*p != '\r') {
                    if (field == 0 && at < 39)
                        e->Name[at++] = *p;
                    else if (field == 1 && at < 63)
                        e->Path[at++] = *p;
                    else if (field == 2 && at < 63)
                        e->Args[at++] = *p;
                }
            }
            if (*p == '\n')
                p++;
            if (comment || e->Name[0] == 0 || e->Path[0] == 0 || !File.Exists(e->Path))   // ports may not be installed
                continue;
            e->Action = Act.Spawn;
            e->Icon = Look.IconFor(e->Name);
            _count++;
        }
        Memory.Free(text);
        AddAction("Window overview", Act.Overview, Look.IconOverview);
        AddAction("Toggle tiling", Act.Tiling, Look.IconTiled);
        AddAction("Lock screen", Act.Lock, Look.IconLock);
        AddAction("Lock password", Act.Password, Look.IconLock);
        AddAction("Reload settings", Act.Reload, Look.IconReload);
        AddAction("Exit desktop", Act.Exit, Look.IconExit);
    }

    static void AddAction(string name, Act action, int icon)
    {
        Entry* e = &_entries[_count++];
        *e = default;
        Text t = new Text(e->Name, 40);
        t.Write(name);
        e->Action = action;
        e->Icon = icon;
    }

    // ---------------------------------------------------------------- opening

    static Rect Box(int height)
    {
        int rise = (int)((1 - _amount->V) * -14);
        return new Rect((Shell.Width - Width) / 2, Shell.Height * 18 / 100 + rise, Width, height);
    }

    static int FullHeight() => Header + (_foundCount > 0 ? (_foundCount < MaxRows ? _foundCount : MaxRows) : 1) * Row + Pad;

    public static void Damage() => Compositor.Add(Paint.ShadowRect(Box(MaxHeight).Inflate(16)));

    public static void Toggle()
    {
        if (Open) {
            Close();
            return;
        }
        Shell.EndDrag();
        Open = true;
        _queryLength = _latinLength = 0;
        _query[0] = _latin[0] = 0;
        Search();
        Motion.Jump(_height, FullHeight());
        Motion.Jump(_mark, 0);
        // What is under the panel, without the panel: drawn once more, blurred once, kept.
        Rect under = new Rect((Shell.Width - Width) / 2, Shell.Height * 18 / 100, Width, MaxHeight);
        Compositor.Draw(under, false);
        Paint.Frost(Compositor.Back, under, _ground, Look.Frame, 205);
        Compositor.Add(under);
        Motion.Go(_amount, 1);
        Bar.Changed();
        Damage();
        Shell.Wake();
    }

    public static void Close()
    {
        Open = false;
        Motion.Go(_amount, 0);
        Bar.Changed();
        Damage();
        Shell.Wake();
    }

    public static bool Step(double seconds)
    {
        bool a = Motion.Step(_amount, seconds, 0.01), h = Motion.Step(_height, seconds, 0.5), m = Motion.Step(_mark, seconds, 0.02);
        if (m)
            _stale = true;
        if (a || h || m)
            Damage();
        return a || h || m;
    }

    // ---------------------------------------------------------------- searching

    /// 0 not found, 1 somewhere inside, 2 at the start of a word, 3 at the very start.
    static int Match(byte* name, byte* query)
    {
        if (query[0] == 0)
            return 0;
        int best = 0;
        for (int at = 0; name[at] != 0; at++) {
            int k = 0;
            while (query[k] != 0 && Look.Lower(name[at + k]) == Look.Lower(query[k]))
                k++;
            if (query[k] != 0)
                continue;
            int rank = at == 0 ? 3 : name[at - 1] == ' ' ? 2 : 1;
            if (rank > best)
                best = rank;
        }
        return best;
    }

    static void Search()
    {
        _foundCount = 0;
        _failed = false;
        for (int rank = 3; rank >= 1; rank--) {
            for (int i = 0; i < _count; i++) {
                int m;
                if (_queryLength == 0) {
                    m = _entries[i].Action == Act.Spawn || _entries[i].Action == Act.Exit ? 3 : 0;
                } else {
                    int typed = Match(_entries[i].Name, _query), latin = Match(_entries[i].Name, _latin);
                    m = typed > latin ? typed : latin;
                }
                if (m == rank)
                    _found[_foundCount++] = i;
            }
        }
        _selected = _first = 0;
        _stale = true;
        Motion.Go(_height, FullHeight());
        Motion.Jump(_mark, 0);
        Damage();
        Shell.Wake();
    }

    static void Select(int n)
    {
        if (_foundCount == 0)
            return;
        _selected = (n + _foundCount) % _foundCount;
        if (_selected < _first)
            _first = _selected;
        if (_selected >= _first + MaxRows)
            _first = _selected - MaxRows + 1;
        Motion.Go(_mark, _selected - _first);
        _stale = true;
        Damage();
        Shell.Wake();
    }

    public static void OnKey(ushort code, uint cp, byte mods)
    {
        if (code == Keys.Escape) {
            Close();
        } else if (code == Keys.Enter) {
            Run();
        } else if (code == Keys.Down || code == Keys.Tab && (mods & Keys.ModShift) == 0) {
            Select(_selected + 1);
        } else if (code == Keys.Up || code == Keys.Tab) {
            Select(_selected - 1);
        } else if (code == Keys.Backspace) {
            while (_queryLength > 0 && (_query[--_queryLength] & 0xC0) == 0x80) { }
            _query[_queryLength] = 0;
            if ((mods & Keys.ModCtrl) != 0)
                _queryLength = _latinLength = 0;
            if (_latinLength > 0)
                _latinLength--;
            _query[_queryLength] = 0;
            _latin[_latinLength] = 0;
            Search();
        } else if (cp >= 32 && cp != 127 && cp < 0x800 && _queryLength < 60 && (mods & (Keys.ModCtrl | Keys.ModAlt)) == 0) {
            if (cp < 0x80) {
                _query[_queryLength++] = (byte)cp;
            } else {
                _query[_queryLength++] = (byte)(0xC0 | (cp >> 6));
                _query[_queryLength++] = (byte)(0x80 | (cp & 63));
            }
            _query[_queryLength] = 0;
            int key = code - 2;
            _latin[_latinLength++] = cp < 0x80 ? (byte)cp : key >= 0 && key < Config.KeyLetters.Length ? (byte)Config.KeyLetters[key] : (byte)'?';
            _latin[_latinLength] = 0;
            Search();
        }
    }

    static void Run()
    {
        if (_foundCount == 0) {
            // a command: the first word is the program
            byte* line = stackalloc byte[128];
            int n = 0;
            for (; _query[n] != 0; n++)
                line[n] = _query[n];
            line[n] = 0;
            byte* args = line;
            while (*args != 0 && *args != ' ')
                args++;
            if (*args != 0)
                *args++ = 0;
            if (!Shell.Launch(line, args)) {
                _failed = true;
                _stale = true;
                Damage();
                return;
            }
            Close();
            return;
        }
        Entry* e = &_entries[_found[_selected]];
        Close();
        if (e->Action == Act.Spawn)
            Shell.Launch(e->Path, e->Args);
        else
            Shell.Do(e->Action, 0);
    }

    // ---------------------------------------------------------------- mouse

    public static bool Contains(int x, int y) => Open && Box(FullHeight()).Contains(x, y);

    static int RowAt(int x, int y)
    {
        Rect box = Box(FullHeight());
        int row = y - box.Y - Header;
        if (!box.Contains(x, y) || row < 0 || row / Row >= MaxRows || _first + row / Row >= _foundCount)
            return -1;
        return _first + row / Row;
    }

    public static void PointerMoved(int x, int y)
    {
        int n = RowAt(x, y);
        if (n >= 0 && n != _selected)
            Select(n);
    }

    public static void Click(int x, int y)
    {
        int n = RowAt(x, y);
        if (n >= 0)
            _selected = n;
        if (n >= 0 || _foundCount == 0 && y > Box(0).Y + Header)
            Run();
    }

    public static void Wheel(int notches) => Select(Shell.Clamp(_selected + notches, 0, _foundCount - 1));

    // ---------------------------------------------------------------- drawing

    static void Render()
    {
        Canvas* c = _face;
        c->Blit(_ground, c->Bounds, 0, 0);
        int middle = Header / 2;
        Look.Icon(c, Look.IconSearch, 28, middle, Look.TextQuiet);
        int x = 50;
        if (_queryLength == 0) {
            Look.Large->Draw(c, x + 7, middle, "Search or run a command", 0x8E89A8, 255, Width - x - 20);
        } else {
            x += Look.Large->Draw(c, x, middle, _query, Look.Text, 255, Width - x - 24);
        }
        c->FillRect(new Rect(x + 1, middle - 13, 2, 26), Look.Accent);
        c->FillRect(new Rect(0, Header - 5, Width, 1), Look.Outline);

        if (_foundCount == 0) {
            byte* text = stackalloc byte[160];
            Text t = new Text(text, 160);
            t.Write(_failed ? "There is no program called “" : "Run “");
            for (byte* p = _query; *p != 0 && !(_failed && *p == ' '); p++)
                t.WriteChar(*p);
            t.Write("”");
            Look.Icon(c, Look.IconRun, 28, Header + Row / 2, _failed ? Look.Bad : Look.Accent);
            Look.Ui->Draw(c, 50, Header + Row / 2, text, Look.Text, 255, Width - 70);
            return;
        }
        Paint.Round(c, new Rect(Pad, Header + Motion.Round(_mark->V * Row), Width - 2 * Pad, Row), 9, Look.Selected);
        for (int n = 0; n < MaxRows && _first + n < _foundCount; n++) {
            Entry* e = &_entries[_found[_first + n]];
            int y = Header + n * Row + Row / 2;
            bool on = _first + n == _selected;
            Look.Icon(c, e->Icon, 28, y, on ? Look.Accent : Look.TextQuiet);
            Look.Ui->Draw(c, 50, y, e->Name, Look.Text, 255, Width - 70);
        }
    }

    public static void Draw(Canvas* b)
    {
        uint alpha = Motion.Alpha(_amount->V);
        if (alpha == 0)
            return;
        if (_stale) {
            Render();
            _stale = false;
        }
        int h = Motion.Round(_height->V);
        if (h > MaxHeight)
            h = MaxHeight;
        Rect box = Box(h);
        Paint.Shadow(b, box, 190 * alpha / 255);
        Paint.Round(b, box.Inflate(1), 14, 0x5A5376, alpha);
        Paint.Surface(b, _face, new Rect(0, 0, Width, h), box, 13, 15, alpha, false);
    }
}
