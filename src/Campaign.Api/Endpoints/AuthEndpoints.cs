using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Notification.Contracts.Auth;
using Notification.Infrastructure.Identity;
using Campaign.Api.Services;

namespace Campaign.Api.Endpoints;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(
        this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth");

        group.MapPost("/login", LoginAsync)
            .AllowAnonymous();

        group.MapGet("/me", GetCurrentUserAsync)
            .RequireAuthorization();

        return app;
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request,
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        JwtTokenService tokenService)
    {
        if (string.IsNullOrWhiteSpace(request.Email) ||
            string.IsNullOrWhiteSpace(request.Password))
        {
            return Results.BadRequest(new
            {
                Message = "Email and password are required."
            });
        }

        var user = await userManager.FindByEmailAsync(
            request.Email.Trim());

        if (user is null || !user.IsActive)
        {
            return Results.Unauthorized();
        }

        var result = await signInManager.CheckPasswordSignInAsync(
            user,
            request.Password,
            lockoutOnFailure: true);

        if (!result.Succeeded)
        {
            return Results.Unauthorized();
        }

        var roles = await userManager.GetRolesAsync(user);

        var token = tokenService.GenerateToken(user, roles);

        return Results.Ok(new LoginResponse(
            AccessToken: token.Token,
            TokenType: "Bearer",
            ExpiresAt: token.ExpiresAt,
            UserId: user.Id,
            EmployeeId: user.EmployeeId,
            FullName: user.FullName,
            Email: user.Email ?? string.Empty,
            Roles: roles.ToArray()
        ));
    }

    private static async Task<IResult> GetCurrentUserAsync(
        ClaimsPrincipal principal,
        UserManager<ApplicationUser> userManager)
    {
        var userId = principal.FindFirstValue(
            ClaimTypes.NameIdentifier);

        if (string.IsNullOrWhiteSpace(userId))
        {
            return Results.Unauthorized();
        }

        var user = await userManager.FindByIdAsync(userId);

        if (user is null || !user.IsActive)
        {
            return Results.Unauthorized();
        }

        var roles = await userManager.GetRolesAsync(user);

        return Results.Ok(new
        {
            user.Id,
            user.EmployeeId,
            user.FullName,
            user.Email,
            Roles = roles
        });
    }
}
