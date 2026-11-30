namespace Accountix.Fbr.Services;

/// <summary>
/// A QR code of the one size FBR specifies: version 2 (25×25 modules), error correction M, alphanumeric mode.
/// Holds up to 38 of 0–9 A–Z space $%*+-./: — an FBR invoice number has 22 or 28.
/// </summary>
public static class FbrQr
{
    public const int Size = 25;
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
    private const int DataCodewords = 28, EccCodewords = 16;

    /// <summary>[row, column], true = dark; null when the text does not fit.</summary>
    public static bool[,]? Encode(string text)
    {
        text = text.ToUpperInvariant();
        if (text.Length is 0 or > 38 || text.Any(c => !Alphabet.Contains(c))) return null;
        var data = Data(text);
        byte[] all = [.. data, .. Ecc(data)];
        bool[,]? best = null;
        int lowest = int.MaxValue;
        for (int mask = 0; mask < 8; mask++)
        {
            var m = Draw(all, mask);
            int p = Penalty(m);
            if (p < lowest) (best, lowest) = (m, p);
        }
        return best;
    }

    private static byte[] Data(string text)
    {
        var bits = new List<bool>();
        void Put(int value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add((value >> i & 1) == 1); }
        Put(0b0010, 4);
        Put(text.Length, 9);
        for (int i = 0; i + 1 < text.Length; i += 2)
            Put(Alphabet.IndexOf(text[i]) * 45 + Alphabet.IndexOf(text[i + 1]), 11);
        if (text.Length % 2 == 1) Put(Alphabet.IndexOf(text[^1]), 6);
        int capacity = DataCodewords * 8;
        Put(0, Math.Min(4, capacity - bits.Count));
        while (bits.Count % 8 != 0) bits.Add(false);
        for (bool first = true; bits.Count < capacity; first = !first) Put(first ? 0xEC : 0x11, 8);
        var bytes = new byte[DataCodewords];
        for (int i = 0; i < bits.Count; i++)
            if (bits[i]) bytes[i / 8] |= (byte)(0x80 >> i % 8);
        return bytes;
    }

    private static byte Mul(byte a, byte b)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = z << 1 ^ (z >> 7) * 0x11D;
            z ^= (b >> i & 1) * a;
        }
        return (byte)z;
    }

    /// <summary>Reed–Solomon remainder over GF(256), generator roots 2^0 … 2^15.</summary>
    private static byte[] Ecc(byte[] data)
    {
        var gen = new byte[EccCodewords];
        gen[^1] = 1;
        byte root = 1;
        for (int i = 0; i < EccCodewords; i++)
        {
            for (int j = 0; j < EccCodewords; j++)
            {
                gen[j] = Mul(gen[j], root);
                if (j + 1 < EccCodewords) gen[j] ^= gen[j + 1];
            }
            root = Mul(root, 2);
        }
        var rem = new byte[EccCodewords];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, EccCodewords - 1);
            rem[^1] = 0;
            for (int i = 0; i < EccCodewords; i++) rem[i] ^= Mul(gen[i], factor);
        }
        return rem;
    }

    private static bool[,] Draw(byte[] codewords, int mask)
    {
        var m = new bool[Size, Size];
        var fixedAt = new bool[Size, Size];
        void Set(int r, int c, bool dark) { m[r, c] = dark; fixedAt[r, c] = true; }
        for (int i = 0; i < Size; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
        foreach (var (r0, c0) in new[] { (3, 3), (3, Size - 4), (Size - 4, 3) })
            for (int dr = -4; dr <= 4; dr++)
                for (int dc = -4; dc <= 4; dc++)
                    if (r0 + dr is >= 0 and < Size && c0 + dc is >= 0 and < Size)
                        Set(r0 + dr, c0 + dc, Math.Max(Math.Abs(dr), Math.Abs(dc)) is not (2 or 4));
        for (int dr = -2; dr <= 2; dr++)
            for (int dc = -2; dc <= 2; dc++)
                Set(18 + dr, 18 + dc, Math.Max(Math.Abs(dr), Math.Abs(dc)) != 1);

        // Format: error correction M (00) and the mask, BCH protected.
        int rem = mask;
        for (int i = 0; i < 10; i++) rem = rem << 1 ^ (rem >> 9) * 0x537;
        int format = (mask << 10 | rem) ^ 0x5412;
        bool Bit(int i) => (format >> i & 1) == 1;
        for (int i = 0; i <= 5; i++) Set(i, 8, Bit(i));
        Set(7, 8, Bit(6)); Set(8, 8, Bit(7)); Set(8, 7, Bit(8));
        for (int i = 9; i < 15; i++) Set(8, 14 - i, Bit(i));
        for (int i = 0; i < 8; i++) Set(8, Size - 1 - i, Bit(i));
        for (int i = 8; i < 15; i++) Set(Size - 15 + i, 8, Bit(i));
        Set(Size - 8, 8, true);

        int at = 0;
        for (int right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int v = 0; v < Size; v++)
                for (int j = 0; j < 2; j++)
                {
                    int c = right - j, r = (right + 1 & 2) == 0 ? Size - 1 - v : v;
                    if (fixedAt[r, c]) continue;
                    bool dark = at < codewords.Length * 8 && (codewords[at / 8] >> 7 - at % 8 & 1) == 1;
                    at++;
                    bool flip = mask switch
                    {
                        0 => (r + c) % 2 == 0, 1 => r % 2 == 0, 2 => c % 3 == 0, 3 => (r + c) % 3 == 0, 4 => (r / 2 + c / 3) % 2 == 0,
                        5 => r * c % 2 + r * c % 3 == 0, 6 => (r * c % 2 + r * c % 3) % 2 == 0, _ => ((r + c) % 2 + r * c % 3) % 2 == 0,
                    };
                    m[r, c] = dark ^ flip;
                }
        }
        return m;
    }

    /// <summary>The standard's four penalty rules; only the choice of mask depends on them.</summary>
    private static int Penalty(bool[,] m)
    {
        int p = 0, darks = 0;
        for (int swap = 0; swap < 2; swap++)
            for (int a = 0; a < Size; a++)
            {
                bool At(int b) => swap == 0 ? m[a, b] : m[b, a];
                for (int b = 0, run = 0; b < Size; b++)
                {
                    run = b > 0 && At(b) == At(b - 1) ? run + 1 : 1;
                    if (run == 5) p += 3;
                    else if (run > 5) p++;
                }
                for (int b = 0; b + 11 <= Size; b++)
                {
                    string s = new(Enumerable.Range(b, 11).Select(i => At(i) ? '1' : '0').ToArray());
                    if (s is "10111010000" or "00001011101") p += 40;
                }
            }
        for (int r = 0; r < Size; r++)
            for (int c = 0; c < Size; c++)
            {
                if (m[r, c]) darks++;
                if (r + 1 < Size && c + 1 < Size && m[r, c] == m[r + 1, c] && m[r, c] == m[r, c + 1] && m[r, c] == m[r + 1, c + 1]) p += 3;
            }
        return p + Math.Abs(darks * 20 - Size * Size * 10) / (Size * Size) * 10;
    }
}
