using System;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Whether two recordings hold the same sound, also when it was encoded again. Works on 16-bit mono samples.</summary>
internal static class SoundMatch
{
    /// <summary>Samples per second to compare with.</summary>
    internal const int Rate = 8000;

    /// <summary>How alike the same sound is at least after another encoder: about 0.99. Different speech stays under 0.3.</summary>
    internal const double Same = 0.9;

    // Below this a part is silent (of 32,768), and silence is like any other silence
    private const double Quiet = 30;

    internal static bool IsQuiet(ReadOnlySpan<short> samples) => samples.Length == 0 || Deviation(samples) < Quiet;

    /// <summary>
    /// How alike <paramref name="part"/> is to the most similar place in the longer <paramref name="within"/>: 1 for the
    /// same, about 0 for something else. The place may differ a little: encoders add a few milliseconds at the start.
    /// </summary>
    internal static double Likeness(ReadOnlySpan<short> within, ReadOnlySpan<short> part)
    {
        if (part.Length == 0 || within.Length < part.Length)
            return 0;
        var partMean = Mean(part);
        var partSize = Deviation(part) * Math.Sqrt(part.Length);
        var best = 0d;
        for (var shift = 0; shift + part.Length <= within.Length; shift++)
        {
            var place = within.Slice(shift, part.Length);
            long product = 0, sum = 0, squares = 0;
            for (var i = 0; i < part.Length; i++)
            {
                int a = place[i], b = part[i];
                product += a * b;
                sum += a;
                squares += a * a;
            }

            var size = Math.Sqrt(Math.Max(0, squares - (double)sum * sum / part.Length)) * partSize;
            if (size > 0)
                best = Math.Max(best, (product - sum * partMean) / size);
        }

        return best;
    }

    private static double Mean(ReadOnlySpan<short> samples)
    {
        long sum = 0;
        foreach (var sample in samples)
            sum += sample;
        return (double)sum / samples.Length;
    }

    private static double Deviation(ReadOnlySpan<short> samples)
    {
        var mean = Mean(samples);
        var squares = 0d;
        foreach (var sample in samples)
            squares += (sample - mean) * (sample - mean);
        return Math.Sqrt(squares / samples.Length);
    }
}
