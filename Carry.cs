// Carrying a text from one program to another, as a rule a file's path: a chip beside the pointer, and messages to the
// window under it. A picture dropped on the wallpaper becomes the wallpaper.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Carry
{
    const int Height = 30, MaxWidth = 240;

    public static bool Active;
    static int _over = -1;           // window that was told
    static int _width;

    public static void Begin()
    {
        Active = true;
        _over = -1;
        int w = Look.Ui->Measure(WindowServer.DragLabel) + 46;
        _width = w > MaxWidth ? MaxWidth : w;
        Damage();
        Move();
    }

    static Rect Box() => new Rect(
        Shell.Clamp(Shell.PointerX + 14, 4, Shell.Width - _width - 4),
        Shell.Clamp(Shell.PointerY + 16, 4, Shell.Height - Height - 4), _width, Height);

    static void Damage() => Compositor.Add(Paint.ShadowRect(Box().Inflate(1)));

    /// Around every change of the pointer's place.
    public static void PointerMoves()
    {
        if (Active)
            Damage();
    }

    public static void Move()
    {
        int index = -1;
        Area area = Shell.AreaAt(Shell.PointerX, Shell.PointerY, out index);
        if (area == Area.Task && index != Wm.Focus)
            Wm.Activate(index);      // a window that is covered comes up to be dropped on
        int over = area == Area.Content ? index : -1;
        if (over != _over) {
            if (_over >= 0)
                WindowServer.SendDrag(_over, Protocol.DragLeave, 0, 0);
            _over = over;
        }
        if (over >= 0) {
            ServerWindow* s = WindowServer.Get(over);
            WindowServer.SendDrag(over, Protocol.DragOver, Shell.PointerX - s->X, Shell.PointerY - s->Y);
        }
    }

    public static void Drop()
    {
        int index = -1;
        Area area = Shell.AreaAt(Shell.PointerX, Shell.PointerY, out index);
        int over = _over;
        _over = -1;                  // Drop ends it for the window: no DragLeave
        Cancel();
        if (over >= 0) {
            ServerWindow* s = WindowServer.Get(over);
            WindowServer.SendDrop(over, Shell.PointerX - s->X, Shell.PointerY - s->Y);
            Wm.Activate(over);
        } else if (area == Area.None && !Overview.Open) {
            if (Picture.Known(WindowServer.DragText))
                Wallpaper.Choose(WindowServer.DragText);
            else
                Toasts.Say("Not a picture", "The desktop takes PNG and BMP pictures as its wallpaper.", Look.IconPicture);
        }
    }

    public static void Cancel()
    {
        if (!Active)
            return;
        if (_over >= 0)
            WindowServer.SendDrag(_over, Protocol.DragLeave, 0, 0);
        Damage();
        Active = false;
        _over = -1;
    }

    public static void Forget(int window)
    {
        if (_over == window)
            _over = -1;
    }

    public static void Draw(Canvas* b)
    {
        if (!Active)
            return;
        Rect box = Box();
        if (!Paint.ShadowRect(box).Overlaps(b->Clip))
            return;
        Paint.Shadow(b, box, 150);
        Paint.Panel(b, box.Inflate(1), 9, Look.Selected, Look.Accent);
        Look.Icon(b, Look.IconFiles, box.X + 19, box.Y + Height / 2, Look.Accent);
        Look.Ui->Draw(b, box.X + 34, box.Y + Height / 2, WindowServer.DragLabel, Look.Text, 255, _width - 44);
    }
}
