namespace Registration.Api.Data;

public sealed class RegistrationEntity
{
    public Guid Id { get; set; }
    public string EventId { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public DateTime CreatedAtUtc { get; set; }
}
