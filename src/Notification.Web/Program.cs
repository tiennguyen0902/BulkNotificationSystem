using Notification.Web.Components;
using Notification.Web.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var apiBaseUrl = builder.Configuration["CampaignApi:BaseUrl"]
    ?? throw new InvalidOperationException(
        "CampaignApi:BaseUrl is missing.");

// Scoped => one HttpClient (and one signed-in session) per user circuit.
builder.Services.AddScoped(_ => new CampaignApiClient(new HttpClient
{
    BaseAddress = new Uri(apiBaseUrl.TrimEnd('/') + "/")
}));

// Restores that session after a page reload (see AppSession).
builder.Services.AddScoped<AppSession>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
