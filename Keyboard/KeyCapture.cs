using System;
using System.Numerics;

// A capture starts only after two idle reports. Never treat a key held
// while the dialog opens as part of the idle state.
internal sealed class KeyCapture(byte[] mask)
{
    internal const int ReleaseAll = -2;
    internal int Candidate { get; private set; } = ReleaseAll;
    internal double Fraction { get; private set; }
    internal bool SawInput { get; private set; }
    int idle;
    long started;

    internal bool Sample(ReadOnlySpan<byte> report, long now)
    {
        int down = -1;
        for (int i = 3; i < report.Length; i++)
        {
            uint value = (uint)(report[i] & mask[i]);
            if (value == 0) continue;
            SawInput = true;
            if (down >= 0 || !BitOperations.IsPow2(value))
            {
                down = ReleaseAll;
                break;
            }
            down = i * 8 + BitOperations.TrailingZeroCount(value);
        }
        if (down == -1)
        {
            if (++idle < 2) return false;
            if (Fraction == 1) return true;
            if (Candidate != -1) Fraction = Candidate >= 0 ? -1 : 0;
            Candidate = -1;
            return false;
        }
        idle = 0;
        if (down == ReleaseAll || Candidate == ReleaseAll || (Candidate >= 0 && Candidate != down))
        {
            Candidate = ReleaseAll;
            Fraction = 0;
            return false;
        }
        if (Candidate < 0) started = now;
        Candidate = down;
        Fraction = Math.Min(1, (now - started) / 800d);
        return false;
    }
}
