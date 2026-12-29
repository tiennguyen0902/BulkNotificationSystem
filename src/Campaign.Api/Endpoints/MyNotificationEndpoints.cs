using System.Security.Claims;
using Campaign.Api.Services;

namespace Campaign.Api.Endpoints;

/// <summary>
/// Endpoints for the signed-in employee ("me"). The employee is always
/// taken from the token, never from the request, so nobody can read or
/// confirm somebody else's notifications.
/// </summary>
public static class MyNotificationEndpoints
{
    public static IEndpointRouteBuilder MapMyNotificationEndpoints(
        this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/me/notifications")
            .RequireAuthorization("EmployeeOnly");

        group.MapGet("/", GetInboxAsync);

        group.MapPost("/{id:guid}/read", MarkReadAsync);

        group.MapPost("/{id:guid}/acknowledge", AcknowledgeAsync);

        return app;
    }

    private static async Task<IResult> GetInboxAsync(
        ClaimsPrincipal user,
        EmployeeNotificationService service,
        CancellationToken ct,
        int page = 1,
        int pageSize = 20,
        bool unreadOnly = false)
    {
        if (!TryGetEmployeeId(user, out var employeeId))
            return Results.Forbid();

        return Results.Ok(await service.GetInboxAsync(
            employeeId, page, pageSize, unreadOnly, ct));
    }

    private static async Task<IResult> MarkReadAsync(
        Guid id,
        ClaimsPrincipal user,
        EmployeeNotificationService service,
        CancellationToken ct)
    {
        if (!TryGetEmployeeId(user, out var employeeId))
            return Results.Forbid();

        var notification =
            await service.MarkReadAsync(employeeId, id, ct);

        return notification is null
            ? Results.NotFound()
            : Results.Ok(notification);
    }

    private static async Task<IResult> AcknowledgeAsync(
        Guid id,
        ClaimsPrincipal user,
        EmployeeNotificationService service,
        CancellationToken ct)
    {
        if (!TryGetEmployeeId(user, out var employeeId))
            return Results.Forbid();

        var notification =
            await service.AcknowledgeAsync(employeeId, id, ct);

        return notification is null
            ? Results.NotFound()
            : Results.Ok(notification);
    }

    private static bool TryGetEmployeeId(
        ClaimsPrincipal user, out Guid employeeId) =>
        Guid.TryParse(
            user.FindFirstValue("employeeId"), out employeeId);
}
