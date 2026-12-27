using System;
using System.Numerics;

namespace MakeItOffline.Avalonia.Services;

/// <summary>Whether two recordings hold the same sound, also when it was encoded again. Works on 16-bit samples of one channel.</summary>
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

    // How much of the energy of the part may differ. Encoders change far less, but more where it is almost silent (measured:
    // 0.0005 in general, 0.2 at a level of 75); a word that is missing there is all of it. Under Hiss is nothing anybody said
    private const double LargestDifference = 0.2;
    private const double LargestFaintDifference = 0.5;
    private const double Faint = 60;
    private const double Hiss = 30;

    /// <summary>Where a part lies in a longer one, how alike it is there (1: the same, about 0: something else), and how much louder.</summary>
    internal readonly record struct Place(int Shift, double Likeness, double Gain);

    /// <summary>One channel of samples that hold the channels in turn.</summary>
    internal static short[] Channel(short[] samples, int channel, int channels)
    {
        if (channels == 1)
            return samples;
        var one = new short[samples.Length / channels];
        for (var i = 0; i < one.Length; i++)
            one[i] = samples[i * channels + channel];
        return one;
    }

    /// <summary>Whether a copy is about as loud: encoding a sound again does not change that.</summary>
    internal static bool IsAsLoud(Place place) => place.Gain is > 0.5 and < 2;

    /// <summary>The most similar place for <paramref name="part"/> in the longer <paramref name="within"/>.</summary>
    internal static Place Find(ReadOnlySpan<short> within, ReadOnlySpan<short> part)
    {
        var best = default(Place);
        if (part.Length == 0)
            return best;
        var partMean = Mean(part);
        var partSize = Deviation(part) * Math.Sqrt(part.Length);
        long sum = 0, squares = 0;
        for (var i = 0; i < part.Length - 1 && i < within.Length; i++)
        {
            sum += within[i];
            squares += within[i] * within[i];
        }

        for (var shift = 0; shift + part.Length <= within.Length; shift++)
        {
            // The place moves on by one sample: one comes in here, and the first one leaves below
            int last = within[shift + part.Length - 1], first = within[shift];
            sum += last;
            squares += last * last;
            var product = Product(within.Slice(shift, part.Length), part);

            var size = Math.Sqrt(Math.Max(0, squares - (double)sum * sum / part.Length)) * partSize;
            var common = product - sum * partMean;
            if (size > 0 && common / size > best.Likeness)
                best = new Place(shift, common / size, common / (partSize * partSize));
            sum -= first;
            squares -= first * first;
        }

        return best;
    }

    /// <summary>The sum of the products of two parts of the same length, many samples at a time: this is nearly all of the work.</summary>
    internal static long Product(ReadOnlySpan<short> one, ReadOnlySpan<short> other)
    {
        long product = 0;
        var i = 0;
        if (Vector.IsHardwareAccelerated)
        {
            var total = Vector<long>.Zero;
            for (; i <= one.Length - Vector<short>.Count; i += Vector<short>.Count)
            {
                Vector.Widen(new Vector<short>(one[i..]), out var oneLow, out var oneHigh);
                Vector.Widen(new Vector<short>(other[i..]), out var otherLow, out var otherHigh);
                Vector.Widen(oneLow * otherLow, out var a, out var b);
                Vector.Widen(oneHigh * otherHigh, out var c, out var d);
                total += a + b + c + d;
            }

            product = Vector.Sum(total);
        }

        for (; i < one.Length; i++)
            product += one[i] * other[i];
        return product;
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

            // As loud as it is in the part, which a quieter copy must not hide
            var level = Math.Sqrt(smallest / moment.Length) / place.Gain;
            if (level > Hiss && smallest > energy * (level > Faint ? LargestDifference : LargestFaintDifference))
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
