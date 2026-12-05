using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Inventory.Infrastructure.Identity;

public sealed class StaffPasswordTiming
{
    private readonly PasswordHasher<InventoryUser> hasher;
    private readonly InventoryUser unusedAccount = new();
    private readonly string unusedHash;

    public StaffPasswordTiming(IOptions<PasswordHasherOptions> options)
    {
        hasher = new PasswordHasher<InventoryUser>(options);
        unusedHash = hasher.HashPassword(unusedAccount, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    }

    internal void VerifyUnusedPassword(string candidate) =>
        _ = hasher.VerifyHashedPassword(unusedAccount, unusedHash, candidate);
}
