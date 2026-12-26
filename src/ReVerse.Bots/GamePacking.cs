namespace ReVerse.Bots;

internal static class GamePacking
{
    private const int Origin = 4, MaxOutput = 1 << 16;

    private ref struct Source(ReadOnlySpan<byte> input)
    {
        private readonly ReadOnlySpan<byte> input = input;
        private readonly int[] frequency = new int[256], start = new int[256];
        private readonly byte[] slots = new byte[2048];
        private uint state;
        private int position;
        private bool coded;

        public void Open()
        {
            coded = input[0] == 0;
            if (!coded) return;
            var table = input.Length - 1 - input[^1];
            if (table < 4) throw new FormatException("coded frame header");
            ReadTable(input[table..^1]);
            state = (uint)(input[table - 1] << 16 | input[table - 2] << 8 | input[table - 3]);
            position = table - 3;
        }

        public readonly bool Finished => coded ? position <= 1 && state <= 0x4000 : position >= input.Length;

        public byte Next()
        {
            if (!coded) return position < input.Length ? input[position++] : throw new FormatException("token stream ended");
            if (Finished) throw new FormatException("coded stream ended");
            var slot = (int)(state & 0x7ff);
            var symbol = slots[slot];
            state = (state >> 11) * (uint)frequency[symbol] + (uint)(slot - start[symbol]);
            while (state < 0x4000 && position > 0) state = state << 8 | input[--position];
            return symbol;
        }

        private readonly void ReadTable(ReadOnlySpan<byte> data)
        {
            var widths = new List<int>();
            int bits = data.Length * 8, p = 0;
            while (true)
            {
                var length = 1;
                while (p < bits && (data[p >> 3] >> (7 - (p & 7)) & 1) == 0) { p++; length++; }
                if (p >= bits) break;
                if (length > 9) throw new FormatException("table width");
                var width = 0;
                for (var i = 0; i < length; i++, p++) width = width << 1 | (p < bits ? data[p >> 3] >> (7 - (p & 7)) & 1 : 0);
                widths.Add(width);
            }
            var (share, spare) = Math.DivRem(0x700, widths.Count + 1);
            var extra = spare > 0 ? 1 : 0;
            spare -= extra;
            frequency[0] = 1 + extra;
            var left = 2048 - frequency[0];
            var symbol = 0;
            for (var n = 0; n <= widths.Count; n++)
            {
                var last = n == widths.Count;
                var width = last ? 256 - symbol : widths[n];
                if (width < 1 || symbol + width > 256) throw new FormatException("table overruns the alphabet");
                var (each, remainder) = Math.DivRem(share, width);
                frequency[symbol] += each;
                left -= each;
                if (!last) spare += remainder;
                for (var i = 1; i < width; i++)
                {
                    extra = spare > 0 ? 1 : 0;
                    spare -= extra;
                    frequency[symbol + i] = each + 1 + extra;
                    left -= frequency[symbol + i];
                }
                symbol += width - 1;
            }
            frequency[0] += left;
            var total = 0;
            for (var s = 0; s < 256; s++)
            {
                if (frequency[s] < 0 || total + frequency[s] > 2048) throw new FormatException("table total");
                start[s] = total;
                slots.AsSpan(total, frequency[s]).Fill((byte)s);
                total += frequency[s];
            }
        }
    }

    public sealed class Window
    {
        internal byte[] Small = new byte[64], Large = new byte[4096];
        internal int Position = Origin;
        internal Window Copy() => new() { Small = [.. Small], Large = [.. Large], Position = Position };
    }

    public static byte[] Unpack(ReadOnlySpan<byte> input) => Unpack(input, new Window(), true);

    public static byte[] Unpack(ReadOnlySpan<byte> input, Window window, bool advance)
    {
        if (input.Length < 2) throw new FormatException("packed frame is empty");
        var source = new Source(input);
        source.Open();
        var output = new List<byte>(512);
        var state = window.Copy();
        void Put(byte value)
        {
            if (output.Count >= MaxOutput) throw new FormatException("unpacked frame is too large");
            state.Small[state.Position & 63] = value;
            state.Large[state.Position & 4095] = value;
            state.Position++;
            output.Add(value);
        }
        Span<byte> copy = stackalloc byte[10];
        while (!source.Finished)
        {
            int token = source.Next();
            if (token == 0) throw new FormatException("zero token");
            if (token < 0x80)
            {
                var run = token < 0x40 ? token : (token & 0x3f) << 8 | source.Next();
                while (run-- > 0) Put(source.Next());
                continue;
            }
            var from = token < 0xc0 ? token & 0x3f : (token & 0x0f) << 8 | source.Next();
            var count = token < 0xc0 ? 4 : 4 + 2 * (token >> 4 & 3);
            var buffer = token < 0xc0 ? state.Small : state.Large;
            for (var i = 0; i < count; i++) copy[i] = buffer[from + i & buffer.Length - 1];
            for (var i = 0; i < count; i++) Put(copy[i]);
        }
        if (advance) (window.Small, window.Large, window.Position) = (state.Small, state.Large, state.Position);
        return [.. output];
    }

    public static byte[] Literal(ReadOnlySpan<byte> data)
    {
        var output = new List<byte>(data.Length + 4);
        while (!data.IsEmpty)
        {
            var run = Math.Min(data.Length, 0x3fff);
            if (run < 0x40) output.Add((byte)run);
            else { output.Add((byte)(0x40 | run >> 8)); output.Add((byte)run); }
            output.AddRange(data[..run]);
            data = data[run..];
        }
        return [.. output];
    }
}
