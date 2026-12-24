using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MakeItOffline.Avalonia.Data;
using MakeItOffline.Avalonia.Data.Repositories;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Models.Data;
using MakeItOffline.Avalonia.Services;
using MakeItOffline.Tests.Fixtures;
using Moq;
using Xunit;
using DataDownloadPriority = MakeItOffline.Avalonia.Models.Data.DownloadPriority;
using DataDownloadStatus = MakeItOffline.Avalonia.Models.Data.DownloadStatus;
using ModelDownloadPriority = MakeItOffline.Avalonia.Models.DownloadPriority;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Unit tests for DownloadRuleService - Rule-based Auto-downloads feature (Phase 3.1)
/// Tests cover rule evaluation, condition matching, and action execution
/// Target: 80%+ code coverage
/// </summary>
public class DownloadRuleServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly MakeItOfflineDbContext _context;
    private readonly TestDbContextFactory _contextFactory;
    private readonly DownloadRuleRepository _ruleRepository;
    private readonly Mock<IDownloadQueueManager> _mockQueueManager;
    private readonly DownloadRuleService _service;

    public DownloadRuleServiceTests()
    {
        // Create in-memory database
        _connection = TestDatabase.InMemory();
        _connection.Open();

        var options = new DbContextOptionsBuilder<MakeItOfflineDbContext>()
            .UseSqlite(_connection.ConnectionString)
            .Options;

        _context = new MakeItOfflineDbContext(options);
        _context.Database.EnsureCreated();
        _contextFactory = new TestDbContextFactory(options);

        _ruleRepository = new DownloadRuleRepository(_contextFactory);
        _mockQueueManager = new Mock<IDownloadQueueManager>();

        _service = new DownloadRuleService(_ruleRepository, _mockQueueManager.Object);
    }

    public void Dispose()
    {
        _context?.Dispose();
        _connection?.Dispose();
    }

    #region Helper Methods

    private Video CreateTestVideo(
        string title = "Test Video",
        string uploader = "Test Channel",
        int durationSeconds = 300,
        DateTime? uploadDate = null,
        long viewCount = 1000,
        bool hasSubtitles = false)
    {
        return new Video
        {
            Url = "https://youtube.com/watch?v=test",
            Title = title,
            Uploader = uploader,
            Duration = TimeSpan.FromSeconds(durationSeconds),
            UploadDate = uploadDate ?? DateTime.UtcNow.AddDays(-1),
            ViewCount = viewCount,
            Status = DataDownloadStatus.Queued,
            CreatedAt = DateTime.UtcNow,
            SubtitleFiles = hasSubtitles
                ? new List<SubtitleFile>
                {
                    new SubtitleFile
                    {
                        LanguageCode = "en",
                        FilePath = "/test/subtitles.srt",
                        Format = "srt",
                        DownloadedAt = DateTime.UtcNow
                    }
                }
                : new List<SubtitleFile>()
        };
    }

    private DownloadRule CreateTestRule(
        string name = "Test Rule",
        List<RuleCondition>? conditions = null,
        RuleAction? actions = null,
        RuleLogicOperator logicOperator = RuleLogicOperator.All,
        bool isEnabled = true)
    {
        conditions ??= new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.TitleContains,
                Value = "test"
            }
        };

        actions ??= new RuleAction
        {
            Priority = DataDownloadPriority.Normal
        };

        var rule = new DownloadRule
        {
            Name = name,
            IsEnabled = isEnabled,
            LogicOperator = logicOperator,
            Priority = 0,
            ConditionsJson = JsonSerializer.Serialize(conditions),
            ActionsJson = JsonSerializer.Serialize(actions),
            CreatedAt = DateTime.UtcNow
        };

        return rule;
    }

    #endregion

    #region Condition Evaluation Tests - TitleContains

    [Fact]
    public async Task EvaluateRuleAsync_TitleContains_Match_ShouldReturnTrue()
    {
        // Arrange
        var video = CreateTestVideo(title: "How to Learn Programming");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.TitleContains,
                Value = "Programming"
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateRuleAsync_TitleContains_NoMatch_ShouldReturnFalse()
    {
        // Arrange
        var video = CreateTestVideo(title: "Cooking Tutorial");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.TitleContains,
                Value = "Programming"
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task EvaluateRuleAsync_TitleContains_CaseInsensitive_ShouldMatch()
    {
        // Arrange
        var video = CreateTestVideo(title: "programming basics");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.TitleContains,
                Value = "PROGRAMMING"
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    #endregion

    #region Condition Evaluation Tests - TitleMatchesRegex

    [Fact]
    public async Task EvaluateRuleAsync_TitleMatchesRegex_Match_ShouldReturnTrue()
    {
        // Arrange
        var video = CreateTestVideo(title: "Tutorial #42: Advanced Topics");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.TitleMatchesRegex,
                Value = @"Tutorial #\d+:"
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateRuleAsync_TitleMatchesRegex_NoMatch_ShouldReturnFalse()
    {
        // Arrange
        var video = CreateTestVideo(title: "Random Video Title");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.TitleMatchesRegex,
                Value = @"Tutorial #\d+:"
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    #endregion

    #region Condition Evaluation Tests - UploaderMatches

    [Fact]
    public async Task EvaluateRuleAsync_UploaderMatches_Match_ShouldReturnTrue()
    {
        // Arrange
        var video = CreateTestVideo(uploader: "TechChannel");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.UploaderMatches,
                Value = "TechChannel"
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateRuleAsync_UploaderMatches_NoMatch_ShouldReturnFalse()
    {
        // Arrange
        var video = CreateTestVideo(uploader: "CookingChannel");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.UploaderMatches,
                Value = "TechChannel"
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    #endregion

    #region Condition Evaluation Tests - DurationRange

    [Fact]
    public async Task EvaluateRuleAsync_DurationRange_WithinRange_ShouldReturnTrue()
    {
        // Arrange
        var video = CreateTestVideo(durationSeconds: 600); // 10 minutes
        var durationRange = new DurationRange { MinSeconds = 300, MaxSeconds = 900 }; // 5-15 min
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.DurationRange,
                Value = JsonSerializer.Serialize(durationRange)
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateRuleAsync_DurationRange_BelowMin_ShouldReturnFalse()
    {
        // Arrange
        var video = CreateTestVideo(durationSeconds: 120); // 2 minutes
        var durationRange = new DurationRange { MinSeconds = 300, MaxSeconds = 900 }; // 5-15 min
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.DurationRange,
                Value = JsonSerializer.Serialize(durationRange)
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task EvaluateRuleAsync_DurationRange_AboveMax_ShouldReturnFalse()
    {
        // Arrange
        var video = CreateTestVideo(durationSeconds: 1200); // 20 minutes
        var durationRange = new DurationRange { MinSeconds = 300, MaxSeconds = 900 }; // 5-15 min
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.DurationRange,
                Value = JsonSerializer.Serialize(durationRange)
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task EvaluateRuleAsync_DurationRange_OnlyMin_ShouldMatch()
    {
        // Arrange
        var video = CreateTestVideo(durationSeconds: 600);
        var durationRange = new DurationRange { MinSeconds = 300, MaxSeconds = null };
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.DurationRange,
                Value = JsonSerializer.Serialize(durationRange)
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateRuleAsync_DurationRange_OnlyMax_ShouldMatch()
    {
        // Arrange
        var video = CreateTestVideo(durationSeconds: 600);
        var durationRange = new DurationRange { MinSeconds = null, MaxSeconds = 900 };
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.DurationRange,
                Value = JsonSerializer.Serialize(durationRange)
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    #endregion

    #region Condition Evaluation Tests - UploadDateRange

    [Theory]
    [InlineData(RuleConditionType.UploadDateRange, "{}")]
    [InlineData(RuleConditionType.UploadedWithinDays, "30")]
    public async Task TheDateOfTheFile_IsNoUploadDateForARule(RuleConditionType type, string value)
    {
        var rule = CreateTestRule(conditions: [new RuleCondition { Type = type, Value = value }]);
        var guessed = CreateTestVideo(uploadDate: DateTime.UtcNow.AddDays(-5));
        guessed.UploadDateFromFile = true;
        var context = new RuleContext(null, null, DateTime.UtcNow, false);

        RuleEvaluator.Evaluate(rule, CreateTestVideo(uploadDate: DateTime.UtcNow.AddDays(-5)), context).Matches.Should().BeTrue();
        RuleEvaluator.Evaluate(rule, guessed, context).Should().Be(new RuleResult(false, "upload date"));
        (await _service.EvaluateRuleAsync(rule, guessed)).Should().BeFalse();
    }

    [Fact]
    public async Task EvaluateRuleAsync_UploadDateRange_WithinRange_ShouldReturnTrue()
    {
        // Arrange
        var uploadDate = DateTime.UtcNow.AddDays(-5);
        var video = CreateTestVideo(uploadDate: uploadDate);
        var dateRange = new DateRange
        {
            StartDate = DateTime.UtcNow.AddDays(-10),
            EndDate = DateTime.UtcNow
        };
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.UploadDateRange,
                Value = JsonSerializer.Serialize(dateRange)
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateRuleAsync_UploadDateRange_OutsideRange_ShouldReturnFalse()
    {
        // Arrange
        var uploadDate = DateTime.UtcNow.AddDays(-15);
        var video = CreateTestVideo(uploadDate: uploadDate);
        var dateRange = new DateRange
        {
            StartDate = DateTime.UtcNow.AddDays(-10),
            EndDate = DateTime.UtcNow
        };
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.UploadDateRange,
                Value = JsonSerializer.Serialize(dateRange)
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    #endregion

    #region Condition Evaluation Tests - HasSubtitles

    [Fact]
    public async Task EvaluateRuleAsync_HasSubtitles_True_ShouldMatch()
    {
        // Arrange
        var video = CreateTestVideo(hasSubtitles: true);
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.HasSubtitles,
                Value = "true"
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateRuleAsync_HasSubtitles_False_ShouldMatch()
    {
        // Arrange
        var video = CreateTestVideo(hasSubtitles: false);
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.HasSubtitles,
                Value = "false"
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    #endregion

    #region Condition Evaluation Tests - ViewCountRange

    [Fact]
    public async Task EvaluateRuleAsync_ViewCountRange_WithinRange_ShouldReturnTrue()
    {
        // Arrange
        var video = CreateTestVideo(viewCount: 5000);
        var viewRange = new ViewCountRange { MinViews = 1000, MaxViews = 10000 };
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.ViewCountRange,
                Value = JsonSerializer.Serialize(viewRange)
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateRuleAsync_ViewCountRange_BelowMin_ShouldReturnFalse()
    {
        // Arrange
        var video = CreateTestVideo(viewCount: 500);
        var viewRange = new ViewCountRange { MinViews = 1000, MaxViews = 10000 };
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.ViewCountRange,
                Value = JsonSerializer.Serialize(viewRange)
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    #endregion

    #region Logic Operator Tests - AND/OR

    [Fact]
    public async Task EvaluateRuleAsync_AllOperator_AllConditionsTrue_ShouldReturnTrue()
    {
        // Arrange
        var video = CreateTestVideo(title: "Programming Tutorial", uploader: "TechChannel");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition { Type = RuleConditionType.TitleContains, Value = "Programming" },
            new RuleCondition { Type = RuleConditionType.UploaderMatches, Value = "TechChannel" }
        };
        var rule = CreateTestRule(conditions: conditions, logicOperator: RuleLogicOperator.All);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateRuleAsync_AllOperator_OneConditionFalse_ShouldReturnFalse()
    {
        // Arrange
        var video = CreateTestVideo(title: "Programming Tutorial", uploader: "CookingChannel");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition { Type = RuleConditionType.TitleContains, Value = "Programming" },
            new RuleCondition { Type = RuleConditionType.UploaderMatches, Value = "TechChannel" }
        };
        var rule = CreateTestRule(conditions: conditions, logicOperator: RuleLogicOperator.All);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task EvaluateRuleAsync_AnyOperator_OneConditionTrue_ShouldReturnTrue()
    {
        // Arrange
        var video = CreateTestVideo(title: "Programming Tutorial", uploader: "CookingChannel");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition { Type = RuleConditionType.TitleContains, Value = "Programming" },
            new RuleCondition { Type = RuleConditionType.UploaderMatches, Value = "TechChannel" }
        };
        var rule = CreateTestRule(conditions: conditions, logicOperator: RuleLogicOperator.Any);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public async Task EvaluateRuleAsync_AnyOperator_AllConditionsFalse_ShouldReturnFalse()
    {
        // Arrange
        var video = CreateTestVideo(title: "Cooking Tutorial", uploader: "CookingChannel");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition { Type = RuleConditionType.TitleContains, Value = "Programming" },
            new RuleCondition { Type = RuleConditionType.UploaderMatches, Value = "TechChannel" }
        };
        var rule = CreateTestRule(conditions: conditions, logicOperator: RuleLogicOperator.Any);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    #endregion

    #region Rule Execution Tests

    [Fact]
    public async Task ExecuteRuleActionsAsync_DefaultPriority_ShouldQueueDownload()
    {
        // Arrange
        var video = CreateTestVideo();
        var actions = new RuleAction { Priority = DataDownloadPriority.Normal };
        var rule = CreateTestRule(actions: actions);
        await _ruleRepository.AddAsync(rule);

        // Act
        await _service.ExecuteRuleActionsAsync(rule, video);

        // Assert
        _mockQueueManager.Verify(
            m => m.AddToQueueAsync(video.Url, ModelDownloadPriority.Normal),
            Times.Once);
    }

    [Fact]
    public async Task ExecuteRuleActionsAsync_HighPriority_ShouldQueueWithHighPriority()
    {
        // Arrange
        var video = CreateTestVideo();
        var actions = new RuleAction { Priority = DataDownloadPriority.High };
        var rule = CreateTestRule(actions: actions);
        await _ruleRepository.AddAsync(rule);

        // Act
        await _service.ExecuteRuleActionsAsync(rule, video);

        // Assert
        _mockQueueManager.Verify(
            m => m.AddToQueueAsync(video.Url, ModelDownloadPriority.High),
            Times.Once);
    }

    [Fact]
    public async Task ExecuteRuleActionsAsync_ShouldUpdateMatchStatistics()
    {
        // Arrange
        var video = CreateTestVideo();
        var rule = CreateTestRule();
        rule = await _ruleRepository.AddAsync(rule);
        var initialMatchCount = rule.MatchCount;

        // Act
        await _service.ExecuteRuleActionsAsync(rule, video);

        // Assert
        var updated = await _ruleRepository.GetByIdAsync(rule.Id);
        updated.Should().NotBeNull();
        updated!.LastMatchedAt.Should().NotBeNull();
        updated.MatchCount.Should().Be(initialMatchCount + 1);
    }

    #endregion

    #region EvaluateRulesAsync Tests

    [Fact]
    public async Task EvaluateRulesAsync_NoEnabledRules_ShouldReturnEmpty()
    {
        // Arrange
        var video = CreateTestVideo();
        var rule = CreateTestRule(isEnabled: false);
        await _ruleRepository.AddAsync(rule);

        // Act
        var matchedRuleIds = await _service.EvaluateRulesAsync(video);

        // Assert
        matchedRuleIds.Should().BeEmpty();
    }

    [Fact]
    public async Task EvaluateRulesAsync_OneMatchingRule_ShouldExecuteAndReturnId()
    {
        // Arrange
        var video = CreateTestVideo(title: "Programming Tutorial");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition { Type = RuleConditionType.TitleContains, Value = "Programming" }
        };
        var rule = CreateTestRule(conditions: conditions);
        rule = await _ruleRepository.AddAsync(rule);

        // Act
        var matchedRuleIds = await _service.EvaluateRulesAsync(video);

        // Assert
        matchedRuleIds.Should().ContainSingle();
        matchedRuleIds.First().Should().Be(rule.Id);
        _mockQueueManager.Verify(
            m => m.AddToQueueAsync(video.Url, It.IsAny<ModelDownloadPriority>()),
            Times.Once);
    }

    [Fact]
    public async Task EvaluateRulesAsync_MultipleMatchingRules_ShouldExecuteByPriority()
    {
        // Arrange
        var video = CreateTestVideo(title: "Programming Tutorial");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition { Type = RuleConditionType.TitleContains, Value = "Programming" }
        };

        var rule1 = CreateTestRule(name: "Low Priority", conditions: conditions);
        rule1.Priority = 1;
        rule1 = await _ruleRepository.AddAsync(rule1);

        var rule2 = CreateTestRule(name: "High Priority", conditions: conditions);
        rule2.Priority = 10;
        rule2 = await _ruleRepository.AddAsync(rule2);

        // Act
        var matchedRuleIds = await _service.EvaluateRulesAsync(video);

        // Assert
        matchedRuleIds.Should().HaveCount(2);
        matchedRuleIds.First().Should().Be(rule2.Id); // Higher priority first
        matchedRuleIds.Last().Should().Be(rule1.Id);
    }

    [Fact]
    public async Task EvaluateRulesAsync_NoMatchingRules_ShouldNotQueueDownload()
    {
        // Arrange
        var video = CreateTestVideo(title: "Cooking Tutorial");
        var conditions = new List<RuleCondition>
        {
            new RuleCondition { Type = RuleConditionType.TitleContains, Value = "Programming" }
        };
        var rule = CreateTestRule(conditions: conditions);
        await _ruleRepository.AddAsync(rule);

        // Act
        var matchedRuleIds = await _service.EvaluateRulesAsync(video);

        // Assert
        matchedRuleIds.Should().BeEmpty();
        _mockQueueManager.Verify(
            m => m.AddToQueueAsync(It.IsAny<string>(), It.IsAny<ModelDownloadPriority>()),
            Times.Never);
    }

    #endregion

    #region CRUD Operation Tests

    [Fact]
    public async Task CreateRuleAsync_ValidRule_ShouldCreateSuccessfully()
    {
        // Arrange
        var rule = CreateTestRule(name: "New Rule");

        // Act
        var result = await _service.CreateRuleAsync(rule);

        // Assert
        result.Should().NotBeNull();
        result.Id.Should().BeGreaterThan(0);
        result.Name.Should().Be("New Rule");
    }

    [Fact]
    public async Task CreateRuleAsync_InvalidRule_ShouldThrowException()
    {
        // Arrange
        var rule = new DownloadRule
        {
            Name = "Invalid Rule",
            ConditionsJson = "[]", // Empty conditions - invalid
            ActionsJson = JsonSerializer.Serialize(new RuleAction()),
            CreatedAt = DateTime.UtcNow
        };

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentException>(() => _service.CreateRuleAsync(rule));
    }

    [Fact]
    public async Task UpdateRuleAsync_ExistingRule_ShouldUpdate()
    {
        // Arrange
        var rule = CreateTestRule(name: "Original Name");
        rule = await _ruleRepository.AddAsync(rule);

        // Act
        rule.Name = "Updated Name";
        var result = await _service.UpdateRuleAsync(rule);

        // Assert
        result.Name.Should().Be("Updated Name");
        result.UpdatedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task DeleteRuleAsync_ExistingRule_ShouldDelete()
    {
        // Arrange
        var rule = CreateTestRule(name: "To Delete");
        rule = await _ruleRepository.AddAsync(rule);

        // Act
        await _service.DeleteRuleAsync(rule.Id);

        // Assert
        var deleted = await _ruleRepository.GetByIdAsync(rule.Id);
        deleted.Should().BeNull();
    }

    [Fact]
    public async Task GetAllRulesAsync_ShouldReturnAllRules()
    {
        // Arrange
        await _ruleRepository.AddAsync(CreateTestRule(name: "Rule 1"));
        await _ruleRepository.AddAsync(CreateTestRule(name: "Rule 2"));
        await _ruleRepository.AddAsync(CreateTestRule(name: "Rule 3"));

        // Act
        var rules = await _service.GetAllRulesAsync();

        // Assert
        rules.Should().HaveCount(3);
    }

    [Fact]
    public async Task GetEnabledRulesAsync_ShouldReturnOnlyEnabled()
    {
        // Arrange
        await _ruleRepository.AddAsync(CreateTestRule(name: "Enabled 1", isEnabled: true));
        await _ruleRepository.AddAsync(CreateTestRule(name: "Disabled", isEnabled: false));
        await _ruleRepository.AddAsync(CreateTestRule(name: "Enabled 2", isEnabled: true));

        // Act
        var rules = await _service.GetEnabledRulesAsync();

        // Assert
        rules.Should().HaveCount(2);
        rules.All(r => r.IsEnabled).Should().BeTrue();
    }

    [Fact]
    public async Task GetStatisticsAsync_ShouldReturnCorrectCounts()
    {
        // Arrange
        var rule1 = CreateTestRule(name: "Rule 1", isEnabled: true);
        rule1.MatchCount = 5;
        await _ruleRepository.AddAsync(rule1);

        var rule2 = CreateTestRule(name: "Rule 2", isEnabled: true);
        rule2.MatchCount = 3;
        await _ruleRepository.AddAsync(rule2);

        var rule3 = CreateTestRule(name: "Rule 3", isEnabled: false);
        rule3.MatchCount = 2;
        await _ruleRepository.AddAsync(rule3);

        // Act
        var stats = await _service.GetStatisticsAsync();

        // Assert
        stats.TotalRules.Should().Be(3);
        stats.EnabledRules.Should().Be(2);
        stats.DisabledRules.Should().Be(1);
        stats.TotalMatches.Should().Be(10); // 5 + 3 + 2
    }

    #endregion

    #region Edge Cases and Error Handling

    [Fact]
    public async Task EvaluateRuleAsync_DisabledRule_ShouldReturnFalse()
    {
        // Arrange
        var video = CreateTestVideo(title: "Programming Tutorial");
        var rule = CreateTestRule(isEnabled: false);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public async Task EvaluateRuleAsync_VideoWithNullDuration_ShouldHandleGracefully()
    {
        // Arrange
        var video = CreateTestVideo();
        video.Duration = null;
        var durationRange = new DurationRange { MinSeconds = 300, MaxSeconds = 900 };
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.DurationRange,
                Value = JsonSerializer.Serialize(durationRange)
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse(); // Null duration should not match
    }

    [Fact]
    public async Task EvaluateRuleAsync_VideoWithNullUploader_ShouldHandleGracefully()
    {
        // Arrange
        var video = CreateTestVideo();
        video.Uploader = null;
        var conditions = new List<RuleCondition>
        {
            new RuleCondition
            {
                Type = RuleConditionType.UploaderMatches,
                Value = "TechChannel"
            }
        };
        var rule = CreateTestRule(conditions: conditions);

        // Act
        var result = await _service.EvaluateRuleAsync(rule, video);

        // Assert
        result.Should().BeFalse();
    }

    #endregion
}
