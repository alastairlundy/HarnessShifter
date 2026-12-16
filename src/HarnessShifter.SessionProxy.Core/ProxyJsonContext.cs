using System.Text.Json.Serialization;
using HarnessShifter.SessionIdManager.Core.Sessions;

namespace HarnessShifter.SessionProxy.Core;

/// <summary>Source-generated JSON for every type the proxy writes or reads.</summary>
[JsonSerializable(typeof(ProxyRegistryEntry))]
[JsonSerializable(typeof(List<ProxyRegistryEntry>))]
[JsonSerializable(typeof(ProxyHealthPayload))]
[JsonSerializable(typeof(ClassifyResponse))]
[JsonSerializable(typeof(ProxySettings))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
public sealed partial class ProxyJsonContext : JsonSerializerContext;
