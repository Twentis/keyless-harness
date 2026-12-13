using KeylessHarness;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-14: DPAPI secret sealing in App.Secrets.cs.</summary>
public class SecretsTests
{
    [Fact]
    public void Protect_returns_null_for_null_or_empty()
    {
        Assert.Null(Secrets.Protect(null));
        Assert.Null(Secrets.Protect(""));
    }

    [Fact]
    public void Unprotect_returns_null_for_missing_prefix_empty_or_corrupt_values()
    {
        Assert.Null(Secrets.Unprotect(null));
        Assert.Null(Secrets.Unprotect(""));
        Assert.Null(Secrets.Unprotect("sk-plaintext-not-sealed"));
        Assert.Null(Secrets.Unprotect("dpapi:not-valid-base64!!!"));
        Assert.Null(Secrets.Unprotect("dpapi:AAAA"));
    }

    [Fact]
    public void Protect_and_Unprotect_roundtrip_without_exposing_plaintext()
    {
        if (!Secrets.Supported) return;
        const string secret = "sk-test-super-secret-key-1234567890";
        var sealed1 = Secrets.Protect(secret);
        Assert.NotNull(sealed1);
        Assert.StartsWith(Secrets.PREFIX, sealed1);
        Assert.DoesNotContain(secret, sealed1);
        Assert.Equal(secret, Secrets.Unprotect(sealed1));
    }

    [Fact]
    public void Protect_uses_random_salt_so_two_seals_differ()
    {
        if (!Secrets.Supported) return;
        const string secret = "sk-ant-api03-repeatable-secret";
        var a = Secrets.Protect(secret);
        var b = Secrets.Protect(secret);
        Assert.NotEqual(a, b);
        Assert.Equal(secret, Secrets.Unprotect(a));
        Assert.Equal(secret, Secrets.Unprotect(b));
    }

    [Fact]
    public void Protect_and_Unprotect_handle_unicode_and_long_secrets()
    {
        if (!Secrets.Supported) return;
        var secret = "\u043a\u043b\u044e\u0447-" + new string('x', 512) + "-\U0001F511";
        var sealedVal = Secrets.Protect(secret);
        Assert.Equal(secret, Secrets.Unprotect(sealedVal));
    }
}
