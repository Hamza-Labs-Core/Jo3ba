using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Models;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Implementation of custom naming schemes for downloaded files
/// Supports template-based naming with token replacement and filename sanitization
/// </summary>
public class NamingService : INamingService
{
    private readonly ILoggerService _logger;
    private readonly List<NamingToken> _availableTokens;
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars()
        .Concat(new[] { '<', '>', ':', '"', '|', '?', '*' })
        .Distinct()
        .ToArray();

    private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars()
        .Where(c => c != '/' && c != '\\')
        .Concat(new[] { '<', '>', ':', '"', '|', '?', '*' })
        .Distinct()
        .ToArray();

    public NamingService(ILoggerService logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _availableTokens = InitializeAvailableTokens();
    }

    /// <inheritdoc />
    public string ApplyNamingScheme(NamingScheme scheme, Dictionary<string, object> metadata)
    {
        if (scheme == null)
        {
            throw new ArgumentNullException(nameof(scheme));
        }

        if (metadata == null)
        {
            throw new ArgumentNullException(nameof(metadata));
        }

        _logger.LogDebug("Applying naming scheme with template: {Template}", scheme.Template);

        if (string.IsNullOrWhiteSpace(scheme.Template))
        {
            _logger.LogWarning("Empty template provided, using default");
            return "Unknown";
        }

        // Process the template
        var result = ProcessTemplate(scheme.Template, metadata);

        _logger.LogDebug("Applied naming scheme result: {Result}", result);

        return result;
    }

    /// <inheritdoc />
    public List<NamingToken> GetAvailableTokens()
    {
        return new List<NamingToken>(_availableTokens);
    }

    /// <inheritdoc />
    public TemplateValidationResult ValidateTemplate(string template)
    {
        var result = new TemplateValidationResult();

        if (string.IsNullOrWhiteSpace(template))
        {
            result.IsValid = false;
            result.Errors.Add("Template cannot be empty");
            return result;
        }

        // Find all tokens in the template
        var tokenPattern = new Regex(@"\{([^}]+)\}");
        var matches = tokenPattern.Matches(template);

        // Check for malformed tokens
        if (template.Contains('{') && !template.Contains('}'))
        {
            result.IsValid = false;
            result.Errors.Add("Template contains malformed tokens (unclosed braces)");
            return result;
        }

        if (template.Contains('}') && !template.Contains('{'))
        {
            result.IsValid = false;
            result.Errors.Add("Template contains malformed tokens (unopened braces)");
            return result;
        }

        // Validate each token
        foreach (Match match in matches)
        {
            var tokenName = match.Groups[1].Value;

            // Skip escaped braces
            if (string.IsNullOrEmpty(tokenName))
            {
                continue;
            }

            result.FoundTokens.Add(tokenName);

            // Check if token is known
            if (!_availableTokens.Any(t => t.Name == tokenName))
            {
                result.Warnings.Add($"Unknown token: {{{tokenName}}}");
            }
        }

        result.IsValid = result.Errors.Count == 0;
        return result;
    }

    private string ProcessTemplate(string template, Dictionary<string, object> metadata)
    {
        var result = template;

        // Handle escaped braces first ({{ -> {, }} -> })
        var escapedBracePattern = new Regex(@"\{\{|\}\}");
        var escapedBraces = new Dictionary<string, string>();
        var placeholderIndex = 0;

        result = escapedBracePattern.Replace(result, match =>
        {
            var placeholder = $"__ESCAPED_BRACE_{placeholderIndex++}__";
            escapedBraces[placeholder] = match.Value == "{{" ? "{" : "}";
            return placeholder;
        });

        // Replace tokens (sanitize slashes inside token values so they don't create unintended folders)
        var tokenPattern = new Regex(@"\{([^}]+)\}");
        result = tokenPattern.Replace(result, match =>
        {
            var tokenName = match.Groups[1].Value;
            if (!_availableTokens.Any(t => t.Name == tokenName))
            {
                _logger.LogWarning("Unknown token {{{TokenName}}}, leaving intact", tokenName);
                return match.Value;
            }
            var value = GetTokenValue(tokenName, metadata);
            return value.Replace('/', '_').Replace('\\', '_');
        });

        // Restore escaped braces
        foreach (var kvp in escapedBraces)
        {
            result = result.Replace(kvp.Key, kvp.Value);
        }

        // Sanitize the result while preserving folder structure
        result = SanitizePathWithFolders(result);

        return result;
    }

    private string GetTokenValue(string tokenName, Dictionary<string, object> metadata)
    {
        try
        {
            if (!metadata.TryGetValue(tokenName, out var value) || value == null)
            {
                _logger.LogWarning("Token {TokenName} not found in metadata, using default", tokenName);
                return "Unknown";
            }

            // Handle different value types
            switch (value)
            {
                case DateTime dateTime:
                    return dateTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

                case int intValue when tokenName == "playlist_index":
                    // Pad playlist index based on total count
                    if (metadata.TryGetValue("playlist_count", out var countObj) && countObj is int count)
                    {
                        var digits = count.ToString().Length;
                        return intValue.ToString().PadLeft(digits, '0');
                    }
                    return intValue.ToString();

                case int intValue:
                    return intValue.ToString();

                case long longValue:
                    return longValue.ToString();

                case string strValue:
                    // Handle date strings
                    if (tokenName == "upload_date" && DateTime.TryParse(strValue, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                    {
                        return parsedDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
                    }

                    if (string.IsNullOrWhiteSpace(strValue))
                    {
                        _logger.LogWarning("Token {TokenName} is empty, using default", tokenName);
                        return "Unknown";
                    }

                    return strValue.Trim();

                default:
                    return value.ToString() ?? "Unknown";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing token {TokenName}", tokenName);
            return "Unknown";
        }
    }

    private string SanitizePathWithFolders(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "Unknown";
        }

        // Split by forward slash to preserve folder structure
        var parts = path.Split('/');
        var sanitizedParts = new List<string>();

        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                continue;
            }

            // Sanitize each part (folder or filename)
            var sanitized = SanitizeFileNamePart(part);

            if (!string.IsNullOrWhiteSpace(sanitized))
            {
                sanitizedParts.Add(sanitized);
            }
        }

        if (sanitizedParts.Count == 0)
        {
            return "Unknown";
        }

        return string.Join("/", sanitizedParts);
    }

    private string SanitizeFileNamePart(string part)
    {
        if (string.IsNullOrWhiteSpace(part))
        {
            return "Unknown";
        }

        // Trim leading/trailing whitespace
        var sanitized = part.Trim();

        // Replace invalid characters with underscore
        var result = new StringBuilder();
        foreach (var c in sanitized)
        {
            if (InvalidPathChars.Contains(c) || c == '\\' || c == '/')
            {
                result.Append('_');
            }
            else
            {
                result.Append(c);
            }
        }

        sanitized = result.ToString();

        // Remove multiple consecutive underscores
        while (sanitized.Contains("__"))
        {
            sanitized = sanitized.Replace("__", "_");
        }

        // Trim underscores from start and end
        sanitized = sanitized.Trim('_');

        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return "Unknown";
        }

        return sanitized;
    }

    private List<NamingToken> InitializeAvailableTokens()
    {
        return new List<NamingToken>
        {
            new NamingToken
            {
                Name = "title",
                Description = "Video title",
                Example = "Amazing Video Tutorial",
                IsRequired = true,
                Category = "Video"
            },
            new NamingToken
            {
                Name = "uploader",
                Description = "Channel or uploader name",
                Example = "TechChannel",
                IsRequired = false,
                Category = "Channel"
            },
            new NamingToken
            {
                Name = "upload_date",
                Description = "Upload date (YYYYMMDD format)",
                Example = "20251222",
                IsRequired = false,
                Category = "Video"
            },
            new NamingToken
            {
                Name = "id",
                Description = "Video ID",
                Example = "dQw4w9WgXcQ",
                IsRequired = true,
                Category = "Video"
            },
            new NamingToken
            {
                Name = "resolution",
                Description = "Video resolution",
                Example = "1080p",
                IsRequired = false,
                Category = "Video"
            },
            new NamingToken
            {
                Name = "ext",
                Description = "File extension",
                Example = "mp4",
                IsRequired = true,
                Category = "Video"
            },
            new NamingToken
            {
                Name = "playlist_title",
                Description = "Playlist title",
                Example = "Tutorial Series",
                IsRequired = false,
                Category = "Playlist"
            },
            new NamingToken
            {
                Name = "playlist_index",
                Description = "Video index in playlist (zero-padded)",
                Example = "01",
                IsRequired = false,
                Category = "Playlist"
            },
            new NamingToken
            {
                Name = "playlist_count",
                Description = "Total number of videos in playlist",
                Example = "25",
                IsRequired = false,
                Category = "Playlist"
            },
            new NamingToken
            {
                Name = "duration",
                Description = "Video duration",
                Example = "10:30",
                IsRequired = false,
                Category = "Video"
            },
            new NamingToken
            {
                Name = "view_count",
                Description = "Number of views",
                Example = "1000000",
                IsRequired = false,
                Category = "Video"
            },
            new NamingToken
            {
                Name = "like_count",
                Description = "Number of likes",
                Example = "50000",
                IsRequired = false,
                Category = "Video"
            }
        };
    }
}
