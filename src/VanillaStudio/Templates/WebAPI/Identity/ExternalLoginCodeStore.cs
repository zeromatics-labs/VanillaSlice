using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;

namespace {{ProjectName}}.WebAPI.Identity;

/// <summary>
/// One-time codes for the mobile social sign-in (spec §5.4). The callback issues a code bound to the
/// user and to the app's PKCE <c>code_challenge</c>; <c>POST /identity/external/exchange</c> redeems it
/// exactly once for bearer tokens.
/// <para>
/// A code is 32 bytes from a CSPRNG, base64url-encoded, and lives at most 60 seconds. The cache key is
/// the code's SHA-256 hash, so the cache never holds a redeemable code.
/// </para>
/// <para>
/// <b>Single use.</b> <see cref="RedeemAsync"/> reads and removes the entry while holding a process-wide
/// lock, so concurrent redemptions of one code in this process yield one winner. That guarantee covers
/// one server process only: a deployment with several instances must replace the default in-memory
/// <see cref="IDistributedCache"/> with a distributed store and make redemption an atomic get-and-delete
/// in that store (for example Redis <c>GETDEL</c>), because <see cref="IDistributedCache"/> has no such
/// operation and a cross-process lock is not provided here.
/// </para>
/// </summary>
public sealed class ExternalLoginCodeStore(IDistributedCache cache)
{
    /// <summary>How long a code can be redeemed after it is issued.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    /// <summary>Base64url length of 32 bytes without padding.</summary>
    private const int CodeLength = 43;

    private const string KeyPrefix = "identity:external-login-code:";

    // Serializes every get+remove in this process; see the class remarks for multi-instance deployments.
    private static readonly SemaphoreSlim RedeemLock = new(1, 1);

    public async Task<string> IssueAsync(string userId, string codeChallenge)
    {
        ArgumentException.ThrowIfNullOrEmpty(userId);
        ArgumentException.ThrowIfNullOrEmpty(codeChallenge);

        var code = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var entry = JsonSerializer.SerializeToUtf8Bytes(new Entry(userId, codeChallenge));
        await cache.SetAsync(Key(code), entry, new DistributedCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = Lifetime,
        });
        return code;
    }

    /// <summary>
    /// Consumes <paramref name="code"/>: returns what it was issued for and removes it, or returns
    /// <c>null</c> when the code is malformed, unknown, expired or already redeemed.
    /// </summary>
    public async Task<(string UserId, string CodeChallenge)?> RedeemAsync(string code)
    {
        if (code is not { Length: CodeLength } || !code.All(IsBase64UrlChar))
        {
            return null;
        }

        var key = Key(code);
        byte[]? stored;
        await RedeemLock.WaitAsync();
        try
        {
            stored = await cache.GetAsync(key);
            if (stored is null)
            {
                return null;
            }

            await cache.RemoveAsync(key);
        }
        finally
        {
            RedeemLock.Release();
        }

        var entry = JsonSerializer.Deserialize<Entry>(stored);
        return entry is { UserId.Length: > 0, CodeChallenge.Length: > 0 }
            ? (entry.UserId, entry.CodeChallenge)
            : null;
    }

    internal static bool IsBase64UrlChar(char ch) =>
        ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_';

    private static string Key(string code) =>
        KeyPrefix + Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code)));

    private sealed record Entry(string UserId, string CodeChallenge);
}
