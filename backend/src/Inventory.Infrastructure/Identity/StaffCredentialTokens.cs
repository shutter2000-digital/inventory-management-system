using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

namespace Inventory.Infrastructure.Identity;

internal sealed class StaffCredentialTokens(IDataProtectionProvider protection, TimeProvider clock)
    : IUserTwoFactorTokenProvider<InventoryUser>
{
    internal const string Name = "IMS.StaffCredential";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private readonly IDataProtector protector = protection.CreateProtector("IMS.StaffCredential.v1");

    public Task<string> GenerateAsync(string purpose, UserManager<InventoryUser> manager, InventoryUser user) =>
        Task.FromResult(protector.Protect(JsonSerializer.Serialize(
            new CredentialClaim(user.Id, user.SecurityStamp, user.AuthorizationVersion, purpose, clock.GetUtcNow() + Lifetime))));

    public Task<bool> ValidateAsync(string purpose, string token, UserManager<InventoryUser> manager, InventoryUser user)
    {
        if (token.Length is 0 or > 2048 || string.IsNullOrEmpty(user.SecurityStamp)) return Task.FromResult(false);
        try
        {
            var claim = JsonSerializer.Deserialize<CredentialClaim>(protector.Unprotect(token));
            var now = clock.GetUtcNow();
            return Task.FromResult(claim is not null && claim.AccountId == user.Id
                && claim.Purpose == purpose && claim.Stamp == user.SecurityStamp && claim.Version == user.AuthorizationVersion
                && now < claim.ExpiresAt && claim.ExpiresAt <= now + Lifetime);
        }
        catch (Exception error) when (error is CryptographicException or FormatException or JsonException)
        {
            return Task.FromResult(false);
        }
    }

    public Task<bool> CanGenerateTwoFactorTokenAsync(UserManager<InventoryUser> manager, InventoryUser user) =>
        Task.FromResult(false);

    private sealed record CredentialClaim(Guid AccountId, string? Stamp, long Version, string Purpose, DateTimeOffset ExpiresAt);
}
