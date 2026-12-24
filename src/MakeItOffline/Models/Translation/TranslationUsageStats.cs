using System;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Models.Translation;

/// <summary>
/// API usage statistics for translation service
/// </summary>
public class TranslationUsageStats : ShownItem
{
    /// <summary>
    /// Total characters translated this month
    /// </summary>
    public long CharactersUsedThisMonth { get; set; }

    /// <summary>
    /// Character limit for current billing period
    /// </summary>
    public long CharacterLimit { get; set; }

    /// <summary>
    /// Characters remaining in quota
    /// </summary>
    public long CharactersRemaining => CharacterLimit - CharactersUsedThisMonth;

    /// <summary>
    /// Usage percentage (0-100)
    /// </summary>
    public double UsagePercentage => CharacterLimit > 0
        ? (double)CharactersUsedThisMonth / CharacterLimit * 100
        : 0;

    /// <summary>
    /// Total number of translations performed
    /// </summary>
    public int TotalTranslations { get; set; }

    /// <summary>
    /// Cache hit rate (0-100)
    /// </summary>
    public double CacheHitRate { get; set; }

    /// <summary>
    /// Next reset date
    /// </summary>
    public DateTime? ResetDate { get; set; }

    /// <summary>
    /// Provider name
    /// </summary>
    public string Provider { get; set; } = "DeepL";

    /// <summary>
    /// Whether quota is exceeded
    /// </summary>
    public bool IsQuotaExceeded => CharactersUsedThisMonth >= CharacterLimit;

    /// <summary>
    /// Whether quota is close to being exceeded (>90%)
    /// </summary>
    public bool IsNearQuotaLimit => UsagePercentage >= 90;
}
