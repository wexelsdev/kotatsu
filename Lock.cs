// The lock screen: the time, a sleeping cat and a field for the password. It is also where the password is chosen.
// While it is open the windows get no input at all (Shell asks Lock.Open first). It keeps people away from the desktop,
// not from the machine: Ctrl+Alt+Backspace is the kernel's and ends any desktop.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public enum Question { Unlock, Current, New, Again }

public static unsafe class Lock
{
    const int MaxLength = 100, FieldWidth = 300, FieldHeight = 44, MaxDots = 18;
    const ulong Pause = 1200;        // after a wrong password

    public static bool Open;
    static Question _question;
    static Spring* _amount;
    static Spring* _shake;
    static byte* _text;
    static byte* _first;             // the new password while it is asked for again
    static int _length, _dots, _firstLength;
    static string _note = "";        // under the field
    static bool _wrong;
    static ulong _wait;              // no answers before that

    public static void Start()
    {
        _amount = Memory.New<Spring>();
        _shake = Memory.New<Spring>();
        _text = Memory.NewArray<byte>(MaxLength + 8);
        _first = Memory.NewArray<byte>(MaxLength + 8);
    }

    /// Nothing of the desktop is to be seen.
    public static bool Covers => _amount->V >= 1;

    public static void Engage()
    {
        if (Open && _question == Question.Unlock)
            return;
        Secret.Load();
        Ask(Question.Unlock, Secret.Exists ? "Type the password" : "Press Enter");
        Show();
    }

    public static void ChoosePassword()
    {
        if (Open)
            return;
        Secret.Load();
        if (Secret.Exists)
            Ask(Question.Current, "The current password");
        else
            Ask(Question.New, "A new password");
        Show();
    }

    static void Show()
    {
        Open = true;
        Shell.LetGo();
        Motion.Go(_amount, 1);
        Compositor.DamageAll();
        Shell.Wake();
    }

    static void Close()
    {
        Open = false;
        Clear();
        Memory.Set(_first, 0, MaxLength);
        _firstLength = 0;
        Motion.Go(_amount, 0);
        Compositor.DamageAll();
        Shell.Wake();
        Shell.UpdateHover();
    }

    static void Clear()
    {
        Memory.Set(_text, 0, MaxLength);
        _length = _dots = 0;
    }

    static void Ask(Question question, string note)
    {
        _question = question;
        _note = note;
        _wrong = false;
        Clear();
        Changed();
    }

    static void Refuse(string note)
    {
        _note = note;
        _wrong = true;
        Clear();
        if (Motion.Enabled)
            _shake->Speed = 900;
        Changed();
        Shell.Wake();
    }

    // ---------------------------------------------------------------- keys

    public static void OnKey(ushort code, uint cp, byte mods)
    {
        if (Time.UptimeMs() < _wait)
            return;
        if (code == Keys.Enter) {
            Answer();
        } else if (code == Keys.Escape) {
            if (_question != Question.Unlock)
                Close();
            else
                Clear();
        } else if (code == Keys.Backspace) {
            if ((mods & Keys.ModCtrl) != 0) {
                Clear();
            } else if (_length > 0) {
                while (_length > 0 && (_text[--_length] & 0xC0) == 0x80) { }
                _text[_length] = 0;
                _dots--;
            }
        } else if (cp >= 32 && cp != 127 && cp < 0x800 && _length < MaxLength && (mods & (Keys.ModCtrl | Keys.ModAlt | Keys.ModSuper)) == 0) {
            if (cp < 0x80) {
                _text[_length++] = (byte)cp;
            } else {
                _text[_length++] = (byte)(0xC0 | (cp >> 6));
                _text[_length++] = (byte)(0x80 | (cp & 63));
            }
            _dots++;
        }
        Changed();
    }

    static void Answer()
    {
        switch (_question)
        {
            case Question.Unlock:
                if (!Secret.Exists || Secret.Check(_text, _length))
                    Close();
                else
                    Wrong();
                break;
            case Question.Current:
                if (Secret.Check(_text, _length))
                    Ask(Question.New, "A new password, or nothing for none");
                else
                    Wrong();
                break;
            case Question.New:
                if (_length == 0) {
                    if (Secret.Exists)
                        Save();
                    else
                        Close();
                    break;
                }
                Memory.Copy(_first, _text, MaxLength);
                _firstLength = _length;
                Ask(Question.Again, "Once more");
                break;
            default: {
                bool same = _length == _firstLength;
                for (int i = 0; i < _length && same; i++)
                    same = _text[i] == _first[i];
                if (same) {
                    Save();
                } else {
                    Ask(Question.New, "");
                    Refuse("They were different. A new password");
                }
                break;
            }
        }
    }

    static void Wrong()
    {
        Refuse("Wrong password");
        _wait = Time.UptimeMs() + Pause;
    }

    static void Save()
    {
        bool none = _length == 0;
        long r = Secret.Change(_text, _length);
        Close();
        if (r < 0)
            Toasts.Say("The password is not saved", Process.ErrorText(r), Look.IconLock);
        else
            Toasts.Say(none ? "The password is removed" : "The password is set", none ? "Enter opens the lock screen." : "The lock screen asks for it.", Look.IconLock);
    }

    // ---------------------------------------------------------------- drawing

    static Rect Field()
    {
        int x = (Shell.Width - FieldWidth) / 2 + Motion.Round(_shake->V);
        return new Rect(x, Shell.Height * 66 / 100, FieldWidth, FieldHeight);
    }

    /// The cat, the field and the line below.
    static void Changed()
    {
        Rect f = Field();
        Compositor.Add(new Rect(f.X - 60, f.Y - 150, f.W + 120, f.H + 210));
    }

    public static void MinutePassed()
    {
        if (Open)
            Compositor.DamageAll();
    }

    public static bool Step(double seconds)
    {
        bool shake = Motion.Step(_shake, seconds, 0.3), amount = Motion.Step(_amount, seconds, 0.004);
        if (shake)
            Changed();
        if (amount)
            Compositor.DamageAll();
        return shake || amount;
    }

    public static void Draw(Canvas* b)
    {
        uint alpha = Motion.Alpha(_amount->V);
        if (alpha == 0)
            return;
        Paint.Fade(b, Wallpaper.Frosted, b->Clip, alpha);
        int rise = (int)((1 - Maths.Clamp(_amount->V, 0, 1)) * -24);
        int middle = Shell.Width / 2;

        byte* text = stackalloc byte[MaxDots * 4];
        Text t = new Text(text, MaxDots * 4);
        DateTime now = Clock.Today();
        t.Write($"{now.Hour:D2}:{now.Minute:D2}");
        int top = Shell.Height * 25 / 100 + rise;
        Look.Digits->Draw(b, middle - Look.Digits->Measure(text) / 2, top, text, Look.Text, alpha);
        t = new Text(text, MaxDots * 4);
        t.Write(Clock.DayName(now.WeekDay));
        t.Write($", {now.Day} ");
        t.Write(Clock.MonthName(now.Month));
        Look.Large->Draw(b, middle - Look.Large->Measure(text) / 2, top + 66, text, Look.TextQuiet, alpha);

        // Asleep until somebody types; it looks at the last dot.
        Rect f = Field().Offset(0, rise);
        double to = _dots == 0 ? 0 : Maths.Clamp((_dots - MaxDots / 2) * 0.5, -4, 4);
        Look.Cat(b, middle, f.Y - 62, 34, Look.Accent, Look.AccentInk, to, _dots == 0 ? 0 : 3, _dots > 0 || _wrong ? 1 : 0, alpha);

        Paint.Panel(b, f, FieldHeight / 2, Look.Frame, _wrong ? Look.Bad : _dots > 0 ? Look.Accent : 0x5A5376, alpha);
        int shown = _dots > MaxDots ? MaxDots : _dots;
        for (int i = 0; i < shown; i++)
            b->FillCircle(middle + _shake->V + (i - (shown - 1) / 2.0) * 14, f.Y + FieldHeight / 2.0, 4, Look.Text, alpha);
        if (shown == 0)
            Look.Icon(b, Look.IconLock, f.X + f.W / 2, f.Y + FieldHeight / 2, Look.TextQuiet, alpha);
        Look.Ui->Draw(b, middle - Look.Ui->Measure(_note) / 2, f.Bottom + 26, _note, _wrong ? Look.Bad : Look.TextQuiet, alpha);
        if (_question != Question.Unlock) {
            const string Leave = "Esc: leave it as it is";
            Look.Small->Draw(b, middle - Look.Small->Measure(Leave) / 2, f.Bottom + 48, Leave, 0x8782A0, alpha);
        }
    }
}
