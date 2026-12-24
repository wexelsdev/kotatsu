// Reading pictures: PNG (every colour type and depth, but not interlaced) and BMP (24 and 32 bits). Files come from
// anywhere: every size and offset in them is checked before it is used.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

/// A Huffman code of DEFLATE.
public unsafe struct Huffman
{
    public const int FastBits = 10;
    public fixed ushort Fast[1 << FastBits];   // the next bits → symbol × 16 + length, 0: a longer code
    public fixed ushort Count[16];             // codes of each length
    public fixed ushort Symbols[288];          // in the order of their codes
}

public static unsafe class Picture
{
    const long MaxFile = 48 << 20, MaxPixels = 16 << 20;
    const uint Ground = 0x15131E;              // under what is transparent

    public static string Error = "";           // why Load failed

    static bool Fail(string why)
    {
        Error = why;
        return false;
    }

    /// By the name: something Load may be able to read.
    public static bool Known(byte* path)
    {
        long n = (long)Str.Length(path);
        return n > 4 && (Ends(path + n - 4, ".png") || Ends(path + n - 4, ".bmp"));
    }

    static bool Ends(byte* tail, string what)
    {
        for (int i = 0; i < 4; i++) {
            if (Look.Lower(tail[i]) != Str.Bytes(what)[i])
                return false;
        }
        return true;
    }

    /// The picture in `path`; free it with Canvas.Free.
    public static bool Load(byte* path, Canvas* picture)
    {
        long fd = File.Open(path, File.Read);
        if (fd < 0)
            return Fail(Process.ErrorText(fd));
        FileStat st = default;
        File.Stat((int)fd, out st);
        long size = (long)st.Size;
        if (size < 54 || size > MaxFile) {
            File.Close((int)fd);
            return Fail(size < 54 ? "not a picture" : "the file is too big");
        }
        byte* data = (byte*)Memory.Alloc((ulong)size);
        long got = 0, n = 0;
        while (data != null && got < size && (n = File.ReadBytes((int)fd, data + got, (ulong)(size - got))) > 0)
            got += n;
        File.Close((int)fd);
        bool ok;
        if (data == null)
            ok = Fail("not enough memory");
        else if (got != size)
            ok = Fail("the file cannot be read");
        else if (data[0] == 0x89 && data[1] == 'P' && data[2] == 'N' && data[3] == 'G')
            ok = Png(data, size, picture);
        else if (data[0] == 'B' && data[1] == 'M')
            ok = Bmp(data, size, picture);
        else
            ok = Fail("neither PNG nor BMP");
        Memory.Free(data);
        return ok;
    }

    // ---------------------------------------------------------------- BMP

    static uint Little(byte* p) => p[0] | ((uint)p[1] << 8) | ((uint)p[2] << 16) | ((uint)p[3] << 24);

    static bool Bmp(byte* d, long size, Canvas* picture)
    {
        long at = Little(d + 10), w = (int)Little(d + 18), h = (int)Little(d + 22);
        int bits = d[28] | (d[29] << 8);
        uint packing = Little(d + 30);
        bool down = h < 0;                     // rows from the top
        if (down)
            h = -h;
        if (w < 1 || h < 1 || w > 16384 || h > 16384 || w * h > MaxPixels)
            return Fail("the picture's size is not possible");
        if ((bits != 24 && bits != 32) || (packing != 0 && !(packing == 3 && bits == 32)))
            return Fail("only 24 and 32 bit BMP");
        long stride = (w * bits / 8 + 3) & ~3L;
        if (at < 54 || at + stride * h > size)
            return Fail("the file is cut short");
        *picture = Canvas.Create((int)w, (int)h);
        if (picture->Pixels == null)
            return Fail("not enough memory");
        int step = bits / 8;
        for (int y = 0; y < (int)h; y++) {
            byte* s = d + at + stride * (down ? y : h - 1 - y);
            uint* row = picture->Row(y);
            for (int x = 0; x < (int)w; x++, s += step)
                row[x] = Color.Rgb(s[2], s[1], s[0]);
        }
        return true;
    }

    // ---------------------------------------------------------------- PNG

    static uint Big(byte* p) => ((uint)p[0] << 24) | ((uint)p[1] << 16) | ((uint)p[2] << 8) | p[3];

    static bool Png(byte* d, long size, Canvas* picture)
    {
        if (Big(d + 8) != 13 || Big(d + 12) != 0x49484452)            // IHDR
            return Fail("a broken PNG");
        long w = Big(d + 16), h = Big(d + 20);
        int depth = d[24], type = d[25];
        if (w < 1 || h < 1 || w > 16384 || h > 16384 || w * h > MaxPixels)
            return Fail("the picture's size is not possible");
        int channels = type switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        bool narrow = depth == 1 || depth == 2 || depth == 4;
        if (channels == 0 || !(depth == 8 || narrow && (type == 0 || type == 3) || depth == 16 && type != 3))
            return Fail("a broken PNG");
        if (d[28] != 0)
            return Fail("interlaced PNG is not supported");

        // The compressed parts are moved together to the front of the file's own memory.
        uint* palette = stackalloc uint[256];
        long at = 33, packed = 0;
        while (at + 12 <= size) {
            long length = Big(d + at);
            uint kind = Big(d + at + 4);
            byte* body = d + at + 8;
            if (length > size - at - 12)
                return Fail("the file is cut short");
            if (kind == 0x504C5445) {                                  // PLTE
                for (int i = 0; i < 256 && i * 3 + 2 < length; i++)
                    palette[i] = Color.Rgb(body[i * 3], body[i * 3 + 1], body[i * 3 + 2]);
            } else if (kind == 0x49444154) {                           // IDAT
                Memory.Move(d + packed, body, (ulong)length);
                packed += length;
            } else if (kind == 0x49454E44) {                           // IEND
                break;
            }
            at += 12 + length;
        }
        long stride = (w * channels * depth + 7) / 8;
        long rawSize = (stride + 1) * h;
        byte* raw = (byte*)Memory.Alloc((ulong)rawSize);
        if (raw == null)
            return Fail("not enough memory");
        bool ok = packed > 6 && Inflate(d + 2, packed - 2, raw, rawSize);   // after the two bytes of zlib's header
        if (!ok) {
            Fail("the picture's data is damaged");
        } else if (!Unfilter(raw, stride, h, channels * depth < 8 ? 1 : channels * depth / 8)) {
            ok = Fail("the picture's data is damaged");
        } else {
            *picture = Canvas.Create((int)w, (int)h);
            ok = picture->Pixels != null || Fail("not enough memory");
        }
        for (int y = 0; ok && y < (int)h; y++)
            Row(raw + (stride + 1) * y + 1, picture->Row(y), (int)w, type, depth, channels, palette);
        Memory.Free(raw);
        return ok;
    }

    static int Distance(int a, int b) => a > b ? a - b : b - a;

    static bool Unfilter(byte* raw, long stride, long height, int pixel)
    {
        for (long y = 0; y < height; y++) {
            byte* row = raw + (stride + 1) * y + 1;
            byte* up = y > 0 ? row - stride - 1 : null;
            int filter = row[-1];
            if (filter > 4)
                return false;
            for (long x = 0; filter != 0 && x < stride; x++) {
                int a = x >= pixel ? row[x - pixel] : 0, b = up != null ? up[x] : 0;
                int add = a;
                if (filter == 2) {
                    add = b;
                } else if (filter == 3) {
                    add = (a + b) / 2;
                } else if (filter == 4) {
                    int c = up != null && x >= pixel ? up[x - pixel] : 0;
                    int pa = Distance(b, c), pb = Distance(a, c), pc = Distance(a + b, 2 * c);
                    add = pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
                }
                row[x] = (byte)(row[x] + add);
            }
        }
        return true;
    }

    static void Row(byte* s, uint* output, int width, int type, int depth, int channels, uint* palette)
    {
        int wide = depth == 16 ? 2 : 1;        // of 16 bits the upper 8 will do
        for (int x = 0; x < width; x++) {
            if (depth < 8) {
                int bit = x * depth, max = (1 << depth) - 1;
                int v = (s[bit >> 3] >> (8 - depth - (bit & 7))) & max;
                output[x] = type == 3 ? palette[v] : Color.Rgb(v * 255 / max, v * 255 / max, v * 255 / max);
                continue;
            }
            byte* p = s + (long)x * channels * wide;
            if (type == 3) {
                output[x] = palette[p[0]];
                continue;
            }
            bool gray = channels <= 2;
            uint color = gray ? Color.Rgb(p[0], p[0], p[0]) : Color.Rgb(p[0], p[wide], p[2 * wide]);
            output[x] = channels == 2 || channels == 4 ? Color.Blend(Ground, color, p[(channels - 1) * wide]) : color;
        }
    }

    // ---------------------------------------------------------------- DEFLATE (RFC 1951)

    static byte* _in;
    static byte* _end;
    static ulong _bits;
    static int _have;                          // bits in _bits
    static int _beyond;                        // bytes made up after the end of the input

    static void Refill()
    {
        while (_have <= 48) {
            if (_in < _end)
                _bits |= (ulong)*_in++ << _have;
            else
                _beyond++;
            _have += 8;
        }
    }

    static int Take(int count)
    {
        Refill();
        int v = (int)(_bits & ((1ul << count) - 1));
        _bits >>= count;
        _have -= count;
        return v;
    }

    /// More was read than there is.
    static bool Exhausted => _beyond * 8 > _have;

    static bool Build(Huffman* h, byte* lengths, int count)
    {
        *h = default;
        for (int i = 0; i < count; i++)
            h->Count[lengths[i]]++;
        h->Count[0] = 0;
        int left = 1;
        ushort* next = stackalloc ushort[16];  // first code of each length, then the next one
        ushort* first = stackalloc ushort[16]; // place in Symbols
        int code = 0;
        for (int n = 1; n < 16; n++) {
            left = left * 2 - h->Count[n];
            if (left < 0)
                return false;                  // more codes than there can be
            code = (code + h->Count[n - 1]) << 1;
            next[n] = (ushort)code;
            first[n] = (ushort)(first[n - 1] + h->Count[n - 1]);
        }
        for (int i = 0; i < count; i++) {
            int n = lengths[i];
            if (n == 0)
                continue;
            h->Symbols[first[n]++] = (ushort)i;
            int c = next[n]++;
            if (n > Huffman.FastBits)
                continue;
            int turned = 0;                    // codes come with their first bit lowest
            for (int k = 0; k < n; k++)
                turned |= ((c >> k) & 1) << (n - 1 - k);
            for (int v = turned; v < 1 << Huffman.FastBits; v += 1 << n)
                h->Fast[v] = (ushort)(i << 4 | n);
        }
        return true;
    }

    static int Symbol(Huffman* h)
    {
        Refill();
        int quick = h->Fast[(int)(_bits & ((1 << Huffman.FastBits) - 1))];
        if (quick != 0) {
            _bits >>= quick & 15;
            _have -= quick & 15;
            return quick >> 4;
        }
        int code = 0, first = 0, index = 0;
        for (int n = 1; n < 16; n++) {
            code |= (int)((_bits >> (n - 1)) & 1);
            int count = h->Count[n];
            if (code - count < first) {
                _bits >>= n;
                _have -= n;
                return h->Symbols[index + code - first];
            }
            index += count;
            first = (first + count) << 1;
            code <<= 1;
        }
        return -1;
    }

    /// Fills `output` completely, or fails.
    static bool Inflate(byte* input, long length, byte* output, long size)
    {
        _in = input;
        _end = input + length;
        _bits = 0;
        _have = _beyond = 0;
        Huffman* literals = Memory.New<Huffman>();
        Huffman* distances = Memory.New<Huffman>();
        long at = 0;
        bool last = false, ok = literals != null && distances != null;
        while (ok && !last && at < size) {
            last = Take(1) != 0;
            int kind = Take(2);
            if (kind == 0)
                ok = Stored(output, size, ref at);
            else if (kind == 3)
                ok = false;
            else
                ok = (kind == 1 ? Fixed(literals, distances) : Dynamic(literals, distances)) && Codes(literals, distances, output, size, ref at);
        }
        Memory.Free(literals);
        Memory.Free(distances);
        return ok && at == size;
    }

    static bool Stored(byte* output, long size, ref long at)
    {
        Take(_have & 7);
        int count = Take(16), check = Take(16);
        if ((count ^ check) != 0xFFFF || Exhausted)
            return false;
        for (; count > 0 && at < size; count--)
            output[at++] = (byte)Take(8);
        return !Exhausted;
    }

    static bool Fixed(Huffman* literals, Huffman* distances)
    {
        byte* lengths = stackalloc byte[288];
        for (int i = 0; i < 288; i++)
            lengths[i] = i < 144 ? (byte)8 : i < 256 ? (byte)9 : i < 280 ? (byte)7 : (byte)8;
        bool ok = Build(literals, lengths, 288);
        for (int i = 0; i < 30; i++)
            lengths[i] = 5;
        return ok && Build(distances, lengths, 30);
    }

    const string LengthOrder = "\x10\x11\x12\x00\x08\x07\x09\x06\x0A\x05\x0B\x04\x0C\x03\x0D\x02\x0E\x01\x0F";

    static bool Dynamic(Huffman* literals, Huffman* distances)
    {
        int count = Take(5) + 257, away = Take(5) + 1, codes = Take(4) + 4;
        if (count > 286 || away > 30)
            return false;
        byte* lengths = stackalloc byte[320];
        for (int i = 0; i < codes; i++)
            lengths[LengthOrder[i]] = (byte)Take(3);
        if (!Build(literals, lengths, 19))
            return false;
        int n = 0;
        while (n < count + away) {
            int symbol = Symbol(literals);
            if (symbol < 0 || Exhausted)
                return false;
            if (symbol < 16) {
                lengths[n++] = (byte)symbol;
                continue;
            }
            if (symbol == 16 && n == 0)
                return false;
            byte value = symbol == 16 ? lengths[n - 1] : (byte)0;
            int times = symbol == 16 ? 3 + Take(2) : symbol == 17 ? 3 + Take(3) : 11 + Take(7);
            if (n + times > count + away)
                return false;
            for (; times > 0; times--)
                lengths[n++] = value;
        }
        return Build(literals, lengths, count) && Build(distances, lengths + count, away);
    }

    static bool Codes(Huffman* literals, Huffman* distances, byte* output, long size, ref long at)
    {
        long to = at;
        bool ok = false;
        while (true) {
            int symbol = Symbol(literals);
            if (symbol < 0 || Exhausted)
                break;
            if (symbol < 256) {
                if (to >= size)
                    break;
                output[to++] = (byte)symbol;
                continue;
            }
            if (symbol == 256) {
                ok = true;
                break;
            }
            // lengths 3…258 in groups of four codes, distances 1…32768 in groups of two; each group has a bit more to add
            symbol -= 257;
            if (symbol > 28)
                break;
            int extra = symbol < 8 || symbol == 28 ? 0 : (symbol >> 2) - 1;
            int length = symbol == 28 ? 258 : symbol < 8 ? symbol + 3 : ((4 + (symbol & 3)) << extra) + 3;
            length += Take(extra);
            int code = Symbol(distances);
            if (code < 0 || code > 29)
                break;
            extra = code < 4 ? 0 : (code >> 1) - 1;
            int distance = (code < 4 ? code : (2 + (code & 1)) << extra) + 1 + Take(extra);
            if (distance > to || length > size - to)
                break;
            for (; length > 0; length--, to++)
                output[to] = output[to - distance];
        }
        at = to;
        return ok;
    }
}
