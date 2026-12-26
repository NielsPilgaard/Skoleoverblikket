using System.Text.Encodings.Web;

namespace Skoleoverblikket.Api.Email;

internal static class PartnerInvitationEmail
{
	internal static EmailMessage Build(string to, string name, string link)
	{
		const string Subject = "Invitation som partner på Skoleoverblikket";
		var encodedName = HtmlEncoder.Default.Encode(name);
		var encodedLink = HtmlEncoder.Default.Encode(link);

		var html = EmailTemplate.Wrap(Subject, $"""
			<h1>Velkommen som partner</h1>
			<p>Hej {encodedName},<br><br>
			Du er inviteret som partner på Skoleoverblikket. Her finder du dit link og din QR-kode til skolerne,
			og du kan følge dine skoler og din provision. Linket herunder er gyldigt i 14 dage.</p>
			{InvitationAccountNotice.Html(existingAccount: false)}
			<div class="btn-wrapper">
			  <a href="{encodedLink}" class="btn">Vælg adgangskode</a>
			</div>
			<div class="notice">
			  <p style="margin-bottom:0;">Har du problemer med knappen? Kopier dette link direkte i din browser:<br>
			  <a href="{encodedLink}" style="color:#1f6321;word-break:break-all;">{encodedLink}</a></p>
			</div>
			""");

		var text = $"Hej {name},\n\nDu er inviteret som partner på Skoleoverblikket. Her finder du dit link og din QR-kode til skolerne, og du kan følge dine skoler og din provision.\n{InvitationAccountNotice.PlainText(existingAccount: false)}\nVælg din adgangskode her:\n{link}\n\nLinket er gyldigt i 14 dage.\n";

		return new EmailMessage(To: to, Subject: Subject, HtmlBody: html, PlainTextBody: text);
	}
}
