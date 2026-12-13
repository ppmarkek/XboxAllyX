using System.Text.Json.Serialization;
using AllyFlow.Core.Contracts;
using AllyFlow.Core.Profiles;
using AllyFlow.Core.Sessions;

namespace AllyFlow.Core.Storage;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    UseStringEnumConverter = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(ProfileFile))]
[JsonSerializable(typeof(SessionJournal))]
internal sealed partial class AllyFlowJsonContext : JsonSerializerContext;
