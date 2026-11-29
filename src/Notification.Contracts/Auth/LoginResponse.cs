namespace Notification.Contracts.Auth;

public record LoginResponse(
    string AccessToken,
    string TokenType,
    DateTime ExpiresAt,
    Guid UserId,
    Guid? EmployeeId,
    string FullName,
    string Email,
    string[] Roles
);
