using System.Text.Json.Serialization;
using HarnessShifter.SessionIdManager.Core.Sessions;
using HarnessShifter.SessionIdManager.Endpoints;

namespace HarnessShifter.SessionIdManager.Serialization;

/// <summary>
/// Source-generated metadata for every HTTP response the host writes. A Native
/// AOT publish has no reflection-based JSON serializer, so the host registers
/// this context on its HTTP JSON options at startup.
/// </summary>
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(ClassifyResponse))]
[JsonSerializable(typeof(List<ChainEntryResponse>))]
[JsonSerializable(typeof(MetadataResponse))]
internal sealed partial class HostJsonContext : JsonSerializerContext;
