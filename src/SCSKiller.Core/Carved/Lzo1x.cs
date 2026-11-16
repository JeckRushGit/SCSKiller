namespace SCSKiller.Core.Carved;

/// <summary>LZO1X decompression in managed code, after lzo1x_d.ch (the "safe" decoder: every read and copy is bounds
/// checked, a bad stream throws <see cref="InvalidDataException"/>). Used for Real Virtuality's shader caches
/// (<see cref="CarvedReader"/>'s packed PBO entries), where the output size is known. Measured 2026-11-16: Arma 3's
/// Dta\bin.pbo, 9,061 streams, each decoding to a whole DXBC container of the stored size.
/// <see cref="Anvil.AnvilLzo"/> is the native one Anvil's .forge archives use (lzo64.dll, 64 KB blocks).</summary>
public static class Lzo1x
{
    public static byte[] Decompress(ReadOnlySpan<byte> src, int size)
    {
        var dst = new byte[size];
        try { return Decode(src, dst) is var n && n == size ? dst : throw new InvalidDataException($"LZO1X stream ended at {n} of {size} bytes"); }
        catch (IndexOutOfRangeException) { throw new InvalidDataException("LZO1X stream overruns its input or output"); }
        catch (ArgumentOutOfRangeException) { throw new InvalidDataException("LZO1X stream overruns its input or output"); }
    }

    enum State { Loop, FirstLiteralRun, Match, MatchNext }

    /// <summary>Decodes into <paramref name="dst"/>; returns the bytes written at the end-of-stream marker.</summary>
    static int Decode(ReadOnlySpan<byte> src, byte[] dst)
    {
        int ip = 0, op = 0, t = 0;
        var state = State.Loop;
        if (src[0] > 17)
        {
            t = src[ip++] - 17;
            if (t < 4) state = State.MatchNext;
            else { Literals(src, ref ip, dst, ref op, t); state = State.FirstLiteralRun; }
        }
        while (true)
        {
            switch (state)
            {
                case State.Loop:
                    t = src[ip++];
                    if (t >= 16) { state = State.Match; continue; }
                    if (t == 0) t = Length(src, ref ip, 15);
                    Literals(src, ref ip, dst, ref op, t + 3);
                    goto case State.FirstLiteralRun;
                case State.FirstLiteralRun:
                    t = src[ip++];
                    if (t >= 16) { state = State.Match; continue; }
                    Back(dst, ref op, op - (1 + 0x800) - (t >> 2) - (src[ip++] << 2), 3);
                    break;
                case State.Match:
                    if (t >= 64) Back(dst, ref op, op - 1 - ((t >> 2) & 7) - (src[ip++] << 3), (t >> 5) + 1);
                    else if (t >= 32)
                    {
                        t &= 31;
                        if (t == 0) t = Length(src, ref ip, 31);
                        var m = op - 1 - ((src[ip] | src[ip + 1] << 8) >> 2);
                        ip += 2;
                        Back(dst, ref op, m, t + 2);
                    }
                    else if (t >= 16)
                    {
                        var m = op - ((t & 8) << 11);
                        t &= 7;
                        if (t == 0) t = Length(src, ref ip, 7);
                        m -= (src[ip] | src[ip + 1] << 8) >> 2;
                        ip += 2;
                        if (m == op) return op;   // end of stream
                        Back(dst, ref op, m - 0x4000, t + 2);
                    }
                    else Back(dst, ref op, op - 1 - (t >> 2) - (src[ip++] << 2), 2);
                    break;
                case State.MatchNext:
                    Literals(src, ref ip, dst, ref op, t);
                    t = src[ip++];
                    state = State.Match;
                    continue;
            }
            // a match is done: the low two bits of its last instruction byte are 0-3 literals to copy next
            t = src[ip - 2] & 3;
            state = t == 0 ? State.Loop : State.MatchNext;
        }
    }

    static int Length(ReadOnlySpan<byte> src, ref int ip, int bias)
    {
        var n = 0;
        while (src[ip] == 0) { n += 255; ip++; }
        return n + bias + src[ip++];
    }

    static void Literals(ReadOnlySpan<byte> src, ref int ip, byte[] dst, ref int op, int n)
    {
        src.Slice(ip, n).CopyTo(dst.AsSpan(op, n));
        ip += n;
        op += n;
    }

    /// <summary>A match: byte by byte, as it may overlap its own output.</summary>
    static void Back(byte[] dst, ref int op, int from, int n)
    {
        if (from < 0 || op + n > dst.Length) throw new InvalidDataException("LZO1X match outside the output");
        for (var k = 0; k < n; k++) dst[op++] = dst[from + k];
    }
}
