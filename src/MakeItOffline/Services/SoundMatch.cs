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

    /// <summary>How far the place may move during a recording, in samples.</summary>
    internal const int Drift = 2;

    // The parts of FirstDifference: short, so that a single word is not lost in what is the same around it
    private const int Moment = Rate / 4;

    // What encoders change is under a twentieth of the sound's energy, and hiss below this level is nothing anybody said
    private const double LargestDifference = 0.2;
    private const double Hiss = 60;

    /// <summary>Where a part lies in a longer one, how alike it is there (1: the same, about 0: something else), and how much louder.</summary>
    internal readonly record struct Place(int Shift, double Likeness, double Gain);

    /// <summary>The most similar place for <paramref name="part"/> in the longer <paramref name="within"/>.</summary>
    internal static Place Find(ReadOnlySpan<short> within, ReadOnlySpan<short> part)
    {
        var best = default(Place);
        if (part.Length == 0)
            return best;
        var partMean = Mean(part);
        var partSize = Deviation(part) * Math.Sqrt(part.Length);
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
            var common = product - sum * partMean;
            if (size > 0 && common / size > best.Likeness)
                best = new Place(shift, common / size, common / (partSize * partSize));
        }

        return best;
    }

    /// <summary>
    /// The first sample from which <paramref name="part"/> is not what <paramref name="within"/> has at that place, or null
    /// when all of it is. Sound past the end of <paramref name="within"/> is a difference.
    /// </summary>
    internal static int? FirstDifference(ReadOnlySpan<short> within, ReadOnlySpan<short> part, Place place)
    {
        for (var start = 0; start < part.Length; start += Moment)
        {
            var moment = part[start..Math.Min(part.Length, start + Moment)];
            // The last few milliseconds depend on the encoder
            if (moment.Length < Rate / 20)
                break;
            var smallest = double.MaxValue;
            var energy = 0d;
            for (var shift = place.Shift - Drift; shift <= place.Shift + Drift; shift++)
            {
                double difference = 0, own = 0;
                for (var i = 0; i < moment.Length; i++)
                {
                    var at = start + shift + i;
                    var expected = moment[i] * place.Gain;
                    var other = at >= 0 && at < within.Length ? within[at] : 0;
                    difference += (other - expected) * (other - expected);
                    own += expected * expected;
                }

                if (difference < smallest)
                    (smallest, energy) = (difference, own);
            }

            if (smallest > energy * LargestDifference && smallest > Hiss * Hiss * moment.Length)
                return start;
        }

        return null;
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
