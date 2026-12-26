using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace Skoleoverblikket.Api.Services;

/// <summary>A company from the CVR register, for the admin to pick.</summary>
public sealed record CompanyDto(string Name, string Cvr, string? Address);

/// <summary>
/// Searches the CVR register by name or number through apicvr.dk, a free, open source copy of the official
/// register, so the admin picks the school instead of typing its legal name and CVR number. Only a help:
/// both can always be typed by hand. The register also returns owners and contact details; never pass them on.
/// </summary>
public sealed partial class CompanyLookupService(HttpClient http, IMemoryCache cache, ILogger<CompanyLookupService> logger)
{
	private const int MaxMatches = 6;

	private static readonly TimeSpan CacheFor = TimeSpan.FromDays(1);

	/// <summary>Active companies that match, schools first. Null when the register can't be asked.</summary>
	public async Task<IReadOnlyList<CompanyDto>?> SearchAsync(string query, CancellationToken cancellationToken)
	{
		var name = Whitespace().Replace(query.Trim(), " ");
		var compact = name.Replace(" ", "", StringComparison.Ordinal);
		var byNumber = CvrNumber().IsMatch(compact);
		var path = byNumber ? $"api/v1/{compact}" : $"api/v1/search?name={Uri.EscapeDataString(name)}";
		var cacheKey = $"company-lookup:{path.ToLowerInvariant()}";

		if (cache.TryGetValue(cacheKey, out IReadOnlyList<CompanyDto>? cached))
		{
			return cached;
		}

		try
		{
			using var response = await http.GetAsync(path, cancellationToken);
			List<RegisterCompany> found = [];
			if (response.StatusCode != HttpStatusCode.NotFound)
			{
				response.EnsureSuccessStatusCode();
				found = byNumber
					? [(await response.Content.ReadFromJsonAsync<RegisterCompany>(cancellationToken))!]
					: (await response.Content.ReadFromJsonAsync<List<RegisterCompany>>(cancellationToken))!;
			}

			IReadOnlyList<CompanyDto> matches =
			[
				.. found
					.Where(c => c is { Vat: > 0, EndDate: null } && !string.IsNullOrWhiteSpace(c.Name))
					.OrderBy(Rank)
					.Take(MaxMatches)
					.Select(ToDto),
			];
			return cache.Set(cacheKey, matches, CacheFor);
		}
		catch (Exception ex) when (ex is HttpRequestException or JsonException
			|| (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
		{
			logger.LogWarning(ex, "Could not search the CVR register at apicvr.dk");
			return null;
		}
	}

	/// <summary>
	/// Schools first, then municipalities, which a folkeskole belongs to. A school's name also matches its
	/// support associations and sports clubs. Codes are from Dansk Branchekode.
	/// </summary>
	private static int Rank(RegisterCompany company) => company.IndustryCode switch
	{
		// 8520xx is grundskoler and specialskoler, 8531xx efterskoler and gymnasier.
		(>= 852000 and < 853000) or (>= 853100 and < 853200) => 0,
		841100 => 1,
		_ => 2,
	};

	private static CompanyDto ToDto(RegisterCompany company)
	{
		var city = $"{company.Zipcode:D4} {company.City}".Trim();
		var address = string.Join(", ", new[] { company.Address, city }.Where(part => !string.IsNullOrWhiteSpace(part)));
		return new CompanyDto(
			Whitespace().Replace(company.Name!.Trim(), " "),
			company.Vat.ToString("D8", System.Globalization.CultureInfo.InvariantCulture),
			address.Length > 0 ? address : null);
	}

	/// <param name="EndDate">Set when the company has closed.</param>
	private sealed record RegisterCompany(int Vat, string? Name, string? Address, int? Zipcode, string? City, string? EndDate, int? IndustryCode);

	[GeneratedRegex(@"\s+")]
	private static partial Regex Whitespace();

	[GeneratedRegex("^[0-9]{8}$")]
	private static partial Regex CvrNumber();
}
