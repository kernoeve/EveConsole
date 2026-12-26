using System.Text;
using EveConsole.Services;
using Xunit;

namespace EveConsole.Tests.Services;

/// <summary>
/// A QR code read back as a phone reads it: by a reader of its own that shares nothing with what drew it. It takes the mask from
/// both copies of the format, walks the squares, takes the blocks apart and has every block's check words agree.
/// </summary>
public class QrCodeTests
{
    [Fact]
    public void CheckWordsOfTheKnownExample() =>
        Assert.Equal([196, 35, 39, 119, 235, 215, 231, 226, 93, 23],
            QrCode.CheckWords([32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17], 10));

    [Theory]
    [InlineData(1), InlineData(14), InlineData(15), InlineData(26), InlineData(42), InlineData(62), InlineData(84), InlineData(106)]
    [InlineData(122), InlineData(152), InlineData(180), InlineData(181), InlineData(213)]
    public void EveryLengthReadsBack(int length)
    {
        var text = string.Concat(Enumerable.Range(0, length).Select(i => (char)('!' + (i * 7 + length) % 90)));
        Assert.Equal(text, Read(QrCode.Encode(text)!));
    }

    [Fact]
    public void ALinkAndOtherLettersReadBack()
    {
        foreach (var text in new[] { "ntfy://ntfy.sh/abcdefghjkmnpqrstuvwxyz23456789ab", "ntfy://ntfy.example.com:8080/a-topic_1?secure=false", "Тема 主题" })
            Assert.Equal(text, Read(QrCode.Encode(text)!));
    }

    [Fact]
    public void TooLongIsNoCode() => Assert.Null(QrCode.Encode(new string('x', 214)));

    // The sizes and blocks of level M, from the standard's tables: all words, check words to a block, blocks.
    private static readonly (int Total, int Check, int Blocks)[] LevelM =
        [(26, 10, 1), (44, 16, 1), (70, 26, 1), (100, 18, 2), (134, 24, 2), (172, 16, 4), (196, 18, 4), (242, 22, 4), (292, 22, 5), (346, 26, 5)];
    private static readonly int[][] Middles = [[], [18], [22], [26], [30], [34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50]];

    private static string Read(bool[,] dark)
    {
        var n       = dark.GetLength(0);
        var version = (n - 17) / 4;
        Assert.Equal(n, dark.GetLength(1));

        // The format beside the upper left square, most important bit first, and its copy beside the other two.
        (int R, int C)[] first  = [(8, 0), (8, 1), (8, 2), (8, 3), (8, 4), (8, 5), (8, 7), (8, 8), (7, 8), (5, 8), (4, 8), (3, 8), (2, 8), (1, 8), (0, 8)];
        (int R, int C)[] second = [.. Enumerable.Range(1, 7).Select(i => (n - i, 8)), .. Enumerable.Range(0, 8).Select(i => (8, n - 8 + i))];
        string Bits(IEnumerable<(int R, int C)> at) => string.Concat(at.Select(p => dark[p.R, p.C] ? '1' : '0'));
        string[] formats = ["101010000010010", "101000100100101", "101111001111100", "101101101001011", "100010111111001", "100000011001110", "100111110010111", "100101010100000"];
        var mask = Array.IndexOf(formats, Bits(first));
        Assert.True(mask >= 0, Bits(first));
        Assert.Equal(Bits(first), Bits(second));
        Assert.True(dark[n - 8, 8]);

        bool Fixed(int r, int c)
        {
            if (r == 6 || c == 6) return true;
            if (r <= 8 && (c <= 8 || c >= n - 8)) return true;
            if (r >= n - 8 && c <= 8) return true;
            if (version >= 7 && ((r < 6 && c >= n - 11) || (c < 6 && r >= n - 11))) return true;
            return Middles[version - 1].Any(y => Middles[version - 1].Any(x =>
                !(y == 6 && x == 6) && !(y == 6 && x == n - 7) && !(y == n - 7 && x == 6) && Math.Abs(r - y) <= 2 && Math.Abs(c - x) <= 2));
        }
        bool Masked(int i, int j) => mask switch
        {
            0 => (i + j) % 2 == 0, 1 => i % 2 == 0, 2 => j % 3 == 0, 3 => (i + j) % 3 == 0, 4 => (i / 2 + j / 3) % 2 == 0,
            5 => i * j % 2 + i * j % 3 == 0, 6 => (i * j % 2 + i * j % 3) % 2 == 0, _ => ((i + j) % 2 + i * j % 3) % 2 == 0,
        };

        var stream = new List<bool>();
        var upward = true;
        foreach (var right in Enumerable.Range(0, (n - 1) / 2).Select(i => n - 1 - 2 * i).Select(c => c <= 6 ? c - 1 : c))
        {
            for (var k = 0; k < n; k++)
            {
                var r = upward ? n - 1 - k : k;
                foreach (var c in new[] { right, right - 1 })
                    if (!Fixed(r, c)) stream.Add(dark[r, c] != Masked(r, c));
            }
            upward = !upward;
        }
        var words = Enumerable.Range(0, stream.Count / 8).Select(i => stream.Skip(i * 8).Take(8).Aggregate(0, (v, b) => v * 2 + (b ? 1 : 0))).ToArray();
        var (total, check, count) = LevelM[version - 1];
        Assert.Equal(total, words.Length);

        // Apart again: the later blocks are one word longer when it doesn't divide evenly.
        var perBlock = total / count - check;
        var longer   = total % count;
        var blocks   = Enumerable.Range(0, count).Select(_ => new List<int>()).ToArray();
        var next     = 0;
        for (var i = 0; i <= perBlock; i++)
            for (var b = 0; b < count; b++)
                if (i < perBlock || b >= count - longer) blocks[b].Add(words[next++]);
        var data = blocks.SelectMany(b => b).ToArray();
        for (var i = 0; i < check; i++)
            foreach (var b in blocks) b.Add(words[next++]);

        // A block that was written right is zero at each root of the code: 1, 2, 4 and so on.
        foreach (var block in blocks)
            for (var (i, root) = (0, 1); i < check; i++, root = Product(root, 2))
                Assert.Equal(0, block.Aggregate(0, (sum, word) => Product(sum, root) ^ word));

        var bits = string.Concat(data.Select(w => Convert.ToString(w, 2).PadLeft(8, '0')));
        Assert.Equal("0100", bits[..4]);
        var size   = version < 10 ? 8 : 16;
        var length = Convert.ToInt32(bits.Substring(4, size), 2);
        return Encoding.UTF8.GetString([.. Enumerable.Range(0, length).Select(i => Convert.ToByte(bits.Substring(4 + size + i * 8, 8), 2))]);
    }

    private static int Product(int a, int b)
    {
        var sum = 0;
        for (var i = 7; i >= 0; i--)
        {
            sum <<= 1;
            if (sum > 255) sum ^= 285;
            if ((b >> i & 1) == 1) sum ^= a;
        }
        return sum;
    }
}
