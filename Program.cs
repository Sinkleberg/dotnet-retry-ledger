using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;

internal static class Program
{
    private const string LostKey = "response-drop-07";
    private const string ParallelKey = "concurrent-post-07";
    private const string RollbackKey = "rollback-retry-07";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
    };

    private sealed record Response(int Status, string Json);
    private sealed record Counts(int Receipts, int Lines, int Events);

    public static async Task<int> Main()
    {
        try
        {
            Require(Environment.Version.Major == 8, "Expected the .NET 8 runtime.");
            using var timeLimit = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var dataSource = LocalDatabase();
            await using (dataSource)
            {
                var report = await Run(dataSource, timeLimit.Token);
                Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("Integration failed: " + error.GetType().Name + ": " + error.Message);
            return 1;
        }
    }

    private static NpgsqlDataSource LocalDatabase()
    {
        // The runner supplies only random short-lived values. Host never comes from the environment.
        var user = Environment.GetEnvironmentVariable("RETRY_LEDGER_USER") ?? "";
        var password = Environment.GetEnvironmentVariable("RETRY_LEDGER_PASSWORD") ?? "";
        var portText = Environment.GetEnvironmentVariable("RETRY_LEDGER_PORT") ?? "";
        Require(Regex.IsMatch(user, "^ledger_[0-9a-f]{24}$"), "Expected an owned container identity.");
        Require(Regex.IsMatch(password, "^[0-9a-f]{48}$"), "Expected a disposable authentication token.");
        Require(int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out var port)
            && port is >= 1024 and <= 65535 && port != 5432, "Expected a temporary published port.");
        var config = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = port, Database = user, Username = user, Password = password,
            SslMode = SslMode.Disable, Timeout = 3, CommandTimeout = 4, MaxPoolSize = 5,
            ApplicationName = "retry-ledger-fixture",
        };
        return NpgsqlDataSource.Create(config.ConnectionString);
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine("fixtures", name));
    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static async Task<Dictionary<string, object>> Run(NpgsqlDataSource data, CancellationToken ct)
    {
        await using var observer = await data.OpenConnectionAsync(ct);
        var identity = Environment.GetEnvironmentVariable("RETRY_LEDGER_USER");
        Require(await Scalar(observer, ct, "SELECT current_database() = $1 AND current_user::text = $1", identity!) is true,
            "The connection was not to the owned disposable database.");

        var original = Fixture("lost-response.tsv");
        var parallel = Fixture("concurrent.tsv");
        var retry = Fixture("rollback.tsv");
        var archive = Fixture("invoice-conflict.tsv");
        var report = new Dictionary<string, object>();
        var timer = Stopwatch.StartNew();

        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var contender = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var parallelClaims = 0;
        var faultCalls = 0;
        var lostCount = 0;
        var controls = new FaultControls(
            (key, pid) =>
            {
                if (key == ParallelKey && Interlocked.Increment(ref parallelClaims) == 2)
                    contender.TrySetResult(pid);
            },
            async (key, token) =>
            {
                if (key == ParallelKey)
                {
                    held.TrySetResult();
                    await release.Task.WaitAsync(token);
                }
                else if (key == RollbackKey && Interlocked.Increment(ref faultCalls) == 1)
                {
                    throw new PlannedRollback();
                }
            },
            key => key == LostKey && Interlocked.Increment(ref lostCount) == 1
        );

        var (app, address) = await CheckoutHost.Start(new Ledger(data), controls);
        await using var application = app;
        using var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
        }) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(12) };

        var mark = Stopwatch.StartNew();
        var gotZeroBytes = await SendWithoutImplicitRetry(address, LostKey, original, ct);
        Require(gotZeroBytes && lostCount == 1, "The first request must commit and lose its reply.");
        var committedWithoutReply = await Observe(observer, ct);
        Require(committedWithoutReply == new Counts(1, 2, 1), "Expected the committed receipt before retrying.");
        var reused = await Post(client, LostKey, original, ct);
        Require(reused.Status == 200 && ResultNet(reused) == 20325, "Retry did not return the committed receipt.");
        Require(await Observe(observer, ct) == committedWithoutReply, "Lost-response replay wrote a duplicate.");
        report["lost_response"] = new { no_response_bytes = gotZeroBytes, committed_before_retry = committedWithoutReply,
            retry_status = reused.Status, extra_rows_on_retry = 0, elapsed_ms = Millis(mark) };

        var alternateText = new UTF8Encoding(false).GetString(original.AsSpan(3)).Replace("\r\n", "\n", StringComparison.Ordinal);
        var alternate = new UTF8Encoding(false).GetBytes(alternateText);
        Require(LedgerPayload.Decode(original).Lines.SequenceEqual(LedgerPayload.Decode(alternate).Lines),
            "The key-conflict control must preserve the same parsed records.");
        var conflict = await Post(client, LostKey, alternate, ct);
        Require(conflict.Status == 409 && Reason(conflict) == "request_key_bytes_differ"
            && await Observe(observer, ct) == committedWithoutReply, "Byte changes were not rejected cleanly.");
        report["key_conflict"] = new { status = conflict.Status, same_parsed_rows = true, reason = Reason(conflict), extra_rows = 0 };

        mark.Restart();
        var first = Post(client, ParallelKey, parallel, ct);
        Task<Response>? second = null;
        try
        {
            await held.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Require(await Observe(observer, ct) == committedWithoutReply,
                "Another database connection must see no partial writes before commit.");
            second = Post(client, ParallelKey, parallel, ct);
            var waitingPid = await contender.Task.WaitAsync(TimeSpan.FromSeconds(4), ct);
            Require(await WaitForLock(observer, waitingPid, ct), "The duplicate did not wait on a PostgreSQL lock.");
        }
        finally
        {
            release.TrySetResult();
        }
        var paired = await Task.WhenAll(first, second!);
        Require(paired[0].Status == 201 && paired[1].Status == 200 && paired[0].Json == paired[1].Json
            && ResultNet(paired[1]) == 17842, "Concurrent requests did not converge on one receipt.");
        var afterConcurrent = await Observe(observer, ct);
        Require(afterConcurrent == new Counts(2, 4, 2), "Concurrent requests wrote more than one receipt batch.");
        report["concurrent"] = new { statuses = paired.Select(result => result.Status).ToArray(),
            postgres_lock_observed = true, no_partial_rows_visible = true, equal_response_bodies = true,
            committed_receipts = 1, committed_events = 1, elapsed_ms = Millis(mark) };

        mark.Restart();
        var failed = await Post(client, RollbackKey, retry, ct);
        var afterRollback = await Observe(observer, ct);
        Require(failed.Status == 503 && Reason(failed) == "transaction_rolled_back" && afterRollback == afterConcurrent,
            "Rollback left a receipt, line or outbox event behind.");
        var recovered = await Post(client, RollbackKey, retry, ct);
        Require(recovered.Status == 201 && ResultNet(recovered) == 25955 && await Observe(observer, ct) == new Counts(3, 6, 3),
            "Retry after rollback did not commit a fresh receipt.");
        report["rollback"] = new { first_status = failed.Status, rows_after_failure = afterRollback, retry_status = recovered.Status,
            receipt_line_event_counts = new Counts(3, 6, 3), elapsed_ms = Millis(mark) };

        var invalidUtf8 = await Post(client, "invalid-utf8-07", [0xef, 0xbb, 0xbf, 0xc3, 0x28], ct);
        var utf16 = await Post(client, "invalid-utf16-07", [0xff, 0xfe, 0x61, 0x00], ct);
        var bareCr = await Post(client, "invalid-bare-cr-07", Encoding.UTF8.GetBytes("invoice_id\tlabel\tamount_usd\r000888\tTemp\t1.25\r"), ct);
        var invoiceCollision = await Post(client, "invoice-conflict-07", archive, ct);
        Require(new[] { invalidUtf8, utf16, bareCr }.All(response => response.Status == 422 &&
            Reason(response) == "invalid_ledger_tsv") &&
            invoiceCollision.Status == 409 && Reason(invoiceCollision) == "invoice_already_recorded"
            && await Observe(observer, ct) == new Counts(3, 6, 3),
            "The malformed encoding, line ending or duplicate invoice control had unexpected effects.");
        report["negative_controls"] = new { malformed_utf8 = invalidUtf8.Status, utf16_bom = utf16.Status, bare_cr = bareCr.Status,
            duplicate_invoice = invoiceCollision.Status, extra_rows = 0 };
        await app.StopAsync(ct);
        report["elapsed_ms"] = Millis(timer);
        report["requests"] = 11;
        report["framework_runtime"] = Environment.Version.ToString();
        return report;
    }

    private static async Task<Response> Post(HttpClient client, string key, byte[] body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/ledger/receipts") { Content = new ByteArrayContent(body) };
        request.Headers.Add("Idempotency-Key", key);
        request.Content.Headers.ContentType = new("text/tab-separated-values") { CharSet = "utf-8" };
        using var result = await client.SendAsync(request, ct);
        return new Response((int)result.StatusCode, await result.Content.ReadAsStringAsync(ct));
    }

    private static async Task<bool> SendWithoutImplicitRetry(Uri address, string key, byte[] body, CancellationToken ct)
    {
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, address.Port, ct);
        using var stream = client.GetStream();
        var header = Encoding.ASCII.GetBytes(
            $"POST /ledger/receipts HTTP/1.1\r\nHost: 127.0.0.1:{address.Port}\r\nConnection: close\r\n" +
            $"Idempotency-Key: {key}\r\nContent-Type: text/tab-separated-values; charset=utf-8\r\nContent-Length: {body.Length}\r\n\r\n");
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(body, ct);
        try
        {
            return await stream.ReadAsync(new byte[1], ct) == 0;
        }
        catch (IOException error) when (error.InnerException is SocketException socket &&
                                       socket.SocketErrorCode == SocketError.ConnectionReset)
        {
            return true;
        }
    }

    private static async Task<Counts> Observe(NpgsqlConnection connection, CancellationToken ct)
    {
        await using var cmd = Ledger.Command(connection, null, """
            SELECT (SELECT count(*)::int FROM ledger_receipt),
                   (SELECT count(*)::int FROM ledger_line),
                   (SELECT count(*)::int FROM ledger_outbox)
            """);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        Require(await row.ReadAsync(ct), "Missing database state.");
        return new Counts(row.GetInt32(0), row.GetInt32(1), row.GetInt32(2));
    }

    private static async Task<bool> WaitForLock(NpgsqlConnection observer, int pid, CancellationToken ct)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(2))
        {
            if (await Scalar(observer, ct, "SELECT wait_event_type = 'Lock' FROM pg_stat_activity WHERE pid = $1", pid) is true)
                return true;
            await Task.Delay(15, ct);
        }
        return false;
    }

    private static async Task<object?> Scalar(NpgsqlConnection observer, CancellationToken ct, string sql, params object[] values)
    {
        await using var cmd = Ledger.Command(observer, null, sql, values);
        return await cmd.ExecuteScalarAsync(ct);
    }

    private static long ResultNet(Response result)
    {
        using var json = JsonDocument.Parse(result.Json);
        return json.RootElement.GetProperty("netCents").GetInt64();
    }

    private static string? Reason(Response result)
    {
        using var json = JsonDocument.Parse(result.Json);
        return json.RootElement.GetProperty("error").GetString();
    }

    private static double Millis(Stopwatch watch) => Math.Round(watch.Elapsed.TotalMilliseconds, 2);
}
