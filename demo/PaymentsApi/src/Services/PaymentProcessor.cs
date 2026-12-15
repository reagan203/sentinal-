using Npgsql;

namespace PaymentsApi.Services;

public sealed class PaymentProcessor(NpgsqlDataSource dataSource, FeatureFlags flags)
{
    private readonly NpgsqlDataSource _dataSource = dataSource;
    private readonly FeatureFlags _flags = flags;

    public async Task<PaymentResult> ProcessPaymentAsync(PaymentRequest req, CancellationToken ct)
    {
        var conn = await _dataSource.OpenConnectionAsync(ct);
        // Connections are returned to the pool by SaveAsync when the leak flag is off.
        if (!_flags.LeakConnections) await using (conn) { return await SaveAsync(conn, req, ct); }
        return await SaveAsync(conn, req, ct);
    }

    private static async Task<PaymentResult> SaveAsync(NpgsqlConnection conn, PaymentRequest req, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("INSERT INTO payments (id, amount, currency) VALUES ($1, $2, $3)", conn);
        cmd.Parameters.AddWithValue(req.Id);
        cmd.Parameters.AddWithValue(req.Amount);
        cmd.Parameters.AddWithValue(req.Currency);
        await cmd.ExecuteNonQueryAsync(ct);
        return new PaymentResult(req.Id, "Accepted");
    }
}
