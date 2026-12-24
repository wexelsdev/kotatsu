// The lock screen's password: /mnt/kotatsu.lock holds a random salt and a slow SHA-256 of the salt and the password,
// both in hex. No file, no password.
using Nekotia;
using Nekotia.Gui;
using Nekotia.User;

namespace Kotatsu;

public static unsafe class Secret
{
    const string Path = "/mnt/kotatsu.lock";
    const int SaltBytes = 16, HashBytes = 32, Rounds = 20000;

    public static bool Exists;       // there is a password (or a file that cannot be read as one: nothing opens it)
    static byte* _salt;
    static byte* _hash;
    static uint* _k;

    /// Reads the file again.
    public static void Load()
    {
        if (_salt == null) {
            _salt = Memory.NewArray<byte>(SaltBytes);
            _hash = Memory.NewArray<byte>(HashBytes);
        }
        byte* text = Config.ReadText(Path);
        Exists = text != null;
        if (text != null && !(FromHex(text, _salt, SaltBytes) && FromHex(text + SaltBytes * 2 + 1, _hash, HashBytes)))
            Memory.Set(_hash, 0, HashBytes);
        Memory.Free(text);
    }

    public static bool Check(byte* password, int length)
    {
        byte* made = stackalloc byte[HashBytes];
        Slow(_salt, password, length, made);
        int differs = 0;
        for (int i = 0; i < HashBytes; i++)
            differs |= made[i] ^ _hash[i];
        return differs == 0;
    }

    /// Saves a new password; an empty one removes the file. 0 or an error.
    public static long Change(byte* password, int length)
    {
        long r = 0;
        if (length == 0) {
            r = File.Delete(Path);
            Load();
            return r;
        }
        byte* salt = stackalloc byte[SaltBytes];
        byte* hash = stackalloc byte[HashBytes];
        Salt(salt);
        Slow(salt, password, length, hash);
        const int Length = SaltBytes * 2 + 1 + HashBytes * 2 + 1;
        byte* text = stackalloc byte[Length];
        ToHex(salt, SaltBytes, text);
        text[SaltBytes * 2] = (byte)':';
        ToHex(hash, HashBytes, text + SaltBytes * 2 + 1);
        text[Length - 1] = (byte)'\n';
        long fd = File.Open(Path, File.Write | File.Create | File.Truncate);
        if (fd < 0)
            return fd;
        r = File.WriteBytes((int)fd, text, Length);
        File.Close((int)fd);
        Load();
        return r == Length ? 0 : r < 0 ? r : Process.ErrNoMemory;
    }

    /// A salt has to be different every time, not secret. /dev/urandom comes with the first Linux program; without it
    /// the moments at which this runs, to the cycle, will do.
    static void Salt(byte* salt)
    {
        long random = File.Open("/dev/urandom", File.Read);
        if (random >= 0) {
            long n = File.ReadBytes((int)random, salt, SaltBytes);
            File.Close((int)random);
            if (n == SaltBytes)
                return;
        }
        ulong* seen = stackalloc ulong[32];
        byte* hash = stackalloc byte[HashBytes];
        seen[0] = (ulong)Clock.Now();
        seen[1] = Time.UptimeMs();
        for (int i = 2; i < 32; i++) {
            seen[i] = Time.Cycles();
            Process.Yield();
        }
        Sha256((byte*)seen, 32 * 8, hash);
        Memory.Copy(salt, hash, SaltBytes);
    }

    static void ToHex(byte* from, int count, byte* to)
    {
        for (int i = 0; i < count; i++) {
            to[i * 2] = (byte)"0123456789abcdef"[from[i] >> 4];
            to[i * 2 + 1] = (byte)"0123456789abcdef"[from[i] & 15];
        }
    }

    static int Digit(byte c) => c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : -1;

    static bool FromHex(byte* from, byte* to, int count)
    {
        for (int i = 0; i < count; i++) {
            int high = Digit(from[i * 2]);
            int low = high < 0 ? -1 : Digit(from[i * 2 + 1]);
            if (low < 0)
                return false;
            to[i] = (byte)(high << 4 | low);
        }
        return true;
    }

    /// h = SHA(salt + password), then h = SHA(h + salt + password) again and again: guessing takes as long.
    static void Slow(byte* salt, byte* password, int length, byte* hash)
    {
        byte* text = stackalloc byte[HashBytes + SaltBytes + 128];
        if (length > 128)
            length = 128;
        Memory.Copy(text + HashBytes, salt, SaltBytes);
        Memory.Copy(text + HashBytes + SaltBytes, password, (ulong)length);
        Sha256(text + HashBytes, SaltBytes + length, hash);
        for (int i = 0; i < Rounds; i++) {
            Memory.Copy(text, hash, HashBytes);
            Sha256(text, HashBytes + SaltBytes + length, hash);
        }
    }

    // ---------------------------------------------------------------- SHA-256 (FIPS 180-4)

    const string Constants =
        "428a2f9871374491b5c0fbcfe9b5dba53956c25b59f111f1923f82a4ab1c5ed5d807aa9812835b01243185be550c7dc372be5d7480deb1fe9bdc06a7c19bf174e49b69c1efbe47860fc19dc6240ca1cc2de92c6f4a7484aa5cb0a9dc76f988da983e5152a831c66db00327c8bf597fc7c6e00bf3d5a7914706ca63511429296727b70a852e1b21384d2c6dfc53380d13650a7354766a0abb81c2c92e92722c85a2bfe8a1a81a664bc24b8b70c76c51a3d192e819d6990624f40e3585106aa07019a4c1161e376c082748774c34b0bcb5391c0cb34ed8aa4a5b9cca4f682e6ff3748f82ee78a5636f84c878148cc7020890befffaa4506cebbef9a3f7c67178f2";

    static uint Turn(uint v, int n) => (v >> n) | (v << (32 - n));

    static uint Big(byte* p) => ((uint)p[0] << 24) | ((uint)p[1] << 16) | ((uint)p[2] << 8) | p[3];

    static void Block(uint* h, byte* data, uint* w)
    {
        for (int i = 0; i < 16; i++)
            w[i] = Big(data + i * 4);
        for (int i = 16; i < 64; i++) {
            uint s0 = Turn(w[i - 15], 7) ^ Turn(w[i - 15], 18) ^ (w[i - 15] >> 3);
            uint s1 = Turn(w[i - 2], 17) ^ Turn(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        uint a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], last = h[7];
        for (int i = 0; i < 64; i++) {
            uint t1 = last + (Turn(e, 6) ^ Turn(e, 11) ^ Turn(e, 25)) + ((e & f) ^ (~e & g)) + _k[i] + w[i];
            uint t2 = (Turn(a, 2) ^ Turn(a, 13) ^ Turn(a, 22)) + ((a & b) ^ (a & c) ^ (b & c));
            last = g;
            g = f;
            f = e;
            e = d + t1;
            d = c;
            c = b;
            b = a;
            a = t1 + t2;
        }
        h[0] += a;
        h[1] += b;
        h[2] += c;
        h[3] += d;
        h[4] += e;
        h[5] += f;
        h[6] += g;
        h[7] += last;
    }

    static void Sha256(byte* data, int length, byte* hash)
    {
        if (_k == null) {
            _k = Memory.NewArray<uint>(64);
            for (int i = 0; i < 64; i++) {
                for (int n = 0; n < 8; n++)
                    _k[i] = _k[i] << 4 | (uint)Digit((byte)Constants[i * 8 + n]);
            }
        }
        uint* h = stackalloc uint[8];
        uint* w = stackalloc uint[64];
        h[0] = 0x6a09e667;
        h[1] = 0xbb67ae85;
        h[2] = 0x3c6ef372;
        h[3] = 0xa54ff53a;
        h[4] = 0x510e527f;
        h[5] = 0x9b05688c;
        h[6] = 0x1f83d9ab;
        h[7] = 0x5be0cd19;
        int at = 0;
        for (; at + 64 <= length; at += 64)
            Block(h, data + at, w);
        byte* tail = stackalloc byte[128];     // zeroed
        int rest = length - at, blocks = rest < 56 ? 1 : 2;
        Memory.Copy(tail, data + at, (ulong)rest);
        tail[rest] = 0x80;
        uint bits = (uint)length * 8;
        for (int i = 0; i < 4; i++)
            tail[blocks * 64 - 1 - i] = (byte)(bits >> (i * 8));
        for (int i = 0; i < blocks; i++)
            Block(h, tail + i * 64, w);
        for (int i = 0; i < 32; i++)
            hash[i] = (byte)(h[i / 4] >> (24 - i % 4 * 8));
    }
}
