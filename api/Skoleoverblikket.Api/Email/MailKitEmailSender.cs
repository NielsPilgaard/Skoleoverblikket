using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using SmtpClient = MailKit.Net.Smtp.SmtpClient;

namespace Skoleoverblikket.Api.Email;

public sealed class MailKitEmailSender(IOptionsMonitor<SmtpOptions> options, ILogger<MailKitEmailSender> logger) : IEmailSender
{
	private readonly SmtpOptions _options = options.CurrentValue;

	public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
	{
		// Load-test schools (api/tools/Skoleoverblikket.LoadSeed) use .test addresses, also in prod. Nothing
		// can receive them, and bounces hurt the sender's reputation.
		// A Bcc batch goes To our own address, so it is skipped when every Bcc was dropped.
		var bcc = message.Bcc?.Where(b => !IsReserved(b)).ToList() ?? [];
		if (bcc.Count == 0 && (IsReserved(message.To) || message.Bcc is { Count: > 0 }))
		{
			return;
		}

		var mime = new MimeMessage();
		mime.From.Add(new MailboxAddress(message.FromName ?? _options.FromName, message.FromAddress ?? _options.FromAddress));
		if (!IsReserved(message.To))
		{
			mime.To.Add(MailboxAddress.Parse(message.To));
		}

		mime.Subject = message.Subject;

		if (bcc.Count > 0)
		{
			foreach (var recipient in bcc)
			{
				// One malformed address in a Bcc batch must not stop the message for everyone else in it.
				if (MailboxAddress.TryParse(recipient, out var address))
				{
					mime.Bcc.Add(address);
				}
				else
				{
					logger.LogWarning("Skipped a malformed Bcc address");
				}
			}
		}

		var bodyBuilder = new BodyBuilder
		{
			HtmlBody = message.HtmlBody,
			TextBody = message.PlainTextBody,
		};
		mime.Body = bodyBuilder.ToMessageBody();

		using var smtp = new SmtpClient();

		var tls = string.IsNullOrEmpty(_options.Username) ? SecureSocketOptions.None : SecureSocketOptions.Auto;

		await smtp.ConnectAsync(_options.Host, _options.Port, tls, cancellationToken);

		if (!string.IsNullOrEmpty(_options.Username) && smtp.Capabilities.Contains(SmtpCapability.Authentication))
		{
			await smtp.AuthenticateAsync(_options.Username, _options.Password, cancellationToken);
		}

		await smtp.SendAsync(new TolerantSendRequest(mime, logger), cancellationToken);
		await smtp.DisconnectAsync(quit: true, cancellationToken);
	}

	/// <summary>Top-level domains reserved by RFC 2606 that never receive mail.</summary>
	private static bool IsReserved(string address) =>
		address.TrimEnd('>', ' ').EndsWith(".test", StringComparison.OrdinalIgnoreCase)
		|| address.TrimEnd('>', ' ').EndsWith(".invalid", StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// MailKit throws when the server rejects any one recipient, which would drop a whole Bcc batch over a single
	/// dead address. This logs and goes on; MailKit still throws if no recipient at all is accepted.
	/// </summary>
	private sealed class TolerantSendRequest(MimeMessage message, ILogger logger) : SmtpSendRequest(message)
	{
		public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response) =>
			logger.LogWarning("SMTP server rejected a recipient: {StatusCode} {Response}", response.StatusCode, response.ResponseText);
	}
}
