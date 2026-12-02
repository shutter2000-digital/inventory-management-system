namespace Inventory.Infrastructure.Identity;

public sealed class AdminBootstrapOptions(string? username, string? displayName, string? password)
{
    public string? Username { get; } = username;
    public string? DisplayName { get; } = displayName;
    public string? Password { get; } = password;
}
