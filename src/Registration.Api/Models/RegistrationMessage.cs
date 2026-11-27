namespace Registration.Api.Models;

public sealed record RegistrationMessage(
    Guid Id,
    string EventId,
    string FullName,
    string Email,
    DateTimeOffset CreatedAt);
