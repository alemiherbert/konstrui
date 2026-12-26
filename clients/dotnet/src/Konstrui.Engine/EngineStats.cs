using System.Text.Json.Serialization;

namespace Konstrui.Engine;

/// <summary>What the engine measured for one request.</summary>
public sealed record EngineStats
{
    /// <summary>Time spent reading the request's JSON into the engine's types.</summary>
    [JsonPropertyName("parseMs")] public double ParseMs { get; init; }

    /// <summary>Time spent in the analysis itself.</summary>
    [JsonPropertyName("solveMs")] public double SolveMs { get; init; }

    /// <summary>Time spent writing the result's JSON.</summary>
    [JsonPropertyName("writeMs")] public double WriteMs { get; init; }

    /// <summary>The engine's resident memory after the request (Linux and Windows; null elsewhere).</summary>
    [JsonPropertyName("rssBytes")] public long? RssBytes { get; init; }

    /// <summary>The most resident memory the engine has used since it started.</summary>
    [JsonPropertyName("peakRssBytes")] public long? PeakRssBytes { get; init; }
}

/// <summary>Iteration and mode settings. Each analysis takes exactly the ones it needs.</summary>
public sealed record AnalysisOptions
{
    [JsonPropertyName("maxIter")] public int? MaxIter { get; init; }
    [JsonPropertyName("tolerance")] public double? Tolerance { get; init; }
    [JsonPropertyName("numModes")] public int? NumModes { get; init; }
    [JsonPropertyName("nIncrements")] public int? NIncrements { get; init; }
}

/// <summary>What <c>engine.info</c> reports.</summary>
public sealed record EngineInfo
{
    [JsonPropertyName("protocol")] public string Protocol { get; init; } = "";
    [JsonPropertyName("protocolVersion")] public int ProtocolVersion { get; init; }
    [JsonPropertyName("hostVersion")] public string HostVersion { get; init; } = "";
    [JsonPropertyName("engineVersion")] public string EngineVersion { get; init; } = "";
    [JsonPropertyName("engineCommit")] public string? EngineCommit { get; init; }
    [JsonPropertyName("units")] public Dictionary<string, string> Units { get; init; } = new();
    [JsonPropertyName("methods")] public List<string> Methods { get; init; } = new();
}
