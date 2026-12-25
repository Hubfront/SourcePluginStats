// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace SourcePluginStats.Models;

/// <summary>
/// Unified server record produced by both in-process CliServerQuerier calls
/// and streamed blaster.net JSON dumps (list, map, or lines).
/// </summary>
public sealed class BlasterServerEntry
{
    [JsonPropertyName("server")]
    public string? Server { get; set; }

    [JsonPropertyName("appid")]
    public int? AppId { get; set; }

    [JsonPropertyName("info")]
    public BlasterServerInfo? Info { get; set; }

    [JsonPropertyName("info_error")]
    public string? InfoError { get; set; }

    [JsonPropertyName("rules_error")]
    public string? RulesError { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("rules_count")]
    public int? RulesCount { get; set; }

    [JsonPropertyName("rules")]
    [JsonConverter(typeof(FlexibleRulesJsonConverter))]
    public Dictionary<string, string>? Rules { get; set; }

    public bool HasAnyPopulatedField =>
        Server is not null ||
        AppId is not null ||
        Info is not null ||
        Rules is not null ||
        Error is not null ||
        InfoError is not null ||
        RulesError is not null ||
        RulesCount is not null;
}

public sealed class BlasterServerInfo
{
    [JsonPropertyName("protocol")]
    public int? Protocol { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("map")]
    public string? Map { get; set; }

    [JsonPropertyName("folder")]
    public string? Folder { get; set; }

    [JsonPropertyName("game")]
    public string? Game { get; set; }

    [JsonPropertyName("appid")]
    public int? AppId { get; set; }

    [JsonPropertyName("players")]
    public int? Players { get; set; }

    [JsonPropertyName("max_players")]
    public int? MaxPlayers { get; set; }

    [JsonPropertyName("bots")]
    public int? Bots { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("os")]
    public string? Os { get; set; }

    [JsonPropertyName("visibility")]
    public int? Visibility { get; set; }

    [JsonPropertyName("vac")]
    public int? Vac { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }
}

/// <summary>
/// Deserializes "rules" whether formatted as a JSON object {"cvar": "value"}
/// or as a JSON array [{"name": "cvar", "value": "value"}].
/// </summary>
public sealed class FlexibleRulesJsonConverter : JsonConverter<Dictionary<string, string>?>
{
    public override Dictionary<string, string>? Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                    return rules;

                if (reader.TokenType != JsonTokenType.PropertyName)
                    continue;

                string key = reader.GetString() ?? string.Empty;
                if (!reader.Read())
                    break;

                string value = ReadScalarOrRawValue(ref reader);
                if (key.Length > 0)
                    rules[key] = value;
            }

            return rules;
        }

        if (reader.TokenType == JsonTokenType.StartArray)
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray)
                    return rules;

                using JsonDocument itemDoc = JsonDocument.ParseValue(ref reader);
                if (itemDoc.RootElement.ValueKind != JsonValueKind.Object)
                    continue;

                string? ruleName = null;
                string? ruleValue = null;

                foreach (JsonProperty prop in itemDoc.RootElement.EnumerateObject())
                {
                    if (prop.Name.Equals("name", StringComparison.OrdinalIgnoreCase) ||
                        prop.Name.Equals("key", StringComparison.OrdinalIgnoreCase))
                    {
                        ruleName = prop.Value.ValueKind == JsonValueKind.String
                            ? prop.Value.GetString()
                            : prop.Value.ToString();
                    }
                    else if (prop.Name.Equals("value", StringComparison.OrdinalIgnoreCase))
                    {
                        ruleValue = prop.Value.ValueKind == JsonValueKind.String
                            ? prop.Value.GetString()
                            : prop.Value.ToString();
                    }
                }

                if (!string.IsNullOrEmpty(ruleName))
                    rules[ruleName] = ruleValue ?? string.Empty;
            }

            return rules;
        }

        using (JsonDocument.ParseValue(ref reader))
        {
            return null;
        }
    }

    public override void Write(
        Utf8JsonWriter writer,
        Dictionary<string, string>? value,
        JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartObject();
        foreach (var kvp in value)
            writer.WriteString(kvp.Key, kvp.Value);
        writer.WriteEndObject();
    }

    private static string ReadScalarOrRawValue(ref Utf8JsonReader reader) =>
        reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString() ?? string.Empty,
            JsonTokenType.Null => string.Empty,
            JsonTokenType.True => "true",
            JsonTokenType.False => "false",
            _ => ReadViaDocument(ref reader)
        };

    private static string ReadViaDocument(ref Utf8JsonReader reader)
    {
        using JsonDocument doc = JsonDocument.ParseValue(ref reader);
        return doc.RootElement.ToString();
    }
}
