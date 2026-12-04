using Sentinel.Infrastructure.Telemetry.Redaction;

namespace Sentinel.UnitTests.Telemetry;

public sealed class SecretRedactorTests
{
    private static readonly SecretRedactor Redactor = new();

    public static TheoryData<string, string, string> Secrets => new()
    {
        // case, input, secret fragment that must disappear
        { "bearer token", "calling upstream with Bearer eyJabc.def-ghi_jkl now", "eyJabc.def-ghi_jkl" },
        { "authorization header", "Authorization: Basic dXNlcjpodW50ZXIy", "dXNlcjpodW50ZXIy" },
        { "authorization json", """{"authorization":"Token s3cr3t-value"}""", "s3cr3t-value" },
        { "password pair", "login failed for password=hunter2&user=bob", "hunter2" },
        { "pwd pair", "Server=db;Uid=sa;Pwd=Sup3rS3cret!;", "Sup3rS3cret!" },
        { "npgsql connection string", "Host=db;Port=5432;Database=payments;Username=app;Password=Npgsql$Pass1", "Npgsql$Pass1" },
        { "github classic token", "token ghp_aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789 leaked", "aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789" },
        { "github oauth token", "gho_16C7e42F292c6912E7710c838347Ae178B4a", "16C7e42F292c6912E7710c838347Ae178B4a" },
        { "github server token", "ghs_16C7e42F292c6912E7710c838347Ae178B4a", "16C7e42F292c6912E7710c838347Ae178B4a" },
        { "github user token", "ghu_16C7e42F292c6912E7710c838347Ae178B4a", "16C7e42F292c6912E7710c838347Ae178B4a" },
        { "github fine-grained pat", "github_pat_11ABCDEFG0123456789_abcdefghijklmnopqrstuvwxyz", "11ABCDEFG0123456789_abcdefghijklmnopqrstuvwxyz" },
        { "jwt", "session eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U", "dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U" },
        { "private key", "-----BEGIN RSA PRIVATE KEY-----\nMIIEowIBAAKCAQEA7\n-----END RSA PRIVATE KEY-----", "MIIEowIBAAKCAQEA7" },
        { "card number", "charged card 4111 1111 1111 1111 for 42.00", "4111 1111 1111 1111" },
        { "card number plain", "pan=5555555555554444", "5555555555554444" },
    };

    [Theory]
    [MemberData(nameof(Secrets))]
    [Trait("Id", "PL-T08")]
    [Trait("Category", "Unit")]
    public void Redact_TextWithSecret_RemovesSecretAndKeepsContext(string name, string input, string secret)
    {
        var result = Redactor.Redact(input);

        result.ShouldNotContain(secret, customMessage: name);
        result.ShouldContain(SecretRedactor.Mask, customMessage: name);
    }

    [Theory]
    [InlineData("Payment 70000 processed in 12 ms")]
    [InlineData("Npgsql.NpgsqlException: The connection pool has been exhausted, either raise 'Max Pool Size' (currently 20) or 'Timeout' (currently 15 seconds)")]
    [InlineData("order 1234567890123 shipped")] // 13 digits that fail Luhn
    [InlineData("trace c935f1c99d280fbe562a5b26aa47c694 span f1f3494be2a2e2c9")]
    [InlineData("GET /payments/42 returned 500 after 15020.5 ms")]
    [Trait("Id", "PL-T08")]
    [Trait("Category", "Unit")]
    public void Redact_NormalText_LeftUntouched(string input) => Redactor.Redact(input).ShouldBe(input);

    [Fact]
    [Trait("Id", "PL-T08")]
    [Trait("Category", "Unit")]
    public void Redact_BearerToken_KeepsSchemePrefix() =>
        Redactor.Redact("Bearer abc.def").ShouldBe("Bearer ***");
}
