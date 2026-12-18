using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

internal static class CheckoutHost
{
    private const int MaximumBytes = 65536;

    internal static async Task<(WebApplication App, Uri Address)> Start(Ledger ledger, FaultControls faults)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Limits.MaxRequestBodySize = MaximumBytes;
            server.Listen(IPAddress.Loopback, 0);
        });
        var app = builder.Build();
        app.MapPost("/ledger/receipts", async (HttpContext context) =>
        {
            var request = context.Request;
            var key = request.Headers["Idempotency-Key"];
            if (key.Count != 1 || !Regex.IsMatch(key.ToString(), "^[a-z0-9-]{12,60}$"))
            {
                await Reply(context, 400, new { error = "invalid_request_key" });
                return;
            }
            if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var media) ||
                !string.Equals(media.MediaType, "text/tab-separated-values", StringComparison.OrdinalIgnoreCase) ||
                (media.CharSet != null && !media.CharSet.Equals("utf-8", StringComparison.OrdinalIgnoreCase)))
            {
                await Reply(context, 415, new { error = "expected_utf8_tsv" });
                return;
            }
            if (request.ContentLength > MaximumBytes)
            {
                await Reply(context, 413, new { error = "payload_too_large" });
                return;
            }

            LedgerPayload payload;
            try
            {
                using var buffer = new MemoryStream();
                await request.Body.CopyToAsync(buffer, context.RequestAborted);
                payload = LedgerPayload.Decode(buffer.ToArray());
            }
            catch (InvalidDataException)
            {
                await Reply(context, 422, new { error = "invalid_ledger_tsv" });
                return;
            }

            var write = await ledger.Record(key.ToString(), payload, faults, context.RequestAborted);
            if (write.Status == 201 && faults.DropResponseAfterCommit(key.ToString()))
            {
                // Injected by the test host only, after PostgreSQL has confirmed its commit.
                context.Abort();
                return;
            }
            if (write.Receipt is not null)
                await Reply(context, write.Status, write.Receipt);
            else
                await Reply(context, write.Status, new { error = write.Reason });
        });
        try
        {
            await app.StartAsync();
            var server = app.Services.GetRequiredService<IServer>();
            var bound = server.Features.Get<IServerAddressesFeature>()?.Addresses.Single()
                ?? throw new InvalidOperationException("Expected one temporary HTTP listener.");
            var uri = new Uri(bound);
            if (uri.Scheme != "http" || uri.Host != "127.0.0.1")
                throw new InvalidOperationException("The fixture must bind only to IPv4 loopback.");
            return (app, uri);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    private static async Task Reply(HttpContext context, int status, object body)
    {
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(body, cancellationToken: context.RequestAborted);
    }
}
