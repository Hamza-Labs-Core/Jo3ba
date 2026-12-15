using System;
using System.Diagnostics;
using System.Linq;
using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MakeItOffline.Tests.Performance;

/// <summary>
/// Time limits that used to sit in the unit tests: they measure the machine as much as the code, and failed whenever
/// the test machine was busy, so they live here, where CI does not run them. The unit tests check the results.
/// </summary>
public class UnitTimingTests
{
    [Fact]
    public void ClipboardParseUrl_ShouldCompleteQuickly()
    {
        var service = new ClipboardMonitorService(NullLogger<ClipboardMonitorService>.Instance, new ClipboardMonitorSettings
        {
            Enabled = true,
            ContinuousMonitoring = false,
            PollingIntervalSeconds = 2,
            AutoAddToQueue = false,
            IgnoreDuplicates = true
        });
        var url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";
        service.ParseUrl(url);

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
            service.ParseUrl(url);

        // 1000 URLs in under 100 ms
        watch.Elapsed.TotalMilliseconds.Should().BeLessThan(100);
    }

    [Fact]
    public void RuleEvaluation_ShouldBeFast()
    {
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var rule = new DownloadRule { Name = "Regex", ConditionsJson = "[]", ActionsJson = "{}" };
        rule.SetConditions([new RuleCondition { Type = RuleConditionType.TitleMatchesRegex, Value = @"^(live|stream)\b.*replay$" }]);
        var context = new RuleContext(1, null, now, true);
        var videos = Enumerable.Range(0, 2000)
            .Select(i => new Video { Url = $"https://www.youtube.com/watch?v=live{i}", Title = $"live number {i} replay" })
            .ToList();
        RuleEvaluator.Evaluate(rule, videos[0], context);

        var watch = Stopwatch.StartNew();
        videos.Should().OnlyContain(v => RuleEvaluator.Evaluate(rule, v, context).Matches);
        watch.Elapsed.TotalMilliseconds.Should().BeLessThan(2000, "well under 1 ms per video");
    }
}
