using System.Text.Json.Serialization;

namespace OpenFeature.Providers.Ofrep.Models;

/// <summary>
/// The part of an OFREP bulk evaluation response that advertises event streams.
/// </summary>
internal sealed class OfrepBulkEvaluationResponse
{
    [JsonPropertyName("eventStreams")]
    public List<OfrepEventStream>? EventStreams { get; set; }
}

internal sealed class OfrepEventStream
{
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("endpoint")]
    public OfrepEventEndpoint? Endpoint { get; set; }

    [JsonPropertyName("inactivityDelaySec")]
    public int? InactivityDelaySec { get; set; }
}

internal sealed class OfrepEventEndpoint
{
    [JsonPropertyName("origin")]
    public string? Origin { get; set; }

    [JsonPropertyName("requestUri")]
    public string? RequestUri { get; set; }
}
