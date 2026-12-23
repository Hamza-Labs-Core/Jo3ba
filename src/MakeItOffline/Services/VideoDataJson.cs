using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using YoutubeDLSharp.Metadata;

namespace MakeItOffline.Avalonia.Services;

/// <summary>
/// Reads yt-dlp's details. The videos of a quick list name their extractor only in <c>ie_key</c>, which YoutubeDLSharp
/// does not read: it goes into <see cref="VideoData.ExtractorKey"/>.
/// </summary>
internal static class VideoDataJson
{
    public static readonly JsonSerializerSettings Settings = new() { ContractResolver = new Resolver() };

    private sealed class Resolver : DefaultContractResolver
    {
        protected override IList<JsonProperty> CreateProperties(Type type, MemberSerialization memberSerialization)
        {
            var properties = base.CreateProperties(type, memberSerialization);
            if (type == typeof(VideoData))
            {
                properties.Add(new JsonProperty
                {
                    PropertyName = "ie_key",
                    PropertyType = typeof(string),
                    DeclaringType = type,
                    Writable = true,
                    Readable = false,
                    ValueProvider = new ExtractorKeyProvider()
                });
            }

            return properties;
        }
    }

    private sealed class ExtractorKeyProvider : IValueProvider
    {
        public object? GetValue(object target) => null;

        public void SetValue(object target, object? value)
        {
            if (value is string { Length: > 0 } key)
                ((VideoData)target).ExtractorKey ??= key;
        }
    }
}
