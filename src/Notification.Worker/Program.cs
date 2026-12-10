using Microsoft.EntityFrameworkCore;
using Notification.Infrastructure.Data;
using Notification.Infrastructure.Messaging;
using Notification.Worker;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration
    .GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException(
        "Database connection string is missing.");

builder.Services.AddDbContext<AppDbContext>(
    options => options.UseNpgsql(connectionString));

var rabbitMqOptions = builder.Configuration
    .GetSection(RabbitMqOptions.SectionName)
    .Get<RabbitMqOptions>()
    ?? throw new InvalidOperationException(
        "RabbitMQ configuration is missing.");

builder.Services.AddSingleton(rabbitMqOptions);
builder.Services.AddScoped<DeliveryProcessor>();
builder.Services.AddHostedService<NotificationConsumer>();

builder.Build().Run();
