using System.Text.Json;

namespace CatClawVideo.Win.Services;

/// <summary>
/// 安全读取 JSON 数值。System.Text.Json 的 <c>TryGetInt32/TryGetDouble</c> 只在「是数字但溢出」时
/// 返回 false；遇到字符串/布尔会直接抛 InvalidOperationException
/// （The requested operation requires an element of type 'Number'…）。
/// 订阅源里经常出现 <c>"type": "1"</c> 这种数字字符串（132130.xyz 的 parses[0] 就是），
/// 所以统一走这里：数字、数字字符串、布尔都能读，其它类型返回 false 不抛异常。
/// </summary>
internal static class JsonNum
{
    public static bool TryGetInt32(JsonElement node, out int value)
    {
        value = 0;
        switch (node.ValueKind)
        {
            case JsonValueKind.Number:
                return node.TryGetInt32(out value);
            case JsonValueKind.String:
                return int.TryParse((node.GetString() ?? "").Trim(), out value);
            case JsonValueKind.True:
                value = 1;
                return true;
            case JsonValueKind.False:
                value = 0;
                return true;
            default:
                return false;
        }
    }

    public static bool TryGetDouble(JsonElement node, out double value)
    {
        value = 0;
        switch (node.ValueKind)
        {
            case JsonValueKind.Number:
                return node.TryGetDouble(out value);
            case JsonValueKind.String:
                return double.TryParse((node.GetString() ?? "").Trim(),
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out value);
            default:
                return false;
        }
    }
}
