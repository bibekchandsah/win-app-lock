using System;
using System.Security.Cryptography;
using AppLock.Models.Vault;
using AppLock.Services.Vault;
using Xunit;

namespace AppLock.Tests.Vault;

public sealed class TotpKeyServiceTests
{
    [Fact]
    public void Base32_EncodesStandardRfcVector()
    {
        var secret = System.Text.Encoding.ASCII.GetBytes("12345678901234567890");
        var b32 = TotpKeyService.ToBase32(secret);
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", b32);
    }

    [Fact]
    public void ComputeAndVerifyCode_MatchesCurrentAndAdjacentWindow()
    {
        var secret = TotpKeyService.GenerateSecret();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);

        var code = TotpKeyService.ComputeCode(secret, now.ToUnixTimeSeconds());
        Assert.Equal(6, code.Length);
        Assert.True(TotpKeyService.VerifyCode(secret, code, now));
        // ±1 step tolerance
        Assert.True(TotpKeyService.VerifyCode(secret, code, now.AddSeconds(30)));
        Assert.True(TotpKeyService.VerifyCode(secret, code, now.AddSeconds(-30)));
        // Outside window fails
        Assert.False(TotpKeyService.VerifyCode(secret, code, now.AddSeconds(90)));
        // Bad format fails
        Assert.False(TotpKeyService.VerifyCode(secret, "abcdef", now));
        Assert.False(TotpKeyService.VerifyCode(secret, "123", now));
    }

    [Fact]
    public void BuildOtpAuthUri_ContainsRequiredParameters()
    {
        var secret = TotpKeyService.GenerateSecret();
        var uri = TotpKeyService.BuildOtpAuthUri("My Vault", secret);
        Assert.StartsWith("otpauth://totp/", uri);
        Assert.Contains("issuer=AppLock", uri);
        Assert.Contains("digits=6", uri);
        Assert.Contains("period=30", uri);
        Assert.Contains($"secret={TotpKeyService.ToBase32(secret)}", uri);
    }

    [Fact]
    public void EnrollAndRevoke_UpdatesConfigSlots()
    {
        var vaultId = Guid.NewGuid();
        var vmk = RandomNumberGenerator.GetBytes(32);
        var secret = TotpKeyService.GenerateSecret();
        var config = new VaultConfig { VaultId = vaultId };

        TotpKeyService.Enroll(vmk, vaultId, config, secret);
        Assert.Single(config.Slots, s => s.Type == "totp");

        // Regenerating replaces existing slot rather than duplicating
        var secret2 = TotpKeyService.GenerateSecret();
        TotpKeyService.Enroll(vmk, vaultId, config, secret2);
        Assert.Single(config.Slots, s => s.Type == "totp");

        TotpKeyService.Revoke(vaultId, config);
        Assert.DoesNotContain(config.Slots, s => s.Type == "totp");
    }
}
