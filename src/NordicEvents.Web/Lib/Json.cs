using System.Text.Json;
using System.Text.Json.Serialization;
using NordicEvents.Web.Data;

namespace NordicEvents.Web.Lib;

// JSON in the same shape as the Node app: camelCase names, enums as their database spelling ("POST_EVENT"),
// numbers stored as Decimal may arrive as strings ("900000.00").
public static class Json
{
    public static readonly JsonSerializerOptions Options = Make();

    private static JsonSerializerOptions Make()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web) { NumberHandling = JsonNumberHandling.AllowReadingFromString };
        o.Converters.Add(new JsonStringEnumConverter(new UpperSnakePolicy(), allowIntegerValues: false));
        return o;
    }

    private sealed class UpperSnakePolicy : JsonNamingPolicy
    {
        private static readonly UpperSnakeNameTranslator T = new();
        public override string ConvertName(string name) => T.TranslateMemberName(name);
    }
}
