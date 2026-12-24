using System.Collections.Generic;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Models.Translation;

/// <summary>
/// Cost estimate for a translation operation
/// </summary>
public class TranslationCostEstimate : ShownItem
{
    /// <summary>
    /// Total number of characters to translate
    /// </summary>
    public int TotalCharacters { get; set; }

    /// <summary>
    /// Number of characters available in cache
    /// </summary>
    public int CachedCharacters { get; set; }

    /// <summary>
    /// Number of characters that will be billed
    /// </summary>
    public int BillableCharacters { get; set; }

    /// <summary>
    /// Estimated cost in USD
    /// </summary>
    public decimal EstimatedCost { get; set; }

    /// <summary>
    /// Cost saved by using cache
    /// </summary>
    public decimal CacheSavings { get; set; }

    /// <summary>
    /// Cost without cache savings
    /// </summary>
    public decimal CostWithoutCache { get; set; }

    /// <summary>
    /// Cache hit rate as percentage (0-100)
    /// </summary>
    public double CacheHitRate { get; set; }

    /// <summary>
    /// Cache hit rate as percentage (0-100) - alias for CacheHitRate
    /// </summary>
    public double CacheHitRatePercentage => CacheHitRate;

    /// <summary>
    /// Number of subtitle files being estimated
    /// </summary>
    public int FileCount { get; set; } = 1;

    /// <summary>
    /// Total number of subtitle entries
    /// </summary>
    public int TotalEntries { get; set; }

    /// <summary>
    /// Number of unique texts
    /// </summary>
    public int UniqueTexts { get; set; }

    /// <summary>
    /// Number of duplicate texts
    /// </summary>
    public int DuplicateTexts { get; set; }

    /// <summary>
    /// Number of cached texts
    /// </summary>
    public int CachedTexts { get; set; }

    /// <summary>
    /// Number of new texts to translate
    /// </summary>
    public int NewTexts { get; set; }

    /// <summary>
    /// Character savings from deduplication
    /// </summary>
    public int DeduplicationSavings { get; set; }

    /// <summary>
    /// Compression ratio (billable/total as percentage)
    /// </summary>
    public double CompressionRatio { get; set; }

    /// <summary>
    /// Translation provider name
    /// </summary>
    public string Provider { get; set; } = "DeepL";

    /// <summary>
    /// Source language code
    /// </summary>
    public string SourceLanguage { get; set; } = string.Empty;

    /// <summary>
    /// Target language code
    /// </summary>
    public string TargetLanguage { get; set; } = string.Empty;

    /// <summary>
    /// Warning messages
    /// </summary>
    public List<string> Warnings { get; set; } = new();

    /// <summary>
    /// Recommendation messages
    /// </summary>
    public List<string> Recommendations { get; set; } = new();
}
