using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using Skoleoverblikket.Api.Observability;
using Skoleoverblikket.ServiceDefaults;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Logs and traces leave the EU for Grafana Cloud, so personal data must be gone from what is actually
/// sent. The test runs the API's own telemetry setup against a local receiver and reads the bytes, so it
/// also fails if the exporter ever runs before the scrubber.
/// </summary>
public sealed class TelemetryScrubberTests
{
	private const string Email = "mor.hansen@example.dk";
	private const string Phone = "87654321";
	private static readonly Guid SchoolId = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301");

	/// <summary>Runs a request that logs, throws and records spans, and returns everything exported per path.</summary>
	private static async Task<Dictionary<string, string>> ExportedAsync()
	{
		var received = new Dictionary<string, StringBuilder>();
		var receiverBuilder = WebApplication.CreateSlimBuilder();
		receiverBuilder.WebHost.UseUrls("http://127.0.0.1:0");
		await using var receiver = receiverBuilder.Build();
		receiver.MapPost("/v1/{signal}", async (string signal, HttpRequest request) =>
		{
			using var body = new MemoryStream();
			await request.Body.CopyToAsync(body);
			lock (received)
			{
				if (!received.TryGetValue(signal, out var text))
				{
					received[signal] = text = new StringBuilder();
				}

				text.Append(Encoding.UTF8.GetString(body.ToArray()));
			}

			return Results.Ok();
		});
		await receiver.StartAsync();

		var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = "ScrubberTest" });
		builder.WebHost.UseUrls("http://127.0.0.1:0");
		builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
		{
			["OTEL_EXPORTER_OTLP_ENDPOINT"] = receiver.Urls.Single(),
			["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf",
		});
		builder.AddServiceDefaults();
		builder.AddTelemetryScrubbing();
		await using var app = builder.Build();
		using var source = new ActivitySource("ScrubberTest");
		app.MapGet("/fejl/{address}", (ILogger<TelemetryScrubberTests> logger) =>
		{
			using (var kept = source.StartActivity("kept span"))
			{
				kept!.SetTag("note", $"to {Email}");
				kept.SetStatus(ActivityStatusCode.Error, $"rejected {Email}");
			}

			using (var dropped = source.StartActivity("dropped span"))
			{
				dropped!.AddEvent(new ActivityEvent("exception", tags: new() { ["exception.message"] = $"Key (Email)=({Email})" }));
			}

			logger.LogWarning(new InvalidOperationException($"inner {Email}"), "Could not reach {Address} at {SchoolId}, tlf {Phone}", Email, SchoolId, Phone);
			throw new InvalidOperationException($"unhandled {Email}");
		});
		await app.StartAsync();

		using var client = new HttpClient();
		using var request = new HttpRequestMessage(HttpMethod.Get, $"{app.Urls.Single()}/fejl/{Email}");
		request.Headers.Add("traceparent", "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01");
		request.Headers.Add("tracestate", $"demo={Email}");
		var response = await client.SendAsync(request);
		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);

		// Stopping waits for the request to end. Its span ends a moment after the client has the response.
		await app.StopAsync();
		app.Services.GetRequiredService<TracerProvider>().ForceFlush();
		app.Services.GetRequiredService<LoggerProvider>().ForceFlush();
		lock (received)
		{
			return received.ToDictionary(r => r.Key, r => r.Value.ToString());
		}
	}

	[Test]
	public async Task ExportedLogsAndTraces_HoldNoContactDetails_ButKeepWhatWeDebugWith()
	{
		var exported = await ExportedAsync();
		var logs = exported["logs"];
		var traces = exported["traces"];

		foreach (var leak in new[] { Email, "mor.hansen", Phone })
		{
			await Assert.That(logs).DoesNotContain(leak);
			await Assert.That(traces).DoesNotContain(leak);
		}

		await Assert.That(logs).Contains(SchoolId.ToString());
		await Assert.That(logs).Contains("exception.stacktrace");

		// The request scope, which the alerts and dashboards read.
		await Assert.That(logs).Contains("RequestId");
		await Assert.That(logs).Contains("RequestPath");
		await Assert.That(logs).Contains("/fejl/[fjernet]");
		await Assert.That(logs).Contains("inner [fjernet]");
		await Assert.That(traces).Contains("unhandled [fjernet]");
		await Assert.That(traces).Contains("kept span");
		await Assert.That(traces).Contains("demo=[fjernet]");

		// A span whose recorded event holds personal data can't be cleaned, so it isn't sent.
		await Assert.That(traces).DoesNotContain("dropped span");
	}
}
