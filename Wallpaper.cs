// Dusk behind a mountain that happens to be a cat asleep: painted once at start for whatever size the screen has.
// Or a picture from a file (`wallpaper` in the settings), which covers the screen.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Wallpaper
{
    public static Canvas* Sharp;
    public static Canvas* Frosted;   // blurred and darkened: the overview's background
    public static Canvas* Small;     // for the workspace strip

    static uint _seed;
    static byte* _shown;             // path of the picture on show, empty = the painted one

    static uint Random()
    {
        _seed ^= _seed << 13;
        _seed ^= _seed >> 17;
        _seed ^= _seed << 5;
        return _seed;
    }

    public static void Start(int width, int height)
    {
        Sharp = Memory.New<Canvas>();
        *Sharp = Canvas.Create(width, height);
        Frosted = Memory.New<Canvas>();
        *Frosted = Canvas.Create(width, height);
        Small = Memory.New<Canvas>();
        *Small = Canvas.Create(width / 8, height / 8);
        _shown = Memory.NewArray<byte>(64);
        Dusk();
        Derive();
    }

    static void Derive()
    {
        Paint.Frost(Sharp, Sharp->Bounds, Frosted, 0x100E18, 150);
        Paint.Surface(Small, Sharp, Sharp->Bounds, Small->Bounds, 0, 0, 255, true);
    }

    /// Shows what the settings ask for.
    public static void Apply()
    {
        if (Str.Equals(_shown, Config.Wallpaper))
            return;
        bool ok = Config.Wallpaper[0] == 0 || Put(Config.Wallpaper);
        if (!ok) {
            Refused(Config.Wallpaper);
            if (_shown[0] == 0)
                return;
        }
        if (!ok || Config.Wallpaper[0] == 0) {
            Dusk();
            _shown[0] = 0;
        }
        Changed();
    }

    /// The user gave the desktop a picture: show it and remember it.
    public static void Choose(byte* path)
    {
        if (Str.Length(path) > 62) {
            Toasts.Say("The path is too long", path, Look.IconPicture);
            return;
        }
        if (!Put(path)) {
            Refused(path);
            return;
        }
        Memory.Copy(Config.Wallpaper, path, Str.Length(path) + 1);
        Changed();
        long r = Config.SaveWallpaper(path);
        if (r < 0)
            Toasts.Say("The wallpaper is not remembered", Process.ErrorText(r), Look.IconPicture);
    }

    static void Refused(byte* path)
    {
        byte* text = stackalloc byte[160];
        Text t = new Text(text, 160);
        t.Write(path);
        t.Write(": ");
        t.Write(Picture.Error);
        Toasts.Say("The wallpaper cannot be shown", text, Look.IconPicture);
    }

    static void Changed()
    {
        Derive();
        Bar.NewWallpaper();
        Compositor.DamageAll();
    }

    /// The picture over the whole screen, its middle when the shapes differ.
    static bool Put(byte* path)
    {
        Canvas picture = default;
        if (!Picture.Load(path, &picture))
            return false;
        long w = picture.Width, h = picture.Height;
        if (w * Sharp->Height > h * Sharp->Width)
            w = h * Sharp->Width / Sharp->Height;
        else
            h = w * Sharp->Height / Sharp->Width;
        w = w < 1 ? 1 : w;
        h = h < 1 ? 1 : h;
        Cover(&picture, new Rect((int)(picture.Width - w) / 2, (int)(picture.Height - h) / 2, (int)w, (int)h));
        picture.Free();
        Memory.Copy(_shown, path, Str.Length(path) + 1);
        return true;
    }

    /// `from` of the picture scaled to Sharp: the average of what falls on a pixel, or a mix of neighbours when it grows.
    static void Cover(Canvas* p, Rect from)
    {
        int width = Sharp->Width, height = Sharp->Height;
        bool grows = from.W < width;
        for (int y = 0; y < height; y++) {
            uint* output = Sharp->Row(y);
            if (grows) {
                Grow(p, from, y, output);
                continue;
            }
            int y0 = from.Y + (int)((long)y * from.H / height), y1 = from.Y + (int)((long)(y + 1) * from.H / height);
            if (y1 <= y0)
                y1 = y0 + 1;
            for (int x = 0; x < width; x++) {
                int x0 = from.X + (int)((long)x * from.W / width), x1 = from.X + (int)((long)(x + 1) * from.W / width);
                if (x1 <= x0)
                    x1 = x0 + 1;
                int r = 0, g = 0, b = 0, n = (x1 - x0) * (y1 - y0);
                for (int sy = y0; sy < y1; sy++) {
                    uint* s = p->Row(sy);
                    for (int sx = x0; sx < x1; sx++) {
                        r += Color.R(s[sx]);
                        g += Color.G(s[sx]);
                        b += Color.B(s[sx]);
                    }
                }
                output[x] = Color.Rgb(r / n, g / n, b / n);
            }
        }
    }

    /// Source position of the middle of pixel `i`, in 1/256 of a pixel, inside the source.
    static int Place(int i, int size, int of) =>
        Shell.Clamp((int)((2 * i + 1) * (long)of * 128 / size) - 128, 0, (of - 1) * 256);

    static void Grow(Canvas* p, Rect from, int y, uint* output)
    {
        int sy = Place(y, Sharp->Height, from.H), fy = sy & 255;
        uint* a = p->Row(from.Y + (sy >> 8)) + from.X;
        uint* b = fy > 0 ? a + p->Stride : a;
        for (int x = 0; x < Sharp->Width; x++) {
            int sx = Place(x, Sharp->Width, from.W), fx = sx & 255;
            int at = sx >> 8, next = fx > 0 ? at + 1 : at;
            output[x] = Color.Mix(Color.Mix(a[at], a[next], fx), Color.Mix(b[at], b[next], fx), fy);
        }
    }

    static void Dusk()
    {
        int width = Sharp->Width, height = Sharp->Height;
        _seed = 0x2545F491;
        Sky(Sharp);
        Stars(Sharp);
        Moon(Sharp, width * 0.655, height * 0.33, height * 0.062);
        Ridge(Sharp, 0.70, 0.030, 1.7, 0.6, 0x6B4560, 0x54395A);
        SleepingCat(Sharp);
        Ridge(Sharp, 0.905, 0.028, 2.3, 2.4, 0x211B33, 0x191528);
        Ridge(Sharp, 0.965, 0.022, 3.1, 4.4, 0x15121F, 0x110F1A);
    }

    static uint SkyStop(int i) => i switch
    {
        0 => 0x15142Bu, 1 => 0x27203Fu, 2 => 0x543352u, 3 => 0x9C5361u, 4 => 0xDB8C6Eu, _ => 0xF0B083u,
    };

    /// 4 × 4 ordered dither: eight bits are too few for a gradient this slow.
    const string Bayer = "082:<4>63;19?7=5";

    static void Sky(Canvas* c)
    {
        int bottom = c->Height * 78 / 100;
        uint* four = stackalloc uint[4];
        for (int y = 0; y < c->Height; y++) {
            int at = y >= bottom ? 5 * 4096 - 1 : (int)((long)y * 5 * 4096 / bottom);
            uint a = SkyStop(at >> 12), b = SkyStop((at >> 12) + 1);
            int t = at & 4095;
            int r = Color.R(a) * 4096 + (Color.R(b) - Color.R(a)) * t;
            int g = Color.G(a) * 4096 + (Color.G(b) - Color.G(a)) * t;
            int bl = Color.B(a) * 4096 + (Color.B(b) - Color.B(a)) * t;
            for (int x = 0; x < 4; x++) {
                int d = (Bayer[(y & 3) * 4 + x] - '0') * 256 + 128;
                four[x] = Color.Rgb((r + d) >> 12, (g + d) >> 12, (bl + d) >> 12);
            }
            uint* row = c->Row(y);
            for (int x = 0; x < c->Width; x++)
                row[x] = four[x & 3];
        }
    }

    static void Stars(Canvas* c)
    {
        for (int i = 0; i < c->Width * c->Height / 9000; i++) {
            int x = (int)(Random() % (uint)c->Width), y = (int)(Random() % (uint)(c->Height * 45 / 100));
            uint a = 40 + Random() % 150;
            a = a * (uint)(c->Height / 2 - y) / (uint)(c->Height / 2);   // they drown in the glow
            c->FillCircle(x + 0.5, y + 0.5, a > 110 ? 0.9 : 0.5, 0xFFF3E2, a);
        }
    }

    static void Moon(Canvas* c, double x, double y, double r)
    {
        c->FillCircle(x, y, r, 0xFBE6CC);
        c->FillCircle(x - r * 0.32, y - r * 0.18, r * 0.2, 0xEFD3B4);
        c->FillCircle(x + r * 0.3, y + r * 0.34, r * 0.13, 0xEFD3B4);
        c->FillCircle(x + r * 0.2, y - r * 0.45, r * 0.09, 0xEFD3B4);
    }

    const int Samples = 4;   // of a silhouette's height within one column: steep edges stay smooth

    /// Everything below the heights `y` of column x; the colour goes from `top` at `from` to `bottom` `fade` pixels lower.
    static void Column(Canvas* c, int x, double* y, uint top, uint bottom, int from, int fade)
    {
        double high = y[0];
        for (int i = 1; i < Samples; i++)
            high = Maths.Min(high, y[i]);
        for (int py = Shell.Clamp((int)Maths.Floor(high), 0, c->Height); py < c->Height; py++) {
            double cover = 0;
            for (int i = 0; i < Samples; i++)
                cover += Maths.Clamp(py + 1 - y[i], 0, 1);
            uint color = Color.Mix(top, bottom, (py - from) * 256 / fade);
            if (cover < Samples)
                c->BlendPixel(x, py, color, (uint)(cover * 255 / Samples));
            else
                c->Pixels[(long)py * c->Stride + x] = color;
        }
    }

    /// A hilly line across the picture at `level` (0 top … 1 bottom).
    static void Ridge(Canvas* c, double level, double swing, double waves, double phase, uint top, uint bottom)
    {
        double* y = stackalloc double[Samples];
        for (int x = 0; x < c->Width; x++) {
            double t = x / (double)c->Width * Maths.Pi * 2;
            double h = level + swing * (Maths.Sin(t * waves + phase) * 0.6 + Maths.Sin(t * waves * 2.3 + phase * 1.7) * 0.28 + Maths.Sin(t * waves * 5.1 + phase) * 0.1);
            for (int i = 0; i < Samples; i++)   // gentle slopes: one height will do
                y[i] = h * c->Height;
            Column(c, x, y, top, bottom, (int)((level - swing) * c->Height), c->Height / 6);
        }
    }

    /// The outline of a cat's head from the front: two ears, a crown between them, cheeks running out into slopes.
    static double CatLine(double u)
    {
        double a = Maths.Abs(u);
        double h;
        if (a < 0.30)
            h = 0.66 + 0.03 * Maths.Cos(a / 0.30 * Maths.Pi / 2);                    // crown
        else if (a < 0.56)
            h = 0.66 + 0.34 * Maths.Pow((a - 0.30) / 0.26, 1.15);                    // inner side of the ear
        else if (a < 0.74)
            h = 1.0 - 0.52 * Maths.Pow((a - 0.56) / 0.18, 0.9);                      // outer side
        else
            h = 0.48 * Maths.Exp(-(a - 0.74) * 1.9);                                 // cheek and slope
        return h;
    }

    static void SleepingCat(Canvas* c)
    {
        double cx = c->Width * 0.40, half = c->Height * 0.42, tall = c->Height * 0.42, ground = c->Height * 0.90;
        const uint Top = 0x3D2D4A, Bottom = 0x2A2239;
        double* y = stackalloc double[Samples];
        for (int x = 0; x < c->Width; x++) {
            for (int i = 0; i < Samples; i++)
                y[i] = ground - tall * CatLine((x + (i + 0.5) / Samples - cx) / half);
            Column(c, x, y, Top, Bottom, (int)(ground - tall), (int)tall);
        }
        // closed eyes and a nose, just light enough to be found
        const uint Line = 0x6E4F68;
        double ey = ground - tall * 0.33, w = half * 0.15;
        for (int side = -1; side <= 1; side += 2) {
            double ex = cx + side * half * 0.36;
            for (int n = 0; n < 12; n++) {
                double a0 = n / 12.0 * 2 - 1, a1 = (n + 1) / 12.0 * 2 - 1;
                c->LineAA(ex + a0 * w, ey + (1 - a0 * a0) * w * 0.5, ex + a1 * w, ey + (1 - a1 * a1) * w * 0.5, half * 0.018, Line);
            }
        }
        double ny = ey + half * 0.17, s = half * 0.045;
        Paint.Triangle(c, cx - s, ny - s * 0.6, cx + s, ny - s * 0.6, cx, ny + s * 0.6, 0x94607A);
    }
}
