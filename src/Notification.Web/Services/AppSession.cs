using System.Globalization;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Microsoft.JSInterop;
using Notification.Contracts.Auth;

namespace Notification.Web.Services;

/// <summary>
/// Keeps the signed-in session alive across page reloads.
///
/// The session lives in the browser's sessionStorage (encrypted by the
/// server), so it survives F5 but is separate per browser tab: an admin
/// and an employee can be signed in side by side in two tabs.
/// </summary>
public sealed class AppSession(
    CampaignApiClient api,
    ProtectedSessionStorage storage,
    IJSRuntime js)
{
    private const string StorageKey = "bulk-notification.session";

    /// <summary>True once the saved session has been looked up.</summary>
    public bool Ready { get; private set; }

    /// <summary>Minutes to add to UTC to get the browser's local time.</summary>
    public int UtcOffsetMinutes { get; private set; }

    /// <summary>
    /// Needs JavaScript, so call it from OnAfterRenderAsync.
    /// </summary>
    public async Task RestoreAsync()
    {
        if (Ready)
            return;

        try
        {
            // getTimezoneOffset() is "UTC minus local", hence the sign.
            UtcOffsetMinutes =
                -await js.InvokeAsync<int>("appTimezoneOffsetMinutes");
        }
        catch (JSException)
        {
            UtcOffsetMinutes = 0;
        }

        try
        {
            var saved = await storage.GetAsync<LoginResponse>(StorageKey);

            if (saved.Success &&
                saved.Value is { } session &&
                session.ExpiresAt > DateTime.UtcNow)
            {
                api.SetSession(session);
            }
            else if (saved.Success)
            {
                await storage.DeleteAsync(StorageKey);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unreadable value (for example the server was restarted
            // and its encryption keys changed): start signed out.
            await ForgetAsync();
        }

        Ready = true;
    }

    public async Task<string?> LoginAsync(string email, string password)
    {
        var error = await api.LoginAsync(email, password);

        if (error is null)
            await storage.SetAsync(StorageKey, api.Session!);

        return error;
    }

    public async Task LogoutAsync()
    {
        api.Logout();
        await ForgetAsync();
    }

    /// <summary>Formats a UTC time in the browser's time zone.</summary>
    public string Local(DateTime? utc, string format = "dd/MM/yyyy HH:mm")
    {
        return utc is null
            ? string.Empty
            : utc.Value.AddMinutes(UtcOffsetMinutes)
                .ToString(format, CultureInfo.InvariantCulture);
    }

    private async Task ForgetAsync()
    {
        try
        {
            await storage.DeleteAsync(StorageKey);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Browser already gone; nothing left to clear.
        }
    }
}
