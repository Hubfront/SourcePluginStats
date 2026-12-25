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
    /// <summary>
    /// Server address in <c>IP:Port</c> (or bracketed IPv6) notation; null on Master Server / transport errors.
    /// </summary>
    [JsonPropertyName("server")]
    public string? Server { get; set; }

    /// <summary>
    /// Valve AppID under which the Master Server listed this endpoint.
    /// </summary>
    [JsonPropertyName("appid")]
    public int? AppId { get; set; }

    /// <summary>
    /// Parsed <c>A2S_INFO</c> metadata when info queries succeeded and <c>--no-info</c> was not specified.
    /// </summary>
    [JsonPropertyName("info")]
    public BlasterServerInfo? Info { get; set; }

    /// <summary>
    /// Error message recorded specifically during the <c>A2S_INFO</c> query attempt, if it failed.
    /// </summary>
    [JsonPropertyName("info_error")]
    public string? InfoError { get; set; }

    /// <summary>
    /// Error message recorded specifically during the <c>A2S_RULES</c> query attempt (e.g. UDP timeout).
    /// </summary>
    [JsonPropertyName("rules_error")]
    public string? RulesError { get; set; }

    /// <summary>
    /// General endpoint or Master Server transport error when the query failed as a whole.
    /// </summary>
    [JsonPropertyName("error")]
    public string? Error { get; set; }

    /// <summary>
    /// Number of <c>A2S_RULES</c> entries reported by <c>blaster.net</c>; used to detect slim dumps lacking the full rules payload.
    /// </summary>
    [JsonPropertyName("rules_count")]
    public int? RulesCount { get; set; }

    /// <summary>
    /// Public server ConVars (<c>FCVAR_NOTIFY</c>) returned by <c>A2S_RULES</c>, keyed case-insensitively by ConVar name.
    /// </summary>
    [JsonPropertyName("rules")]
    [JsonConverter(typeof(FlexibleRulesJsonConverter))]
    public Dictionary<string, string>? Rules { get; set; }

    /// <summary>
    /// Indicates whether deserialization populated at least one known <c>blaster.net</c> property.
    /// Used by the streaming parser to distinguish a complete single-line NDJSON entry from an arbitrary JSON object.
    /// </summary>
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

/// <summary>
/// Represents the <c>A2S_INFO</c> server metadata payload embedded inside a <see cref="BlasterServerEntry"/>.
/// </summary>
public sealed class BlasterServerInfo
{
    /// <summary>A2S protocol revision reported by the server.</summary>
    [JsonPropertyName("protocol")]
    public int? Protocol { get; set; }

    /// <summary>Public server hostname displayed in the Steam server browser.</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Currently loaded map name.</summary>
    [JsonPropertyName("map")]
    public string? Map { get; set; }

    /// <summary>Game directory / mod folder name (e.g. <c>left4dead2</c>, <c>tf</c>, <c>cstrike</c>).</summary>
    [JsonPropertyName("folder")]
    public string? Folder { get; set; }

    /// <summary>Game or modification description reported by the server.</summary>
    [JsonPropertyName("game")]
    public string? Game { get; set; }

    /// <summary>Application ID reported in <c>A2S_INFO</c> (including extended 64-bit GameID/AppID when present).</summary>
    [JsonPropertyName("appid")]
    public int? AppId { get; set; }

    /// <summary>Current player count reported by the server.</summary>
    [JsonPropertyName("players")]
    public int? Players { get; set; }

    /// <summary>Maximum player slot count configured on the server.</summary>
    [JsonPropertyName("max_players")]
    public int? MaxPlayers { get; set; }

    /// <summary>Number of bot slots currently active on the server.</summary>
    [JsonPropertyName("bots")]
    public int? Bots { get; set; }

    /// <summary>Single-character server type code (<c>d</c> = dedicated, <c>l</c> = listen, <c>p</c> = SourceTV/HLTV).</summary>
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    /// <summary>Single-character host OS code (<c>l</c> = Linux, <c>w</c> = Windows, <c>m</c>/<c>o</c> = macOS).</summary>
    [JsonPropertyName("os")]
    public string? Os { get; set; }

    /// <summary>Password visibility flag (<c>0</c> = public, <c>1</c> = password-protected).</summary>
    [JsonPropertyName("visibility")]
    public int? Visibility { get; set; }

    /// <summary>Valve Anti-Cheat status flag (<c>0</c> = unsecured, <c>1</c> = VAC-secured).</summary>
    [JsonPropertyName("vac")]
    public int? Vac { get; set; }

    /// <summary>Engine / game build version string from the Extra Data Flag (EDF) payload.</summary>
    [JsonPropertyName("version")]
    public string? Version { get; set; }
}

/// <summary>
/// Deserializes "rules" whether formatted as a JSON object {"cvar": "value"}
/// or as a JSON array [{"name": "cvar", "value": "value"}].
/// </summary>
public sealed class FlexibleRulesJsonConverter : JsonConverter<Dictionary<string, string>?>
{
    /// <summary>
    /// Reads an <c>A2S_RULES</c> JSON token into a case-insensitive ConVar dictionary.
    /// </summary>
    public override Dictionary<string, string>? Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;

        // Source and GoldSrc ConVar names are case-insensitive, so normalize lookups upfront.
        var rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Format A: Standard blaster.net key/value object ({ "sm_cvar": "1", ... }).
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

        // Format B: Array-of-objects representation ([ { "name": "sm_cvar", "value": "1" }, ... ])
        // emitted by older or alternative A2S dump tools.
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

                // Accept either "name" or "key" for the ConVar identifier, coercing non-string values cleanly.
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

        // Advance the reader past any unexpected token so outer stream parsing stays aligned.
        using (JsonDocument.ParseValue(ref reader))
        {
            return null;
        }
    }

    /// <summary>
    /// Serializes the rules dictionary back as a standard JSON object.
    /// </summary>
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

    /// <summary>
    /// Converts scalar JSON rule values (strings, booleans, numbers, or nested tokens) to their string form.
    /// </summary>
    private static string ReadScalarOrRawValue(ref Utf8JsonReader reader) =>
        reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString() ?? string.Empty,
            JsonTokenType.Null => string.Empty,
            JsonTokenType.True => "true",
            JsonTokenType.False => "false",
            _ => ReadViaDocument(ref reader)
        };

    /// <summary>
    /// Consumes non-string tokens (numbers or nested values) via <see cref="JsonDocument"/> and returns their raw text.
    /// </summary>
    private static string ReadViaDocument(ref Utf8JsonReader reader)
    {
        using JsonDocument doc = JsonDocument.ParseValue(ref reader);
        return doc.RootElement.ToString();
    }
}
