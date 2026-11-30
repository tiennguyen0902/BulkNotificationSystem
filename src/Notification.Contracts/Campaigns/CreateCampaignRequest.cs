namespace Notification.Contracts.Campaigns;

public record CreateCampaignRequest(
    string Title,
    string Content,
    string RecipientType,
    Guid[]? DepartmentIds,
    Guid[]? EmployeeIds
);
