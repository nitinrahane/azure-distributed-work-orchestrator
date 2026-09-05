using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orchestrator.Infrastructure;

internal static class Serialization
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };
}
