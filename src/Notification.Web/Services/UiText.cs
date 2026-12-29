namespace Notification.Web.Services;

/// <summary>Vietnamese labels and badge colours for API status values.</summary>
public static class UiText
{
    public static string CampaignStatus(string status) => status switch
    {
        "Draft" => "Nháp",
        "Running" => "Đang gửi",
        "Completed" => "Hoàn tất",
        "CompletedWithFailures" => "Hoàn tất (có lỗi)",
        _ => status
    };

    public static string CampaignBadge(string status) => status switch
    {
        "Running" => "bg-primary",
        "Completed" => "bg-success",
        "CompletedWithFailures" => "bg-warning text-dark",
        _ => "bg-secondary"
    };

    public static string DeliveryStatus(string status) => status switch
    {
        "Pending" => "Chờ gửi",
        "Processing" => "Đang gửi",
        "Sent" => "Đã gửi",
        "Failed" => "Lỗi",
        _ => status
    };

    public static string DeliveryBadge(string status) => status switch
    {
        "Processing" => "bg-primary",
        "Sent" => "bg-success",
        "Failed" => "bg-danger",
        _ => "bg-secondary"
    };
}
