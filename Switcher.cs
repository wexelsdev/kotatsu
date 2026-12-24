// Alt+Tab: the windows of this workspace, most recent first, while Alt is held.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Switcher
{
    const int Width = 380, Row = 40, Pad = 8, Max = 12;

    public static bool Open;
    static int* _list;
    static int _count, _selected;
    static Spring* _mark;

    public static void Start()
    {
        _list = Memory.NewArray<int>(Max);
        _mark = Memory.New<Spring>();
    }

    static Rect Box()
    {
        int h = _count * Row + 2 * Pad;
        return new Rect((Shell.Width - Width) / 2, (Shell.Height - h) / 2, Width, h);
    }

    static void Damage() => Compositor.Add(Paint.ShadowRect(Box().Inflate(2)));

    /// The first press opens the list on the previous window, each further one moves on.
    public static void Next(int step)
    {
        if (!Open) {
            _count = 0;
            for (int pass = 0; pass < 2; pass++) {   // minimised ones come last
                for (int k = Wm.StackCount - 1; k >= 0 && _count < Max; k--) {
                    int i = Wm.Stack[k];
                    if (Wm.Alive(i) && Wm.Wins[i].Workspace == Wm.Current && WindowServer.Get(i)->Minimized == (pass == 1))
                        _list[_count++] = i;
                }
            }
            if (_count == 0)
                return;
            Open = true;
            _selected = Wm.Focus < 0 ? -1 : 0;
            Motion.Jump(_mark, 0);
        }
        _selected = (_selected + step + _count) % _count;
        Motion.Go(_mark, _selected);
        Damage();
        Shell.Wake();
    }

    public static void Finish(bool take)
    {
        if (!Open)
            return;
        Damage();
        Open = false;
        if (take && _selected >= 0 && _selected < _count)
            Wm.Activate(_list[_selected]);
    }

    /// A window in the list has closed.
    public static void Forget(int i)
    {
        for (int n = 0; n < _count && Open; n++) {
            if (_list[n] == i)
                Finish(false);
        }
    }

    public static bool Step(double seconds)
    {
        if (!Motion.Step(_mark, seconds, 0.02) || !Open)
            return false;
        Damage();
        return true;
    }

    public static void Draw(Canvas* b)
    {
        if (!Open)
            return;
        Rect box = Box();
        if (!Paint.ShadowRect(box).Overlaps(b->Clip))
            return;
        Paint.Shadow(b, box, 190);
        Paint.Panel(b, box.Inflate(1), 14, Look.Frame, 0x5A5376);
        Paint.Round(b, new Rect(box.X + Pad, box.Y + Pad + Motion.Round(_mark->V * Row), Width - 2 * Pad, Row), 9, Look.Selected);
        for (int n = 0; n < _count; n++) {
            ServerWindow* s = WindowServer.Get(_list[n]);
            int y = box.Y + Pad + n * Row + Row / 2;
            Look.Icon(b, Look.IconFor(s->Title), box.X + 30, y, n == _selected ? Look.Accent : Look.TextQuiet);
            Look.Ui->Draw(b, box.X + 52, y, s->Title, s->Minimized ? Look.TextQuiet : Look.Text, 255, Width - 52 - 24);
        }
    }
}
