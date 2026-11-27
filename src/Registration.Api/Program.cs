using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Registration.Api;
using Registration.Api.Data;
using Registration.Api.Models;
using Registration.Api.Services;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("MySql")
    ?? throw new InvalidOperationException("ConnectionStrings:MySql is required.");
var redisConnection = builder.Configuration["Redis:Connection"]
    ?? throw new InvalidOperationException("Redis:Connection is required.");

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    foreach (var proxy in builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [])
        options.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));

    if (builder.Environment.IsDevelopment())
    {
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
    }
});

builder.Services.AddDbContext<RegistrationDbContext>(options =>
    options.UseMySql(
        connectionString,
        new MySqlServerVersion(new Version(8, 0, 36)),
        mysql => mysql.EnableRetryOnFailure()));
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(redisConnection));
builder.Services.AddSingleton<WaitingRoomService>();
builder.Services.AddSingleton<RegistrationPublisher>();
builder.Services.AddHostedService<RegistrationWorker>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { error = "Se alcanzó el límite temporal de solicitudes. Intenta de nuevo en un momento." },
            cancellationToken);
    };
    options.AddPolicy("ingestion", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue("RateLimiting:IngestionPermitLimit", 1000),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("waiting-room-entry", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = builder.Configuration.GetValue("RateLimiting:WaitingRoomPermitLimit", 30),
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var app = builder.Build();
app.UseForwardedHeaders();
app.UseRateLimiter();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<RegistrationDbContext>();
    await db.Database.EnsureCreatedAsync();
}

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/api/waiting-room", async (WaitingRoomService waitingRoom) =>
{
    var ticket = Guid.NewGuid().ToString("N");
    var position = await waitingRoom.JoinAsync(ticket);
    return Results.Accepted($"/api/waiting-room/{ticket}", new { ticket, position });
}).RequireRateLimiting("waiting-room-entry");

app.MapGet("/api/waiting-room/{ticket}", async (string ticket, WaitingRoomService waitingRoom) =>
{
    if (!Guid.TryParseExact(ticket, "N", out _))
        return Results.BadRequest(new { error = "El ticket no es válido." });

    var state = await waitingRoom.GetStateAsync(ticket);
    return state is null
        ? Results.NotFound(new { error = "El ticket expiró o no existe." })
        : Results.Ok(state);
});

app.MapPost("/api/registrations", async (
    RegistrationRequest request,
    HttpRequest httpRequest,
    WaitingRoomService waitingRoom,
    RegistrationPublisher publisher,
    IConnectionMultiplexer redis,
    IConfiguration configuration,
    ILogger<Program> logger) =>
{
    var errors = Validate(request);
    if (errors.Count > 0)
        return Results.ValidationProblem(errors);

    var ticket = httpRequest.Headers["X-Waiting-Room-Ticket"].ToString();
    if (!Guid.TryParseExact(ticket, "N", out _))
        return Results.BadRequest(new { error = "Se requiere un ticket válido de sala de espera." });

    if (!await waitingRoom.ConsumeAdmissionAsync(ticket))
        return Results.Json(
            new { error = "El acceso de sala expiró o ya fue utilizado. Vuelve a ingresar a la fila." },
            statusCode: StatusCodes.Status403Forbidden);

    var database = redis.GetDatabase();
    var eventId = request.EventId.Trim();
    var capacity = configuration.GetValue("Registration:CapacityPerEvent", 10000);
    var capacityKey = $"registration:capacity:{eventId}";
    var normalizedEmail = request.Email.Trim().ToLowerInvariant();
    var emailHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{eventId}:{normalizedEmail}")));
    var emailKey = $"registration:email:{emailHash}";
    const string reserveScript = """
        local count = tonumber(redis.call('GET', KEYS[1]) or '0')
        local capacity = tonumber(ARGV[1])
        if count >= capacity then return 0 end
        if not redis.call('SET', KEYS[2], '1', 'NX') then return -1 end
        redis.call('INCR', KEYS[1])
        return 1
        """;
    var reserved = (long)await database.ScriptEvaluateAsync(
        reserveScript, new RedisKey[] { capacityKey, emailKey }, new RedisValue[] { capacity });
    if (reserved == 0)
        return Results.Conflict(new { error = "El evento alcanzó su capacidad." });
    if (reserved < 0)
        return Results.Conflict(new { error = "Ya existe un registro con este correo para el evento." });

    var registration = new RegistrationMessage(
        Guid.NewGuid(),
        eventId,
        request.FullName.Trim(),
        normalizedEmail,
        DateTimeOffset.UtcNow);
    var statusKey = $"registration:status:{registration.Id:N}";
    await database.StringSetAsync(statusKey, "queued", TimeSpan.FromDays(1));

    try
    {
        await publisher.PublishAsync(registration);
    }
    catch (Exception exception)
    {
        await database.StringDecrementAsync(capacityKey);
        await database.KeyDeleteAsync(emailKey);
        await database.KeyDeleteAsync(statusKey);
        logger.LogError(exception, "Could not enqueue registration {RegistrationId}", registration.Id);
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Accepted($"/api/registrations/{registration.Id}", new
    {
        id = registration.Id,
        status = "queued",
        message = "Tu registro fue recibido y está en proceso."
    });
})
.RequireRateLimiting("ingestion");

app.MapGet("/api/registrations/{id:guid}", async (Guid id, IConnectionMultiplexer redis) =>
{
    var status = await redis.GetDatabase().StringGetAsync($"registration:status:{id:N}");
    return status.IsNull
        ? Results.NotFound(new { error = "No se encontró el registro." })
        : Results.Ok(new { id, status = status.ToString() });
});

app.Run();

static Dictionary<string, string[]> Validate(RegistrationRequest request)
{
    var results = new List<ValidationResult>();
    Validator.TryValidateObject(request, new ValidationContext(request), results, validateAllProperties: true);
    return results
        .SelectMany(result => result.MemberNames.Select(member => new { member, result.ErrorMessage }))
        .GroupBy(item => item.member)
        .ToDictionary(group => group.Key, group => group.Select(item => item.ErrorMessage ?? "Valor inválido.").ToArray());
}

public partial class Program { }
