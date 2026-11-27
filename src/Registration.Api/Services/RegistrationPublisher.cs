using System.Text.Json;
using RabbitMQ.Client;
using Registration.Api.Models;

namespace Registration.Api.Services;

public sealed class RegistrationPublisher : IDisposable
{
    private readonly IConnection _connection;
    private readonly IModel _channel;
    private readonly object _publishLock = new();

    public RegistrationPublisher(IConfiguration configuration)
    {
        var factory = new ConnectionFactory
        {
            Uri = new Uri(configuration["RabbitMq:Connection"] ?? "amqp://guest:guest@localhost:5672"),
            DispatchConsumersAsync = true
        };
        _connection = factory.CreateConnection();
        _channel = _connection.CreateModel();
        _channel.QueueDeclare("registrations", durable: true, exclusive: false, autoDelete: false);
        _channel.ConfirmSelect();
    }

    public Task PublishAsync(RegistrationMessage registration)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(registration);
        lock (_publishLock)
        {
            var properties = _channel.CreateBasicProperties();
            properties.Persistent = true;
            properties.MessageId = registration.Id.ToString("N");
            _channel.BasicPublish("", "registrations", properties, body);
            _channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
        }
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _channel.Dispose();
        _connection.Dispose();
    }
}
