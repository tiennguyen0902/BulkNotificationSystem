using Campaign.Api.Services;
using Notification.Contracts.Campaigns;

namespace Campaign.Api.Endpoints;

public static class CampaignEndpoints
{
    public static IEndpointRouteBuilder MapCampaignEndpoints(
        this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/campaigns")
            .RequireAuthorization("AdminOnly");

        group.MapPost("/", CreateAsync);

        group.MapGet("/", GetAllAsync);

        group.MapGet("/{id:guid}", GetByIdAsync);

        group.MapGet("/{id:guid}/statistics",
            GetStatisticsAsync);

        group.MapGet("/{id:guid}/deliveries",
            GetDeliveriesAsync);

        return app;
    }

    private static async Task<IResult> CreateAsync(
        CreateCampaignRequest request,
        CampaignService service,
        ILogger<CampaignService> logger,
        CancellationToken ct)
    {
        try
        {
            var campaign = await service.CreateAsync(request, ct);

            logger.LogInformation(
                "Campaign {CampaignId} created with {Count} recipients",
                campaign.Id,
                campaign.TotalRecipients);

            return Results.Created(
                $"/campaigns/{campaign.Id}",
                campaign);
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new
            {
                Message = ex.Message
            });
        }
    }

    private static async Task<IResult> GetAllAsync(
        CampaignService service,
        CancellationToken ct)
    {
        return Results.Ok(
            await service.GetAllAsync(ct));
    }

    private static async Task<IResult> GetByIdAsync(
        Guid id,
        CampaignService service,
        CancellationToken ct)
    {
        var campaign = await service.GetByIdAsync(id, ct);

        return campaign is null
            ? Results.NotFound()
            : Results.Ok(campaign);
    }

    private static async Task<IResult> GetStatisticsAsync(
        Guid id,
        CampaignService service,
        CancellationToken ct)
    {
        var statistics = await service.GetStatisticsAsync(id, ct);

        return statistics is null
            ? Results.NotFound()
            : Results.Ok(statistics);
    }

    private static async Task<IResult> GetDeliveriesAsync(
        Guid id,
        CampaignService service,
        CancellationToken ct)
    {
        var deliveries = await service.GetDeliveriesAsync(id, ct);

        return deliveries is null
            ? Results.NotFound()
            : Results.Ok(deliveries);
    }
}
