using System;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Services;

public class SoundMatchTests
{
    private static short[] Noise(int seed, int length)
    {
        var random = new Random(seed);
        return Enumerable.Range(0, length).Select(_ => (short)random.Next(short.MinValue, short.MaxValue + 1)).ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(1003)]
    public void Product_IsTheSumOfAllProducts(int length)
    {
        var one = Noise(1, length);
        var other = Noise(2, length);
        SoundMatch.Product(one, other).Should().Be(one.Zip(other, (a, b) => (long)a * b).Sum());
    }

    [Fact]
    public void Product_DoesNotOverflowForTheLoudestSamples()
    {
        var loudest = Enumerable.Repeat(short.MinValue, 40_000).ToArray();
        SoundMatch.Product(loudest, loudest).Should().Be(40_000L * 32_768 * 32_768);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(37)]
    [InlineData(500)]
    public void Find_GivesThePlaceTheLikenessAndTheGain(int shift)
    {
        var within = Noise(3, 1500);
        var part = within.Skip(shift).Take(1000).Select(sample => (short)(sample / 2)).ToArray();

        var place = SoundMatch.Find(within, part);

        place.Shift.Should().Be(shift);
        place.Likeness.Should().BeApproximately(1, 1e-6);
        place.Gain.Should().BeApproximately(2, 1e-3);
    }

    [Fact]
    public void Find_ComesToTheSameAsAddingEverySampleForEveryPlace()
    {
        var within = Noise(4, 700);
        var part = Noise(5, 301);
        var partMean = part.Average(sample => (double)sample);
        var likeness = Enumerable.Range(0, within.Length - part.Length + 1).Select(shift =>
        {
            var place = within.Skip(shift).Take(part.Length).Select(sample => (double)sample).ToArray();
            var mean = place.Average();
            return place.Zip(part, (a, b) => (a - mean) * (b - partMean)).Sum() /
                   Math.Sqrt(place.Sum(a => (a - mean) * (a - mean)) * part.Sum(b => (b - partMean) * (b - partMean)));
        }).ToList();

        var best = SoundMatch.Find(within, part);

        best.Likeness.Should().BeApproximately(likeness.Max(), 1e-9);
        best.Shift.Should().Be(likeness.IndexOf(likeness.Max()));
        SoundMatch.Find(part, within).Should().Be(default(SoundMatch.Place), "a longer part has no place in a shorter one");
    }
}
