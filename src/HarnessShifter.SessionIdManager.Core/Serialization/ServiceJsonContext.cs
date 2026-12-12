using System.Text.Json.Serialization;

namespace HarnessShifter.SessionIdManager.Core.Serialization;

/// <summary>
/// Source-generated metadata for the strings the canonical message builder
/// writes as JSON. It replaces the reflection-based serializer overload that
/// AOT and trimming cannot support.
/// </summary>
[JsonSerializable(typeof(string))]
internal sealed partial class ServiceJsonContext : JsonSerializerContext;
