using System.Text.Json.Serialization;
using Konstrui.Engine.Model;

namespace Konstrui.Engine;

/// <summary>Source-generated JSON contracts for the client's own types (fast, no reflection).</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.Strict)]
[JsonSerializable(typeof(EngineStats))]
[JsonSerializable(typeof(EngineInfo))]
[JsonSerializable(typeof(FrameModel3D))]
[JsonSerializable(typeof(ModalInput3D))]
[JsonSerializable(typeof(LinearResults3D))]
[JsonSerializable(typeof(BucklingResults3D))]
[JsonSerializable(typeof(ModalResults3D))]
[JsonSerializable(typeof(PDeltaResults3D))]
public sealed partial class EngineJson : JsonSerializerContext
{
}
