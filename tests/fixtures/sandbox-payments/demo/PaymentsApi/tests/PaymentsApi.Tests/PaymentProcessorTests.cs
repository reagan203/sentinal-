using Npgsql;
using PaymentsApi.Services;

namespace PaymentsApi.Tests;

/// <summary>The INC-1042 regression test: with the leak flag on, every connection must still go back to the pool.</summary>
public sealed class PaymentProcessorTests : IAsyncLifetime
{
    // A small pool and a short timeout make the leak fail in seconds instead of minutes.
    private readonly NpgsqlDataSource _dataSource = NpgsqlDataSource.Create(
        new NpgsqlConnectionStringBuilder(Db.ConnectionString) { MaxPoolSize = 10, Timeout = 3 }.ConnectionString);

    public async Task InitializeAsync()
    {
        await using var cmd = _dataSource.CreateCommand(
            "CREATE TABLE IF NOT EXISTS payments (id uuid PRIMARY KEY, amount numeric NOT NULL, currency text NOT NULL)");
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync() => await _dataSource.DisposeAsync();

    [Fact]
    public async Task ProcessPayment_200Payments_PoolReturnsToZero()
    {
        var sut = new PaymentProcessor(_dataSource, new FeatureFlags { LeakConnections = true });

        for (var i = 0; i < 200; i++)
        {
            var result = await sut.ProcessPaymentAsync(new PaymentRequest(Guid.NewGuid(), 10m + i, "EUR"), CancellationToken.None);
            Assert.Equal("Accepted", result.Status);
        }
    }

    [Fact]
    public async Task ProcessPayment_LeakFlagOff_Accepted()
    {
        var sut = new PaymentProcessor(_dataSource, new FeatureFlags { LeakConnections = false });

        var result = await sut.ProcessPaymentAsync(new PaymentRequest(Guid.NewGuid(), 42m, "EUR"), CancellationToken.None);

        Assert.Equal("Accepted", result.Status);
    }
}

internal static class Db
{
    public static string ConnectionString =>
        Environment.GetEnvironmentVariable("ConnectionStrings__Payments")
        ?? "Host=localhost;Database=payments;Username=postgres;Password=postgres";
}
