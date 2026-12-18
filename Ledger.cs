using System.Security.Cryptography;
using Npgsql;

internal record Receipt(string ReceiptKey, string Sha256, int LineCount, long NetCents);
internal record WriteResult(int Status, Receipt? Receipt, string? Reason);
internal sealed class PlannedRollback : Exception { }

internal sealed record FaultControls(
    Action<string, int> BeforeClaim,
    Func<string, CancellationToken, Task> BeforeCommit,
    Func<string, bool> DropResponseAfterCommit
);

internal sealed class Ledger(NpgsqlDataSource dataSource)
{
    public async Task<WriteResult> Record(
        string requestKey, LedgerPayload payload, FaultControls faults, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var receipt = new Receipt(requestKey, Convert.ToHexString(SHA256.HashData(payload.Bytes)).ToLowerInvariant(),
            payload.Lines.Length, payload.Cents);

        faults.BeforeClaim(requestKey, connection.ProcessID);
        try
        {
            await using var insert = Command(connection, transaction, """
                INSERT INTO ledger_receipt (receipt_key, payload, sha256, line_count, net_cents)
                VALUES ($1, $2, $3, $4, $5)
                ON CONFLICT (receipt_key) DO NOTHING
                """, requestKey, payload.Bytes, receipt.Sha256, receipt.LineCount, receipt.NetCents);
            if (await insert.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                await using var select = Command(connection, transaction, """
                    SELECT payload, sha256, line_count, net_cents
                    FROM ledger_receipt WHERE receipt_key = $1
                    """, requestKey);
                WriteResult duplicate;
                await using (var row = await select.ExecuteReaderAsync(cancellationToken))
                {
                    if (!await row.ReadAsync(cancellationToken))
                        throw new InvalidOperationException("A conflicting receipt was not visible after its commit.");
                    duplicate = payload.Bytes.AsSpan().SequenceEqual(row.GetFieldValue<byte[]>(0))
                        ? new WriteResult(200, new Receipt(requestKey, row.GetString(1), row.GetInt32(2), row.GetInt64(3)), null)
                        : new WriteResult(409, null, "request_key_bytes_differ");
                }
                await transaction.CommitAsync(cancellationToken);
                return duplicate;
            }

            foreach (var line in payload.Lines)
            {
                await using var item = Command(connection, transaction, """
                    INSERT INTO ledger_line (invoice_key, receipt_key, label, cents) VALUES ($1, $2, $3, $4)
                    """, line.InvoiceKey, requestKey, line.Label, line.Cents);
                await item.ExecuteNonQueryAsync(cancellationToken);
            }
            await using var eventCommand = Command(connection, transaction, """
                INSERT INTO ledger_outbox (receipt_key, event_name) VALUES ($1, 'receipt.accepted')
                """, requestKey);
            await eventCommand.ExecuteNonQueryAsync(cancellationToken);
            await faults.BeforeCommit(requestKey, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new WriteResult(201, receipt, null);
        }
        catch (PlannedRollback)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return new WriteResult(503, null, "transaction_rolled_back");
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation &&
                                               error.ConstraintName == "ledger_line_pkey")
        {
            await transaction.RollbackAsync(CancellationToken.None);
            return new WriteResult(409, null, "invoice_already_recorded");
        }
    }

    internal static NpgsqlCommand Command(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, params object[] values)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        foreach (var value in values)
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        return command;
    }
}
