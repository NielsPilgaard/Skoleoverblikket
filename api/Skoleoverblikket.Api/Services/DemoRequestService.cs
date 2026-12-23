using System.ComponentModel.DataAnnotations;
using System.Net;
using Skoleoverblikket.Api.Email;

namespace Skoleoverblikket.Api.Services;

/// <summary>What a request from /book-demo asks for: a demo, or free help moving from another system.</summary>
public enum DemoRequestTopic
{
	Demo,
	Migration,
}

// The JSON names (navn, skole, ...) are what the public site sends, so they stay Danish.
public sealed record DemoRequest(
	[Required, MaxLength(200)] string Navn,
	[Required, MaxLength(200)] string Skole,
	[Required, EmailAddress, MaxLength(200)] string Email,
	[MaxLength(50)] string? Telefon,
	[MaxLength(2000)] string? Besked,
	DemoRequestTopic Topic = DemoRequestTopic.Demo,
	[MaxLength(200)] string? CurrentSystem = null);

/// <summary>Emails a request from the public /book-demo form to our own inbox.</summary>
public sealed class DemoRequestService(IEmailSender emailSender)
{
	private const string Inbox = "kontakt@skoleoverblikket.dk";

	public async Task SubmitAsync(DemoRequest request, CancellationToken cancellationToken)
	{
		var lines = new List<string>
		{
			$"Navn: {request.Navn}",
			$"Skole: {request.Skole}",
			$"E-mail: {request.Email}",
		};
		AddIfSet(lines, "Telefon", request.Telefon);
		AddIfSet(lines, "Nuværende system", request.CurrentSystem);
		AddIfSet(lines, "Besked", request.Besked);

		var plainText = string.Join("\n", lines);
		var school = OneLine(request.Skole);
		var subject = request.Topic == DemoRequestTopic.Migration
			? string.IsNullOrWhiteSpace(request.CurrentSystem)
				? $"Flyttehjælp: {school}"
				: $"Flyttehjælp: {school} (fra {OneLine(request.CurrentSystem)})"
			: $"Demo-forespørgsel fra {school}";

		await emailSender.SendAsync(new EmailMessage(
			To: Inbox,
			Subject: subject,
			HtmlBody: "<pre>" + WebUtility.HtmlEncode(plainText) + "</pre>",
			PlainTextBody: plainText),
			cancellationToken);
	}

	private static void AddIfSet(List<string> lines, string label, string? value)
	{
		if (!string.IsNullOrWhiteSpace(value))
		{
			lines.Add($"{label}: {value}");
		}
	}

	// Line breaks in a subject would let the sender add mail headers.
	private static string OneLine(string value) => value.ReplaceLineEndings(" ").Trim();
}
