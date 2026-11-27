using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using Registration.Api.Data;
using Registration.Api.Models;
using StackExchange.Redis;

namespace Registration.Api.Services;

public sealed class RegistrationWorker(
    IServiceScopeFactory scopeFactory,
    IConnectionMultiplexer redis,
    IConfiguration configuration,
    ILogger<RegistrationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var factory = new ConnectionFactory
        {
            Uri = new Uri(configuration["RabbitMq:Connection"] ?? "amqp://guest:guest@localhost:5672"),
            DispatchConsumersAsync = true
        };
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var connection = factory.CreateConnection();
                using var channel = connection.CreateModel();
                channel.QueueDeclare("registrations", durable: true, exclusive: false, autoDelete: false);
                channel.BasicQos(0, 8, global: false);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.Received += async (_, delivery) =>
                {
                    try
                    {
                        var message = JsonSerializer.Deserialize<RegistrationMessage>(delivery.Body.Span)
                            ?? throw new JsonException("Registration message was empty.");
                        await PersistAsync(message, stoppingToken);
                        await redis.GetDatabase().StringSetAsync(
                            $"registration:status:{message.Id:N}", "completed", TimeSpan.FromDays(1));
                        channel.BasicAck(delivery.DeliveryTag, multiple: false);
                    }
                    catch (Exception exception)
                    {
                        logger.LogError(exception, "Failed to process registration message.");
                        await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                        channel.BasicNack(delivery.DeliveryTag, multiple: false, requeue: true);
                    }
                };

                channel.BasicConsume("registrations", autoAck: false, consumer);
                while (!stoppingToken.IsCancellationRequested && connection.IsOpen && channel.IsOpen)
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (BrokerUnreachableException exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "RabbitMQ is unavailable; retrying worker connection.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            if (!stoppingToken.IsCancellationRequested)
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task PersistAsync(RegistrationMessage message, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RegistrationDbContext>();
        var exists = await db.Registrations.AnyAsync(item => item.Id == message.Id, cancellationToken);
        if (exists)
            return;

        db.Registrations.Add(new RegistrationEntity
        {
            Id = message.Id,
            EventId = message.EventId,
            FullName = message.FullName,
            Email = message.Email,
            CreatedAtUtc = message.CreatedAt.UtcDateTime
        });
        await db.SaveChangesAsync(cancellationToken);
    }
}
