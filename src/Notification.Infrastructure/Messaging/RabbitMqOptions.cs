namespace Notification.Infrastructure.Messaging;

public class RabbitMqOptions
{
    public const string SectionName = "RabbitMQ";

    public string HostName { get; set; } = "localhost";

    public int Port { get; set; } = 5672;

    public string UserName { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string VirtualHost { get; set; } = "/";

    /// <summary>
    /// Fails fast at startup instead of looping on connection errors.
    /// </summary>
    public void EnsureValid()
    {
        if (string.IsNullOrWhiteSpace(HostName) ||
            string.IsNullOrWhiteSpace(UserName) ||
            string.IsNullOrWhiteSpace(Password) ||
            Port <= 0)
        {
            throw new InvalidOperationException(
                "RabbitMQ configuration is invalid.");
        }
    }
}
