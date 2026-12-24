// Drawing the compositor needs beyond Canvas: scaled surfaces with round corners and opacity, soft shadows that
// follow the corners, blur, smooth triangles and polygons (ears, pointers), and icon masks.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Paint
{
    const int MaxRadius = 24;
    public const int ShadowSize = 26, ShadowDrop = 6;
    const int ShadowReach = ShadowSize + MaxRadius;

    static byte** _corners;      // radius → radius × radius coverage of the top-left corner
    static byte* _shadow;        // squared distance from the corner circle's centre → darkness, for ShadowRadius
    public const int ShadowRadius = 12;
    static int* _columns;        // Surface: destination column → source column (16.16)

    public static void Start(int screenWidth)
    {
        _corners = (byte**)Memory.AllocZeroed((MaxRadius + 1) * 8);
        _columns = Memory.NewArray<int>((ulong)screenWidth + 1);
        _shadow = Memory.NewArray<byte>(ShadowReach * ShadowReach);
        for (int d2 = 0; d2 < ShadowReach * ShadowReach; d2++) {
            double t = 1 - (Maths.Sqrt(d2) - ShadowRadius) / ShadowSize;
            if (t > 1)
                t = 1;
            _shadow[d2] = t <= 0 ? (byte)0 : (byte)(255 * t * t);
        }
    }

    static byte* Corner(int radius)
    {
        if (_corners[radius] != null)
            return _corners[radius];
        byte* c = Memory.NewArray<byte>((ulong)(radius * radius));
        for (int y = 0; y < radius; y++) {
            for (int x = 0; x < radius; x++) {
                double dx = radius - x - 0.5, dy = radius - y - 0.5;
                double cover = radius - Maths.Sqrt(dx * dx + dy * dy) + 0.5;
                c[y * radius + x] = cover <= 0 ? (byte)0 : cover >= 1 ? (byte)255 : (byte)(cover * 255);
            }
        }
        _corners[radius] = c;
        return c;
    }

    static int FitRadius(Rect r, int radius)
    {
        if (radius > MaxRadius)
            radius = MaxRadius;
        if (radius * 2 > r.W)
            radius = r.W / 2;
        if (radius * 2 > r.H)
            radius = r.H / 2;
        return radius < 0 ? 0 : radius;
    }

    /// Coverage of pixel (x, y) of a w × h box; only called for rows that have corners.
    static uint CornerCover(byte* corner, int radius, int corners, int x, int y, int w, int h)
    {
        int cx = x < radius ? x : x >= w - radius ? w - 1 - x : -1;
        int cy = y < radius ? y : h - 1 - y;
        if (cx < 0)
            return 255;
        int which = (x < radius ? 1 : 2) << (y < radius ? 0 : 2);
        return (corners & which) != 0 ? corner[cy * radius + cx] : 255u;
    }

    /// d = d + (s - d) × a / 256 for a whole row; no branches, so the compiler makes SIMD of it.
    static void MixRow(uint* d, uint* s, int count, uint a)
    {
        uint inv = 256 - a;
        for (int i = 0; i < count; i++) {
            uint dv = d[i], sv = s[i];
            uint rb = ((sv & 0xFF00FF) * a + (dv & 0xFF00FF) * inv) >> 8;
            uint g = ((sv & 0x00FF00) * a + (dv & 0x00FF00) * inv) >> 8;
            d[i] = (rb & 0xFF00FF) | (g & 0x00FF00);
        }
    }

    static void TintRow(uint* d, uint color, int count, uint a)
    {
        uint inv = 256 - a;
        uint rbs = (color & 0xFF00FF) * a, gs = (color & 0x00FF00) * a;
        for (int i = 0; i < count; i++) {
            uint dv = d[i];
            uint rb = (rbs + (dv & 0xFF00FF) * inv) >> 8;
            uint g = (gs + (dv & 0x00FF00) * inv) >> 8;
            d[i] = (rb & 0xFF00FF) | (g & 0x00FF00);
        }
    }

    public static void Tint(Canvas* c, Rect r, uint color, uint alpha)
    {
        Rect box = r.Intersect(c->Clip);
        for (int y = box.Y; y < box.Bottom; y++)
            TintRow(c->Row(y) + box.X, color, box.W, alpha + (alpha >> 7));
    }

    /// `src` over the canvas at the same place, `alpha` of it.
    public static void Fade(Canvas* c, Canvas* src, Rect r, uint alpha)
    {
        Rect box = r.Intersect(c->Clip);
        for (int y = box.Y; y < box.Bottom; y++)
            MixRow(c->Row(y) + box.X, src->Row(y) + box.X, box.W, alpha + (alpha >> 7));
    }

    /// A filled box; corners: bit 0 top-left, 1 top-right, 2 bottom-left, 3 bottom-right.
    public static void Round(Canvas* c, Rect r, int radius, uint color, uint alpha = 255, int corners = 15)
    {
        Rect box = r.Intersect(c->Clip);
        if (box.IsEmpty || alpha == 0)
            return;
        radius = FitRadius(r, radius);
        byte* corner = radius > 0 ? Corner(radius) : null;
        uint value = color & 0xFFFFFF;
        for (int y = box.Y; y < box.Bottom; y++) {
            uint* row = c->Row(y);
            int from = box.X, to = box.Right;
            int ry = y - r.Y;
            if (radius > 0 && (ry < radius || ry >= r.H - radius)) {
                for (; from < to && from < r.X + radius; from++)
                    row[from] = Color.Blend(row[from], color, CornerCover(corner, radius, corners, from - r.X, ry, r.W, r.H) * alpha / 255);
                for (; to > from && to > r.Right - radius; to--)
                    row[to - 1] = Color.Blend(row[to - 1], color, CornerCover(corner, radius, corners, to - 1 - r.X, ry, r.W, r.H) * alpha / 255);
            }
            if (to <= from)
                continue;
            if (alpha >= 255)
                Memory.Fill32(row + from, value, (ulong)(to - from));
            else
                TintRow(row + from, color, to - from, alpha + (alpha >> 7));
        }
    }

    /// A box with a one-pixel outline.
    public static void Panel(Canvas* c, Rect r, int radius, uint fill, uint outline, uint alpha = 255)
    {
        Round(c, r, radius, outline, alpha);
        Round(c, r.Inflate(-1), radius - 1, fill, alpha);
    }

    static uint Average(uint a, uint b) => ((a >> 1) & 0x7F7F7F) + ((b >> 1) & 0x7F7F7F);

    /// Part `from` of `src` stretched over `to`, with round corners and an opacity. `smooth`: average four samples
    /// for each pixel (thumbnails that stand still), else take the nearest one (things in motion).
    public static void Surface(Canvas* c, Canvas* src, Rect from, Rect to, int radius, int corners, uint alpha, bool smooth)
    {
        from = from.Intersect(src->Bounds);
        Rect box = to.Intersect(c->Clip);
        if (box.IsEmpty || from.IsEmpty || alpha == 0)
            return;
        radius = FitRadius(to, radius);
        byte* corner = radius > 0 ? Corner(radius) : null;
        bool same = from.W == to.W && from.H == to.H;
        int stepX = (int)(((long)from.W << 16) / to.W), stepY = (int)(((long)from.H << 16) / to.H);
        if (!same) {
            for (int x = box.X; x < box.Right; x++)
                _columns[x - box.X] = from.X + (int)(((long)(x - to.X) * stepX + stepX / 2) >> 16);
        }
        int near = smooth ? (stepX >> 17) : 0, below = smooth ? (stepY >> 17) : 0;
        if (smooth && near == 0)
            near = 1;
        if (smooth && below == 0)
            below = 1;
        uint* line = stackalloc uint[box.W];
        uint mix = alpha + (alpha >> 7);
        for (int y = box.Y; y < box.Bottom; y++) {
            int ry = y - to.Y;
            uint* d = c->Row(y);
            uint* pixels;
            if (same) {
                pixels = src->Row(from.Y + ry) + from.X + (box.X - to.X);
            } else {
                int sy = from.Y + (int)(((long)ry * stepY + stepY / 2) >> 16);
                uint* s = src->Row(sy);
                if (smooth) {
                    uint* s2 = src->Row(sy + below < from.Bottom ? sy + below : sy);
                    int last = from.Right - 1;
                    for (int i = 0; i < box.W; i++) {
                        int a = _columns[i], b = a + near > last ? last : a + near;
                        line[i] = Average(Average(s[a], s[b]), Average(s2[a], s2[b]));
                    }
                } else {
                    for (int i = 0; i < box.W; i++)
                        line[i] = s[_columns[i]];
                }
                pixels = line;
            }
            int left = 0, right = box.W;
            if (radius > 0 && (ry < radius || ry >= to.H - radius)) {
                for (; left < right && box.X + left < to.X + radius; left++) {
                    uint cover = CornerCover(corner, radius, corners, box.X + left - to.X, ry, to.W, to.H);
                    d[box.X + left] = Color.Blend(d[box.X + left], pixels[left], cover * alpha / 255);
                }
                for (; right > left && box.X + right > to.Right - radius; right--) {
                    int at = box.X + right - 1;
                    uint cover = CornerCover(corner, radius, corners, at - to.X, ry, to.W, to.H);
                    d[at] = Color.Blend(d[at], pixels[right - 1], cover * alpha / 255);
                }
            }
            if (right <= left)
                continue;
            if (alpha >= 255)
                Memory.Copy(d + box.X + left, pixels + left, (ulong)(right - left) * 4);
            else
                MixRow(d + box.X + left, pixels + left, right - left, mix);
        }
    }

    // ---------------------------------------------------------------- shadows

    public static Rect ShadowRect(Rect r) => r.Offset(0, ShadowDrop).Inflate(ShadowSize);

    /// A soft shadow around a box with corners of about ShadowRadius; strength 0…255 at its edge.
    public static void Shadow(Canvas* c, Rect r, uint strength)
    {
        Rect s = r.Offset(0, ShadowDrop);
        Rect area = s.Inflate(ShadowSize).Intersect(c->Clip);
        if (area.IsEmpty || strength == 0 || r.W < 2 * ShadowRadius || r.H < 2 * ShadowRadius)
            return;
        Rect core = s.Inflate(-ShadowRadius);   // distances count from here: the shadow's corners are round too
        for (int y = area.Y; y < area.Bottom; y++) {
            int dy = y < core.Y ? core.Y - y : y >= core.Bottom ? y - core.Bottom + 1 : 0;
            uint* row = c->Row(y);
            // What the box itself covers on this row (its corners excepted) needs no shadow.
            bool cornerRow = y < r.Y + ShadowRadius || y >= r.Bottom - ShadowRadius;
            int inset = cornerRow ? ShadowRadius : 0;
            bool covered = y >= r.Y && y < r.Bottom;
            for (int x = area.X; x < area.Right; x++) {
                if (covered && x >= r.X + inset && x < r.Right - inset) {
                    x = r.Right - inset - 1;
                    continue;
                }
                int dx = x < core.X ? core.X - x : x >= core.Right ? x - core.Right + 1 : 0;
                int d2 = dx * dx + dy * dy;
                if (d2 >= ShadowReach * ShadowReach)
                    continue;
                uint a = _shadow[d2] * strength >> 8;
                if (a == 0)
                    continue;
                uint inv = 256 - a, v = row[x];
                row[x] = (((v & 0xFF00FF) * inv >> 8) & 0xFF00FF) | (((v & 0x00FF00) * inv >> 8) & 0x00FF00);
            }
        }
    }

    // ---------------------------------------------------------------- blur

    /// Three box blurs one way: `count` pixels `stride` apart, close enough to a Gaussian.
    static void BlurLine(uint* p, int count, int stride, int radius, uint* tmp)
    {
        for (int pass = 0; pass < 3; pass++) {
            int r = 0, g = 0, b = 0, n = 2 * radius + 1;
            for (int i = -radius; i <= radius; i++) {
                uint v = p[(i < 0 ? 0 : i >= count ? count - 1 : i) * stride];
                r += Color.R(v);
                g += Color.G(v);
                b += Color.B(v);
            }
            for (int i = 0; i < count; i++) {
                tmp[i] = Color.Rgb(r / n, g / n, b / n);
                int drop = i - radius, add = i + radius + 1;
                uint gone = p[(drop < 0 ? 0 : drop) * stride], come = p[(add >= count ? count - 1 : add) * stride];
                r += Color.R(come) - Color.R(gone);
                g += Color.G(come) - Color.G(gone);
                b += Color.B(come) - Color.B(gone);
            }
            for (int i = 0; i < count; i++)
                p[i * stride] = tmp[i];
        }
    }

    /// `out` (the size of `r`) = that part of `src`, blurred, with `alpha` of `tint` over it. The blur works on a
    /// quarter-size copy: sixteen times less work, and nobody can tell.
    public static void Frost(Canvas* src, Rect r, Canvas* output, uint tint, uint alpha)
    {
        const int Shrink = 4, Radius = 5;
        int w = (r.W + Shrink - 1) / Shrink, h = (r.H + Shrink - 1) / Shrink;
        Canvas small = Canvas.Create(w, h);
        uint* tmp = Memory.NewArray<uint>((ulong)(w > h ? w : h));
        if (small.Pixels == null || tmp == null)
            return;
        for (int y = 0; y < h; y++) {
            for (int x = 0; x < w; x++) {
                int sx = Shell.Clamp(r.X + x * Shrink + 1, 0, src->Width - 2), sy = Shell.Clamp(r.Y + y * Shrink + 1, 0, src->Height - 2);
                uint* s = src->Row(sy) + sx;
                uint* s2 = src->Row(sy + 1) + sx;
                small.Pixels[y * w + x] = Average(Average(s[0], s[1]), Average(s2[0], s2[1]));
            }
        }
        for (int y = 0; y < h; y++)
            BlurLine(small.Row(y), w, 1, Radius, tmp);
        for (int x = 0; x < w; x++)
            BlurLine(small.Pixels + x, h, w, Radius, tmp);
        for (int y = 0; y < output->Height; y++) {
            uint* d = output->Row(y);
            int y0 = y / Shrink, y1 = y0 + 1 < h ? y0 + 1 : y0, fy = y % Shrink * 64;
            uint* a = small.Row(y0);
            uint* b = small.Row(y1);
            for (int x = 0; x < output->Width; x++) {
                int x0 = x / Shrink, x1 = x0 + 1 < w ? x0 + 1 : x0, fx = x % Shrink * 64;
                uint v = Color.Mix(Color.Mix(a[x0], a[x1], fx), Color.Mix(b[x0], b[x1], fx), fy);
                d[x] = Color.Blend(v, tint, alpha);
            }
        }
        Memory.Free(tmp);
        small.Free();
    }

    // ---------------------------------------------------------------- shapes

    /// Signed distance from (px, py) to the polygon's edge: positive inside.
    static double PolygonDistance(double* xy, int points, double px, double py)
    {
        double best = 1e9;
        bool inside = false;
        for (int i = 0, j = points - 1; i < points; j = i++) {
            double ax = xy[j * 2], ay = xy[j * 2 + 1], bx = xy[i * 2], by = xy[i * 2 + 1];
            double vx = bx - ax, vy = by - ay;
            double t = Maths.Clamp(((px - ax) * vx + (py - ay) * vy) / (vx * vx + vy * vy + 1e-9), 0, 1);
            double ex = px - ax - t * vx, ey = py - ay - t * vy;
            double d = Maths.Sqrt(ex * ex + ey * ey);
            if (d < best)
                best = d;
            if ((ay > py) != (by > py) && px < (bx - ax) * (py - ay) / (by - ay) + ax)
                inside = !inside;
        }
        return inside ? best : -best;
    }

    /// A smooth polygon (x, y pairs), grown by `grow` pixels with round corners.
    public static void Polygon(Canvas* c, double* xy, int points, uint color, uint alpha = 255, double grow = 0)
    {
        double x0 = 1e9, y0 = 1e9, x1 = -1e9, y1 = -1e9;
        for (int i = 0; i < points; i++) {
            x0 = Maths.Min(x0, xy[i * 2]);
            x1 = Maths.Max(x1, xy[i * 2]);
            y0 = Maths.Min(y0, xy[i * 2 + 1]);
            y1 = Maths.Max(y1, xy[i * 2 + 1]);
        }
        int left = (int)Maths.Floor(x0 - grow - 1), top = (int)Maths.Floor(y0 - grow - 1);
        Rect box = new Rect(left, top, (int)(x1 + grow + 2) - left, (int)(y1 + grow + 2) - top).Intersect(c->Clip);
        for (int y = box.Y; y < box.Bottom; y++) {
            for (int x = box.X; x < box.Right; x++) {
                double cover = PolygonDistance(xy, points, x + 0.5, y + 0.5) + grow + 0.5;
                if (cover > 0)
                    c->BlendPixel(x, y, color, cover >= 1 ? alpha : (uint)(cover * alpha));
            }
        }
    }

    public static void Triangle(Canvas* c, double ax, double ay, double bx, double by, double cx, double cy, uint color, uint alpha = 255)
    {
        double* p = stackalloc double[6];
        p[0] = ax;
        p[1] = ay;
        p[2] = bx;
        p[3] = by;
        p[4] = cx;
        p[5] = cy;
        Polygon(c, p, 3, color, alpha);
    }

    /// `mask` (white on black: brightness is coverage) in `color`.
    public static void Mask(Canvas* c, Canvas* mask, int x, int y, uint color, uint alpha = 255)
    {
        Rect box = new Rect(x, y, mask->Width, mask->Height).Intersect(c->Clip);
        for (int py = box.Y; py < box.Bottom; py++) {
            uint* s = mask->Row(py - y) - x;
            uint* d = c->Row(py);
            for (int px = box.X; px < box.Right; px++) {
                uint a = s[px] & 255;
                if (a != 0)
                    d[px] = Color.Blend(d[px], color, a * alpha / 255);
            }
        }
    }
}
