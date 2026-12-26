using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;

namespace Skoleoverblikket.Api.Observability;

/// <summary>
/// Removes personal data from logs and traces before they are sent to Grafana Cloud, with the same
/// rules as <see cref="ElmahIoScrubber"/>: ids are kept; email addresses, phone and CPR numbers, tokens
/// and row values from PostgreSQL errors are masked.
/// </summary>
public static class TelemetryScrubberExtensions
{
	/// <summary>The OTLP exporter from AddServiceDefaults always runs after these processors.</summary>
	public static IHostApplicationBuilder AddTelemetryScrubbing(this IHostApplicationBuilder builder)
	{
		builder.Logging.AddOpenTelemetry(logging => logging.AddProcessor(new LogScrubber()));
		builder.Services.AddSingleton<IExternalScopeProvider, ScrubbingScopeProvider>();
		builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(new SpanScrubber()));

		// A recorded exception can't be changed afterwards, so it is recorded already scrubbed.
		builder.Services.PostConfigureAll<AspNetCoreTraceInstrumentationOptions>(options =>
		{
			options.RecordException = false;
			options.EnrichWithException = (activity, exception) =>
				activity.AddEvent(new ActivityEvent("exception", tags: [.. ExceptionTags(exception)]));
		});
		return builder;
	}

	internal static IEnumerable<KeyValuePair<string, object?>> ExceptionTags(Exception exception) =>
	[
		new("exception.type", exception.GetType().FullName),
		new("exception.message", ElmahIoScrubber.ScrubText(exception.Message)),
		new("exception.stacktrace", ElmahIoScrubber.ScrubText(exception.ToString())),
	];
}

internal sealed class LogScrubber : BaseProcessor<LogRecord>
{
	public override void OnEnd(LogRecord data)
	{
		data.FormattedMessage = ElmahIoScrubber.ScrubText(data.FormattedMessage);
		data.Body = ElmahIoScrubber.ScrubText(data.Body);

		var attributes = data.Attributes?
			.Select(a => new KeyValuePair<string, object?>(a.Key, ScrubValue(a.Value)))
			.ToList();
		if (data.Exception is { } exception)
		{
			// The exporter would write the exception as it is, so its text goes in as attributes instead.
			attributes = [.. attributes ?? [], .. TelemetryScrubberExtensions.ExceptionTags(exception)];
			data.Exception = null;
		}

		data.Attributes = attributes;
	}

	// Numbers, booleans and ids are exported as they are. Everything else is exported as its text.
	internal static object? ScrubValue(object? value) => value switch
	{
		null or bool or Guid or DateTime or DateTimeOffset or TimeSpan or Enum => value,
		_ when value.GetType().IsPrimitive || value is decimal => value,
		_ => ElmahIoScrubber.ScrubText(value.ToString()),
	};
}

/// <summary>
/// Scrubs a log scope when it opens, because a processor can read a record's scopes but not change them.
/// The request scope holds the path, and anyone can put an email address in that.
/// </summary>
internal sealed class ScrubbingScopeProvider : IExternalScopeProvider
{
	private readonly LoggerExternalScopeProvider _scopes = new();

	public void ForEachScope<TState>(Action<object?, TState> callback, TState state) => _scopes.ForEachScope(callback, state);

	public IDisposable Push(object? state) => _scopes.Push(state is IEnumerable<KeyValuePair<string, object?>> values
		? new ScrubbedScope(values, state)
		: LogScrubber.ScrubValue(state));

	private sealed class ScrubbedScope(IEnumerable<KeyValuePair<string, object?>> values, object original)
		: List<KeyValuePair<string, object?>>(values.Select(v => new KeyValuePair<string, object?>(v.Key, LogScrubber.ScrubValue(v.Value))))
	{
		public override string? ToString() => ElmahIoScrubber.ScrubText(original.ToString());
	}
}

internal sealed class SpanScrubber : BaseProcessor<Activity>
{
	public override void OnEnd(Activity data)
	{
		data.DisplayName = ElmahIoScrubber.ScrubText(data.DisplayName)!;
		data.TraceStateString = ElmahIoScrubber.ScrubText(data.TraceStateString); // Copied from the caller's request header.
		foreach (var (key, value) in data.Tags.ToList())
		{
			var scrubbed = ElmahIoScrubber.ScrubText(value);
			if (scrubbed != value)
			{
				data.SetTag(key, scrubbed);
			}
		}

		if (data.StatusDescription is { } description)
		{
			data.SetStatus(data.Status, ElmahIoScrubber.ScrubText(description));
		}

		// Libraries such as Npgsql record their own exceptions, and those can't be changed. A span
		// that holds personal data is therefore not exported; the scrubbed log line still is.
		if (data.Events.SelectMany(e => e.Tags).Any(t => t.Value is string text && ElmahIoScrubber.ScrubText(text) != text))
		{
			data.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
		}
	}
}
