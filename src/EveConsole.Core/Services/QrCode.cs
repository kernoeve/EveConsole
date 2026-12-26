using System.Text;

namespace EveConsole.Services;

/// <summary>
/// A QR code for a short text such as a link: bytes, error correction level M (a seventh of it may be unreadable), versions 1 to 10,
/// which hold up to 213 bytes. After ISO/IEC 18004.
/// </summary>
public static class QrCode
{
    /// <summary>For each version: check words to a block, blocks and data words of the shorter kind, blocks of the kind one word longer.</summary>
    private static readonly (int Check, int Short, int Words, int Long)[] Blocks =
    [
        (10, 1, 16, 0), (16, 1, 28, 0), (26, 1, 44, 0), (18, 2, 32, 0), (24, 2, 43, 0),
        (16, 4, 27, 0), (18, 4, 31, 0), (22, 2, 38, 2), (22, 3, 36, 2), (26, 4, 43, 1),
    ];

    private static readonly int[][] Alignment = [[], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50]];

    private static readonly Func<int, int, bool>[] Masks =
    [
        (r, c) => (r + c) % 2 == 0,
        (r, _) => r % 2 == 0,
        (_, c) => c % 3 == 0,
        (r, c) => (r + c) % 3 == 0,
        (r, c) => (r / 2 + c / 3) % 2 == 0,
        (r, c) => r * c % 2 + r * c % 3 == 0,
        (r, c) => (r * c % 2 + r * c % 3) % 2 == 0,
        (r, c) => ((r + c) % 2 + r * c % 3) % 2 == 0,
    ];

    /// <summary>The dark squares, by row and column, without the blank edge a reader needs around them. Null when the text is too long.</summary>
    public static bool[,]? Encode(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var version = 1; version <= Blocks.Length; version++)
        {
            if (Data(bytes, version) is not { } data) continue;
            var words = Interleave(data, version);
            bool[,]? best = null;
            var least = int.MaxValue;
            for (var mask = 0; mask < Masks.Length; mask++)
            {
                var tried = Draw(words, version, mask);
                if (Penalty(tried) is var penalty && penalty >= least) continue;
                (best, least) = (tried, penalty);
            }
            return best;
        }
        return null;
    }

    private static int DataWords(int version)
    {
        var b = Blocks[version - 1];
        return b.Short * b.Words + b.Long * (b.Words + 1);
    }

    /// <summary>The kind and length of the text, the text, and filling up to what the version holds. Null when it doesn't fit.</summary>
    private static byte[]? Data(byte[] bytes, int version)
    {
        var room       = DataWords(version) * 8;
        var lengthBits = version < 10 ? 8 : 16;
        if (4 + lengthBits + bytes.Length * 8 > room) return null;

        var bits = new List<bool>(room);
        void Add(int value, int count) { for (var i = count - 1; i >= 0; i--) bits.Add((value >> i & 1) == 1); }
        Add(0b0100, 4);
        Add(bytes.Length, lengthBits);
        foreach (var b in bytes) Add(b, 8);
        Add(0, Math.Min(4, room - bits.Count));
        while (bits.Count % 8 != 0) bits.Add(false);
        for (var i = 0; bits.Count < room; i++) Add(i % 2 == 0 ? 0xEC : 0x11, 8);

        var words = new byte[room / 8];
        for (var i = 0; i < bits.Count; i++)
            if (bits[i]) words[i / 8] |= (byte)(0x80 >> i % 8);
        return words;
    }

    /// <summary>The blocks' data words one from each in turn, then their check words the same way.</summary>
    private static List<byte> Interleave(byte[] data, int version)
    {
        var b      = Blocks[version - 1];
        var blocks = new List<byte[]>();
        for (int i = 0, at = 0; i < b.Short + b.Long; i++)
        {
            var size = b.Words + (i < b.Short ? 0 : 1);
            blocks.Add(data[at..(at + size)]);
            at += size;
        }
        var checks = blocks.ConvertAll(x => CheckWords(x, b.Check));
        var result = new List<byte>();
        for (var i = 0; i <= b.Words; i++) result.AddRange(blocks.Where(x => i < x.Length).Select(x => x[i]));
        for (var i = 0; i < b.Check; i++)  result.AddRange(checks.Select(x => x[i]));
        return result;
    }

    /// <summary>Reed-Solomon: what is left of the data over the generator of <paramref name="count"/> roots.</summary>
    internal static byte[] CheckWords(byte[] data, int count)
    {
        // The generator without its leading 1, highest power first.
        var generator = new byte[count];
        generator[^1] = 1;
        byte root = 1;
        for (var i = 0; i < count; i++)
        {
            for (var j = 0; j < count; j++)
                generator[j] = (byte)(Times(generator[j], root) ^ (j + 1 < count ? generator[j + 1] : 0));
            root = Times(root, 2);
        }

        var rest = new byte[count];
        foreach (var word in data)
        {
            var factor = (byte)(word ^ rest[0]);
            Array.Copy(rest, 1, rest, 0, count - 1);
            rest[^1] = 0;
            for (var i = 0; i < count; i++) rest[i] ^= Times(generator[i], factor);
        }
        return rest;
    }

    /// <summary>In the field of 256 made by x^8 + x^4 + x^3 + x^2 + 1.</summary>
    private static byte Times(int a, int b)
    {
        var product = 0;
        for (; b > 0; b >>= 1)
        {
            if ((b & 1) == 1) product ^= a;
            a = a << 1 ^ (a >= 0x80 ? 0x11D : 0);
        }
        return (byte)product;
    }

    private static bool[,] Draw(List<byte> words, int version, int mask)
    {
        var size  = 17 + 4 * version;
        var dark  = new bool[size, size];
        var taken = new bool[size, size];
        void Set(int r, int c, bool on)
        {
            if (r < 0 || c < 0 || r >= size || c >= size) return;
            dark[r, c]  = on;
            taken[r, c] = true;
        }

        for (var i = 0; i < size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        // The three corners' squares, with the light line around each.
        foreach (var (row, column) in new[] { (3, 3), (3, size - 4), (size - 4, 3) })
            for (var r = -4; r <= 4; r++)
                for (var c = -4; c <= 4; c++)
                    Set(row + r, column + c, Math.Max(Math.Abs(r), Math.Abs(c)) is not (2 or 4));
        var middles = Alignment[version - 1];
        foreach (var row in middles)
            foreach (var column in middles)
            {
                if ((row == 6 && column == 6) || (row == 6 && column == middles[^1]) || (row == middles[^1] && column == 6)) continue;
                for (var r = -2; r <= 2; r++)
                    for (var c = -2; c <= 2; c++)
                        Set(row + r, column + c, Math.Max(Math.Abs(r), Math.Abs(c)) != 1);
            }

        // Level M is 00, so the first five bits are the mask alone.
        var format = (mask << 10 | Remainder(mask << 10, 0x537)) ^ 0x5412;
        for (var i = 0; i < 15; i++)
        {
            var on = (format >> i & 1) == 1;
            Set(i < 6 ? i : i < 8 ? i + 1 : size - 15 + i, 8, on);
            Set(8, i < 8 ? size - 1 - i : i == 8 ? 7 : 14 - i, on);
        }
        Set(size - 8, 8, true);
        if (version >= 7)
        {
            var number = version << 12 | Remainder(version << 12, 0x1F25);
            for (var i = 0; i < 18; i++)
            {
                var on = (number >> i & 1) == 1;
                Set(size - 11 + i % 3, i / 3, on);
                Set(i / 3, size - 11 + i % 3, on);
            }
        }

        // Up and down two columns at a time from the right, past the timing column.
        var bit = 0;
        var up  = true;
        for (var right = size - 1; right > 0; right -= 2, up = !up)
        {
            if (right == 6) right = 5;
            for (var i = 0; i < size; i++)
                for (var c = right; c > right - 2; c--)
                {
                    var r = up ? size - 1 - i : i;
                    if (taken[r, c]) continue;
                    var on = bit < words.Count * 8 && (words[bit / 8] >> 7 - bit % 8 & 1) == 1;
                    bit++;
                    dark[r, c] = on ^ Masks[mask](r, c);
                }
        }
        return dark;
    }

    private static int Remainder(int value, int divisor)
    {
        var top = int.Log2(divisor);
        while (value != 0 && int.Log2(value) >= top) value ^= divisor << int.Log2(value) - top;
        return value;
    }

    /// <summary>How hard a pattern is to read: long runs, blocks of one colour, what looks like a corner's square, too dark or too light.</summary>
    private static int Penalty(bool[,] dark)
    {
        var size  = dark.GetLength(0);
        var total = 0;
        var count = 0;
        for (var turned = 0; turned < 2; turned++)
            for (var a = 0; a < size; a++)
            {
                bool At(int b) => turned == 0 ? dark[a, b] : dark[b, a];
                for (int b = 0, run = 0; b < size; b++)
                {
                    run = b > 0 && At(b) == At(b - 1) ? run + 1 : 1;
                    if (run == 5) total += 3; else if (run > 5) total++;
                    if (turned == 0 && At(b)) count++;
                }
                for (var b = 0; b + 11 <= size; b++)
                {
                    var seen = 0;
                    for (var i = 0; i < 11; i++) seen = seen << 1 | (At(b + i) ? 1 : 0);
                    if (seen is 0b10111010000 or 0b00001011101) total += 40;
                }
            }
        for (var r = 1; r < size; r++)
            for (var c = 1; c < size; c++)
                if (dark[r, c] == dark[r - 1, c] && dark[r, c] == dark[r, c - 1] && dark[r, c] == dark[r - 1, c - 1]) total += 3;
        return total + Math.Abs(count * 100 / (size * size) - 50) / 5 * 10;
    }
}
