using System.ComponentModel.DataAnnotations;

namespace Registration.Api.Models;

public sealed record RegistrationRequest(
    [property: Required, StringLength(100, MinimumLength = 2)] string FullName,
    [property: Required, EmailAddress, StringLength(254)] string Email,
    [property: Required, StringLength(100, MinimumLength = 1)] string EventId);
