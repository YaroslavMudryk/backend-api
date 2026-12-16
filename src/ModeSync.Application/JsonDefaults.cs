using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModeSync.Application;

/// <summary>JSON, що зберігається в БД (аудит, журнал безпеки): snake_case полів і переліків, як в API.</summary>
public static class JsonDefaults
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper) },
    };
}
