using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using Refit;

namespace Skoleoverblikket.Api.Auth;

public record CredentialRepresentation(
	[property: JsonPropertyName("type")] string Type,
	[property: JsonPropertyName("value")] string Value,
	[property: JsonPropertyName("temporary")] bool Temporary);

/// <summary>
/// Talks to the Keycloak Admin REST API to create users on behalf of the application.
/// Uses client_credentials flow with the skoleoverblikket-admin service account.
/// </summary>
public sealed class KeycloakAdminService(IKeycloakAdminApi adminApi, IKeycloakTokenApi tokenApi, IOptions<KeycloakOptions> options)
{
	/// <summary>
	/// The login for an invited staff member, board member or parent: a new account without a password,
	/// or the person's existing account at the same school. The invitee chooses the password on the
	/// invitation page (<see cref="SetPasswordAsync"/>). Roles come from the Staff, BoardMember and
	/// Parent rows (SchoolRolesClaimsTransformer), so no realm role is assigned.
	/// </summary>
	/// <exception cref="KeycloakUserInOtherSchoolException">The email belongs to a login at another school.</exception>
	/// <returns>The login's Keycloak user id (JWT <c>sub</c>).</returns>
	public async Task<string> CreateOrFindInviteeAsync(
		string email,
		string firstName,
		string lastName,
		Guid tenantId,
		CancellationToken cancellationToken)
	{
		var createResponse = await adminApi.CreateUserAsync(
			NewUser(email, firstName, lastName, password: null, tenantId),
			cancellationToken);
		if (createResponse.StatusCode != System.Net.HttpStatusCode.Conflict)
		{
			return await ReadCreatedUserIdAsync(createResponse, cancellationToken);
		}

		var existing = (await adminApi.GetUsersByEmailAsync(email, exact: true, cancellationToken)).FirstOrDefault()
			?? throw new KeycloakException("Keycloak rejected duplicate user but found no existing user with that email");

		// tenant_id is single-valued, so a login belongs to one school. One login across several
		// schools is a separate task; until then such an invite is refused.
		var existingTenant = existing.Attributes?.GetValueOrDefault("tenant_id")?.FirstOrDefault();
		if (!string.Equals(existingTenant, tenantId.ToString(), StringComparison.OrdinalIgnoreCase))
		{
			throw new KeycloakUserInOtherSchoolException();
		}

		return existing.Id;
	}

	/// <summary>
	/// Creates the login for a new school's first admin, with a permanent password. Admin itself comes
	/// from Staff.IsAdmin. An existing user with the same email is never reused: signup must not attach
	/// someone else's account to a new school.
	/// </summary>
	/// <exception cref="KeycloakUserExistsException">A user with this email already exists.</exception>
	public async Task<string> CreateAdminUserAsync(
		string email,
		string firstName,
		string lastName,
		string password,
		Guid tenantId,
		CancellationToken cancellationToken)
	{
		var createResponse = await adminApi.CreateUserAsync(
			NewUser(email, firstName, lastName, password, tenantId),
			cancellationToken);
		if (createResponse.StatusCode == System.Net.HttpStatusCode.Conflict)
		{
			throw new KeycloakUserExistsException();
		}

		return await ReadCreatedUserIdAsync(createResponse, cancellationToken);
	}

	/// <summary>
	/// Creates a sales partner's login: no school and no password, which the partner chooses on the
	/// invitation page. An existing user is never reused, so a school login can't become a partner.
	/// </summary>
	/// <exception cref="KeycloakUserExistsException">A user with this email already exists.</exception>
	public async Task<string> CreatePartnerUserAsync(string email, string firstName, string lastName, CancellationToken cancellationToken)
	{
		var createResponse = await adminApi.CreateUserAsync(
			NewUser(email, firstName, lastName, password: null, tenantId: null),
			cancellationToken);
		if (createResponse.StatusCode == System.Net.HttpStatusCode.Conflict)
		{
			throw new KeycloakUserExistsException();
		}

		return await ReadCreatedUserIdAsync(createResponse, cancellationToken);
	}

	private static CreateUserRequest NewUser(string email, string firstName, string lastName, string? password, Guid? tenantId) =>
		new(
			Username: email,
			Email: email,
			FirstName: firstName,
			LastName: lastName,
			Enabled: true,
			EmailVerified: true,
			Credentials: password is null ? [] : [new CredentialRepresentation("password", password, Temporary: false)],
			Attributes: tenantId is { } id ? new() { ["tenant_id"] = [id.ToString()] } : []);

	/// <summary>
	/// True when the person has chosen a password. Logins from invitations sent before task 61 hold a
	/// temporary password with UPDATE_PASSWORD pending; that does not count.
	/// </summary>
	public async Task<bool> HasOwnPasswordAsync(string keycloakUserId, CancellationToken cancellationToken)
	{
		try
		{
			var credentials = await adminApi.GetCredentialsAsync(keycloakUserId, cancellationToken);
			if (!credentials.Any(c => c.Type == "password"))
			{
				return false;
			}

			var user = await adminApi.GetUserAsync(keycloakUserId, cancellationToken);
			return user.RequiredActions?.Contains("UPDATE_PASSWORD") != true;
		}
		catch (ApiException ex)
		{
			throw new KeycloakException($"Failed to read Keycloak user {keycloakUserId}: {ex.StatusCode}");
		}
	}

	/// <summary>Sets a permanent password. Keycloak also clears a pending UPDATE_PASSWORD.</summary>
	public async Task SetPasswordAsync(string keycloakUserId, string password, CancellationToken cancellationToken)
	{
		var response = await adminApi.ResetPasswordAsync(
			keycloakUserId, new CredentialRepresentation("password", password, Temporary: false), cancellationToken);
		if (!response.IsSuccessStatusCode)
		{
			var err = await response.Content.ReadAsStringAsync(cancellationToken);
			throw new KeycloakException($"Failed to set password for Keycloak user {keycloakUserId}: {response.StatusCode} — {err}");
		}
	}

	/// <summary>The login's credentials (password, otp, webauthn, recovery codes), without secrets.</summary>
	public async Task<IReadOnlyList<CredentialSummary>> GetCredentialsAsync(string keycloakUserId, CancellationToken cancellationToken)
	{
		try
		{
			return await adminApi.GetCredentialsAsync(keycloakUserId, cancellationToken);
		}
		catch (ApiException ex)
		{
			throw new KeycloakException($"Failed to read credentials of Keycloak user {keycloakUserId}: {ex.StatusCode}");
		}
	}

	/// <summary>The login's email, or null when the login is gone.</summary>
	public async Task<string?> GetEmailAsync(string keycloakUserId, CancellationToken cancellationToken)
	{
		try
		{
			return (await adminApi.GetUserAsync(keycloakUserId, cancellationToken)).Email;
		}
		catch (ApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
		{
			return null;
		}
		catch (ApiException ex)
		{
			throw new KeycloakException($"Failed to read Keycloak user {keycloakUserId}: {ex.StatusCode}");
		}
	}

	/// <summary>The login's subject for an email, or null when there is no such login.</summary>
	public async Task<string?> FindUserIdByEmailAsync(string email, CancellationToken cancellationToken)
	{
		try
		{
			return (await adminApi.GetUsersByEmailAsync(email, exact: true, cancellationToken)).FirstOrDefault()?.Id;
		}
		catch (ApiException ex)
		{
			throw new KeycloakException($"Failed to search Keycloak users: {ex.StatusCode}");
		}
	}

	/// <summary>The identity provider (e.g. "microsoft") of a login made through one, or null.</summary>
	public async Task<string?> GetExternalLoginAsync(string keycloakUserId, CancellationToken cancellationToken)
	{
		try
		{
			return (await adminApi.GetFederatedIdentitiesAsync(keycloakUserId, cancellationToken)).FirstOrDefault()?.IdentityProvider;
		}
		catch (ApiException ex)
		{
			throw new KeycloakException($"Failed to read identity providers of Keycloak user {keycloakUserId}: {ex.StatusCode}");
		}
	}

	public async Task<bool> IsSuperAdminAsync(string keycloakUserId, CancellationToken cancellationToken)
	{
		try
		{
			return (await adminApi.GetRealmRolesAsync(keycloakUserId, cancellationToken)).Any(r => r.Name == Roles.SuperAdmin);
		}
		catch (ApiException ex)
		{
			throw new KeycloakException($"Failed to read realm roles of Keycloak user {keycloakUserId}: {ex.StatusCode}");
		}
	}

	public async Task DeleteCredentialAsync(string keycloakUserId, string credentialId, CancellationToken cancellationToken)
	{
		var response = await adminApi.DeleteCredentialAsync(keycloakUserId, credentialId, cancellationToken);
		if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
		{
			var err = await response.Content.ReadAsStringAsync(cancellationToken);
			throw new KeycloakException($"Failed to delete credential of Keycloak user {keycloakUserId}: {response.StatusCode} — {err}");
		}
	}

	/// <summary>Ends every session of the login, so every device has to log in again.</summary>
	public async Task LogoutEverywhereAsync(string keycloakUserId, CancellationToken cancellationToken)
	{
		var response = await adminApi.LogoutUserAsync(keycloakUserId, cancellationToken);
		if (!response.IsSuccessStatusCode)
		{
			var err = await response.Content.ReadAsStringAsync(cancellationToken);
			throw new KeycloakException($"Failed to log out Keycloak user {keycloakUserId}: {response.StatusCode} — {err}");
		}
	}

	private static async Task<string> ReadCreatedUserIdAsync(HttpResponseMessage createResponse, CancellationToken cancellationToken)
	{
		if (!createResponse.IsSuccessStatusCode)
		{
			var err = await createResponse.Content.ReadAsStringAsync(cancellationToken);
			throw new KeycloakException($"Failed to create Keycloak user: {createResponse.StatusCode} — {err}");
		}

		var location = createResponse.Headers.Location
					   ?? throw new KeycloakException("Keycloak did not return a Location header after user creation");
		return location.Segments.Last().TrimEnd('/');
	}

	/// <summary>
	/// Exchanges user credentials for a token via the password grant on the web client.
	/// Used immediately after signup so the frontend gets a JWT with tenant_id already embedded.
	/// </summary>
	public async Task<TokenResponse> GetTokenForUserAsync(string email, string password, CancellationToken cancellationToken)
	{
		var request = new PasswordTokenRequest(
			GrantType: "password",
			ClientId: options.Value.WebClientId,
			Username: email,
			Password: password,
			Scope: "openid profile roles tenant");

		return await tokenApi.GetPasswordTokenAsync(request, cancellationToken);
	}

	public async Task DeleteStaffUserAsync(string keycloakUserId, CancellationToken cancellationToken)
	{
		var response = await adminApi.DeleteUserAsync(keycloakUserId, cancellationToken);
		if (!response.IsSuccessStatusCode)
		{
			var err = await response.Content.ReadAsStringAsync(cancellationToken);
			throw new KeycloakException($"Failed to delete Keycloak user {keycloakUserId}: {response.StatusCode} — {err}");
		}
	}

	/// <summary>Like <see cref="DeleteStaffUserAsync"/>, but a user that is already gone counts as deleted.</summary>
	public async Task DeleteUserIfExistsAsync(string keycloakUserId, CancellationToken cancellationToken)
	{
		var response = await adminApi.DeleteUserAsync(keycloakUserId, cancellationToken);
		if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
		{
			var err = await response.Content.ReadAsStringAsync(cancellationToken);
			throw new KeycloakException($"Failed to delete Keycloak user {keycloakUserId}: {response.StatusCode} — {err}");
		}
	}
}

public class KeycloakException(string message, Exception? innerException = null) : Exception(message, innerException);

public sealed class KeycloakUserExistsException() : KeycloakException("A Keycloak user with this email already exists.");

/// <summary>
/// The invitee's email belongs to a login at another school. Not a <see cref="KeycloakException"/>:
/// callers that tolerate Keycloak being down must still refuse this invite.
/// </summary>
public sealed class KeycloakUserInOtherSchoolException() : Exception("A Keycloak user with this email belongs to another school.");
