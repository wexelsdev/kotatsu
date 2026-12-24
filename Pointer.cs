// The mouse pointer: smooth shapes, drawn once at start as two masks (outline and fill).
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Pointer
{
    public const int Arrow = 0, EastWest = 1, NorthSouth = 2, Falling = 3, Rising = 4, Move = 5, Count = 6;   // Falling: ↖↘
    const int Size = 28, Centre = 14;

    public static int Shape;
    static Canvas* _fill;
    static Canvas* _outline;

    public static void Start()
    {
        _fill = Memory.NewArray<Canvas>(Count);
        _outline = Memory.NewArray<Canvas>(Count);
        double* p = stackalloc double[20];
        for (int shape = 0; shape < Count; shape++) {
            _fill[shape] = Canvas.Create(Size, Size);
            _outline[shape] = Canvas.Create(Size, Size);
            if (shape == Arrow) {
                Put(p, 0, 0, 0);
                Put(p, 1, 0, 15.5);
                Put(p, 2, 3.7, 12.2);
                Put(p, 3, 6.3, 18);
                Put(p, 4, 9, 16.8);
                Put(p, 5, 6.4, 11.2);
                Put(p, 6, 11.3, 10.9);
                for (int i = 0; i < 14; i++)
                    p[i] += 3;
                Add(shape, p, 7);
            } else if (shape == Move) {
                Arrows(p, 0);
                Add(shape, p, 10);
                Arrows(p, Maths.Pi / 2);
                Add(shape, p, 10);
            } else {
                Arrows(p, shape == EastWest ? 0 : shape == NorthSouth ? Maths.Pi / 2 : shape == Falling ? Maths.Pi / 4 : -Maths.Pi / 4);
                Add(shape, p, 10);
            }
        }
    }

    static void Put(double* p, int i, double x, double y)
    {
        p[i * 2] = x;
        p[i * 2 + 1] = y;
    }

    /// ↔ turned by `angle`, in the middle.
    static void Arrows(double* p, double angle)
    {
        Put(p, 0, -9.5, 0);
        Put(p, 1, -5, -4.5);
        Put(p, 2, -5, -1.2);
        Put(p, 3, 5, -1.2);
        Put(p, 4, 5, -4.5);
        Put(p, 5, 9.5, 0);
        Put(p, 6, 5, 4.5);
        Put(p, 7, 5, 1.2);
        Put(p, 8, -5, 1.2);
        Put(p, 9, -5, 4.5);
        double c = Maths.Cos(angle), s = Maths.Sin(angle);
        for (int i = 0; i < 10; i++) {
            double x = p[i * 2], y = p[i * 2 + 1];
            Put(p, i, Centre + x * c - y * s, Centre + x * s + y * c);
        }
    }

    static void Add(int shape, double* p, int points)
    {
        Paint.Polygon(&_fill[shape], p, points, 0xFFFFFF);
        Paint.Polygon(&_outline[shape], p, points, 0xFFFFFF, 255, 1.4);
    }

    public static Rect Bounds()
    {
        int hot = Shape == Arrow ? 3 : Centre;
        return new Rect(Shell.PointerX - hot, Shell.PointerY - hot, Size, Size);
    }

    public static void SetShape(int shape)
    {
        if (shape == Shape)
            return;
        Compositor.Add(Bounds());
        Shape = shape;
        Compositor.Add(Bounds());
    }

    public static void Draw(Canvas* b)
    {
        Rect r = Bounds();
        if (!r.Overlaps(b->Clip))
            return;
        Paint.Mask(b, &_outline[Shape], r.X, r.Y, 0x14111F);
        Paint.Mask(b, &_fill[Shape], r.X, r.Y, 0xFFFFFF);
    }
}
