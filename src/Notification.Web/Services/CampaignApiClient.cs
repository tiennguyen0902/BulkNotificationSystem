using System.Net;
using System.Net.Http.Headers;
using Notification.Contracts.Auth;
using Notification.Contracts.Campaigns;

namespace Notification.Web.Services;

public record DepartmentItem(Guid Id, string Name, int EmployeeCount);

public record ApiResult<T>(T? Value, string? Error)
{
    public bool Ok => Error is null;
}

/// <summary>Scoped per Blazor circuit: also holds the signed-in session.</summary>
public sealed class CampaignApiClient(HttpClient http)
{
    public LoginResponse? Session { get; private set; }
    public bool IsAuthenticated =>
        Session is not null && Session.ExpiresAt > DateTime.UtcNow;

    public async Task<string?> LoginAsync(string email, string password)
    {
        try
        {
            var res = await http.PostAsJsonAsync("auth/login",
                new LoginRequest(email, password));
            if (!res.IsSuccessStatusCode)
                return "Sai email hoặc mật khẩu.";

            Session = await res.Content.ReadFromJsonAsync<LoginResponse>();
            http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", Session!.AccessToken);
            return Session.Roles.Contains("Admin")
                ? null : "Tài khoản không có quyền Admin.";
        }
        catch (HttpRequestException)
        {
            return "Không kết nối được Campaign API.";
        }
    }

    public void Logout()
    {
        Session = null;
        http.DefaultRequestHeaders.Authorization = null;
    }

    public Task<ApiResult<List<CampaignResponse>>> GetCampaignsAsync() =>
        SendAsync<List<CampaignResponse>>(HttpMethod.Get, "campaigns");

    public Task<ApiResult<CampaignDetailResponse>> GetCampaignAsync(Guid id) =>
        SendAsync<CampaignDetailResponse>(HttpMethod.Get, $"campaigns/{id}");

    public Task<ApiResult<List<DeliveryResponse>>> GetDeliveriesAsync(Guid id) =>
        SendAsync<List<DeliveryResponse>>(HttpMethod.Get, $"campaigns/{id}/deliveries");

    public Task<ApiResult<List<DepartmentItem>>> GetDepartmentsAsync() =>
        SendAsync<List<DepartmentItem>>(HttpMethod.Get, "departments");

    public Task<ApiResult<CampaignResponse>> CreateAsync(CreateCampaignRequest r) =>
        SendAsync<CampaignResponse>(HttpMethod.Post, "campaigns", r);

    public Task<ApiResult<StartCampaignResponse>> StartAsync(Guid id) =>
        SendAsync<StartCampaignResponse>(HttpMethod.Post, $"campaigns/{id}/start");

    public Task<ApiResult<RetryFailedResponse>> RetryFailedAsync(Guid id) =>
        SendAsync<RetryFailedResponse>(HttpMethod.Post, $"campaigns/{id}/retry-failed");

    private async Task<ApiResult<T>> SendAsync<T>(
        HttpMethod method, string url, object? body = null)
    {
        try
        {
            using var req = new HttpRequestMessage(method, url);
            if (body is not null)
                req.Content = JsonContent.Create(body);

            using var res = await http.SendAsync(req);

            if (res.StatusCode == HttpStatusCode.Unauthorized)
            {
                Logout();
                return new(default, "Phiên đăng nhập đã hết hạn.");
            }
            if (!res.IsSuccessStatusCode)
            {
                var text = await res.Content.ReadAsStringAsync();
                return new(default, $"{(int)res.StatusCode}: {text}");
            }
            return new(await res.Content.ReadFromJsonAsync<T>(), null);
        }
        catch (HttpRequestException ex)
        {
            return new(default, $"Không kết nối được Campaign API ({ex.Message}).");
        }
    }
}
