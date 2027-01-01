using System.Text.Json.Serialization;

namespace ServiceDesk.Modules.AIAssistance.Application.Contracts;

/// <summary>
/// Provider profile được chọn tường minh bởi người dùng đã xác thực.
/// Giá trị này chỉ điều khiển bộ phân loại; không cấp quyền thực thi hành động trên ticket.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AiClassifierProfile
{
    Rule = 0,
    Ml = 1
}
