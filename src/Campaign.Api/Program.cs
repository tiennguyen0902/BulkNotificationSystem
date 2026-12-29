using Campaign.Api.BackgroundServices;
using Notification.Infrastructure.Messaging;
using Campaign.Api.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Notification.Infrastructure.Data;
using Notification.Infrastructure.Data.Seed;
using Notification.Infrastructure.Identity;
using Campaign.Api.Extensions;
using Campaign.Api.Endpoints;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration
    .GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException(
        "Database connection string is missing.");

builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseNpgsql(connectionString);
});

builder.Services.AddAppAuthentication(
    builder.Configuration);

builder.Services.AddScoped<CampaignService>();

builder.Services.AddScoped<CampaignStartService>();

builder.Services.AddScoped<CampaignRetryService>();

builder.Services.AddScoped<EmployeeNotificationService>();

var rabbitMqOptions = builder.Configuration
    .GetSection(RabbitMqOptions.SectionName)
    .Get<RabbitMqOptions>()
    ?? throw new InvalidOperationException(
        "RabbitMQ configuration is missing.");

rabbitMqOptions.EnsureValid();

builder.Services.AddSingleton(rabbitMqOptions);

builder.Services.AddSingleton<
    INotificationPublisher,
    RabbitMqPublisher>();

builder.Services.AddHostedService<
    NotificationDispatchService>();

builder.Services.AddHostedService<
    DeliveryRecoveryService>();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

// Database initialization (migrate + seed), controlled by configuration
var initDatabase = app.Configuration.GetValue("Database:InitializeOnStartup", app.Environment.IsDevelopment());
if (initDatabase)
{
    using var scope = app.Services.CreateScope();

    var db = scope.ServiceProvider
        .GetRequiredService<AppDbContext>();

    var userManager = scope.ServiceProvider
        .GetRequiredService<UserManager<ApplicationUser>>();

    var roleManager = scope.ServiceProvider
        .GetRequiredService<RoleManager<IdentityRole<Guid>>>();

    var adminPassword = app.Configuration["Seed:AdminPassword"]
        ?? throw new InvalidOperationException(
            "Missing admin seed password.");

    var employeePassword =
        app.Configuration["Seed:EmployeePassword"]
        ?? throw new InvalidOperationException(
            "Missing employee seed password.");

    // Several API instances may start at the same time. A PostgreSQL
    // advisory lock lets exactly one of them migrate and seed; the
    // others wait here and then find everything already in place.
    // The lock belongs to the connection, so keep one connection open
    // for the whole block.
    const long initLockKey = 7_211_001;

    await db.Database.OpenConnectionAsync();

    try
    {
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_lock({initLockKey})");

        try
        {
            await db.Database.MigrateAsync();

            await DbSeeder.SeedAsync(db);

            await IdentitySeeder.SeedAsync(
                userManager,
                roleManager,
                db,
                adminPassword,
                employeePassword);
        }
        finally
        {
            try
            {
                await db.Database.ExecuteSqlAsync(
                    $"SELECT pg_advisory_unlock({initLockKey})");
            }
            catch (Exception ex)
            {
                // The lock dies with the database session anyway.
                app.Logger.LogWarning(ex,
                    "Could not release the database init lock.");
            }
        }
    }
    finally
    {
        await db.Database.CloseConnectionAsync();
    }

    app.Logger.LogInformation(
        "Database and Identity seeding completed.");
}

app.MapGet("/", () => Results.Ok(new
{
    Service = "Campaign API",
    Version = "1.0.0",
    Status = "Running"
}));

app.MapGet("/health", () => Results.Ok(new
{
    Status = "Healthy",
    Timestamp = DateTime.UtcNow
}));

app.MapGet("/health/database", async (AppDbContext db) =>
{
    var connected = await db.Database.CanConnectAsync();

    if (!connected)
    {
        return Results.Problem(
            title: "Database connection failed",
            statusCode: 503);
    }

    return Results.Ok(new
    {
        Status = "Healthy",
        Database = "PostgreSQL",
        Connected = true,
        Timestamp = DateTime.UtcNow
    });
});

app.MapAuthEndpoints();

app.MapGet("/departments", async (AppDbContext db) =>
{
    var departments = await db.Departments
        .AsNoTracking()
        .OrderBy(x => x.Name)
        .Select(x => new
        {
            x.Id,
            x.Name,
            x.Description,
            EmployeeCount = x.Employees.Count()
        })
        .ToListAsync();

    return Results.Ok(departments);
})
.RequireAuthorization("AdminOnly");

app.MapGet("/employees", async (
    AppDbContext db,
    Guid? departmentId) =>
{
    var query = db.Employees
        .AsNoTracking()
        .AsQueryable();

    if (departmentId.HasValue)
    {
        query = query.Where(
            x => x.DepartmentId == departmentId.Value);
    }

    var employees = await query
        .OrderBy(x => x.EmployeeCode)
        .Select(x => new
        {
            x.Id,
            x.EmployeeCode,
            x.FullName,
            x.Email,
            x.DepartmentId,
            DepartmentName = x.Department.Name,
            x.IsActive
        })
        .ToListAsync();

    return Results.Ok(employees);
})
.RequireAuthorization("AdminOnly");

app.MapCampaignEndpoints();

app.MapMyNotificationEndpoints();

app.Run();


