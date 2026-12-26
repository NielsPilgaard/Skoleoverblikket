using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace Skoleoverblikket.Api.Services;

/// <summary>A company from the CVR register, for the admin to confirm.</summary>
public sealed record CompanyDto(string Name, string Cvr, string? Address);

/// <summary>
/// Finds a school's legal name and CVR number through cvrapi.dk, so the admin doesn't have to type them.
/// Only a help: cvrapi.dk gives 50 free lookups a day, so the fields can always be filled in by hand.
/// </summary>
public sealed partial class CompanyLookupService(HttpClient http, IMemoryCache cache, ILogger<CompanyLookupService> logger)
{
	private const string PausedKey = "company-lookup:paused";

	/// <summary>cvrapi.dk blocks callers that keep asking after the quota is used, so wait before trying again.</summary>
	private static readonly TimeSpan PauseAfterRefusal = TimeSpan.FromHours(1);

	private static readonly TimeSpan CacheFor = TimeSpan.FromDays(1);

	/// <summary><see cref="Available"/> is false when the register could not be asked, as opposed to having no match.</summary>
	public sealed record Result(CompanyDto? Company, bool Available = true);

	/// <summary>Looks up a CVR number if the query is one, and otherwise the best match on name.</summary>
	public async Task<Result> FindAsync(string query, CancellationToken cancellationToken)
	{
		var compact = Whitespace().Replace(query, "");
		var search = CvrNumber().IsMatch(compact) ? $"vat={compact}" : $"name={Uri.EscapeDataString(query.Trim())}";
		var cacheKey = $"company-lookup:{search.ToLowerInvariant()}";

		if (cache.TryGetValue(cacheKey, out Result? cached))
		{
			return cached!;
		}

		if (cache.TryGetValue(PausedKey, out _))
		{
			return new Result(null, Available: false);
		}

		try
		{
			using var response = await http.GetAsync($"api?country=dk&version=6&{search}", cancellationToken);
			if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
			{
				logger.LogWarning("cvrapi.dk refused a lookup with {StatusCode}, pausing lookups", (int)response.StatusCode);
				cache.Set(PausedKey, true, PauseAfterRefusal);
				return new Result(null, Available: false);
			}

			// 400 is a CVR number that can't exist.
			if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest)
			{
				return cache.Set(cacheKey, new Result(null), CacheFor);
			}

			response.EnsureSuccessStatusCode();
			var company = await response.Content.ReadFromJsonAsync<CvrApiCompany>(cancellationToken);
			// "Not found" comes as a 200 with an error code. Any other code is a problem on their side or ours.
			if (company?.Error is { } error and not ("NOT_FOUND" or "INVALID_VAT"))
			{
				logger.LogWarning("cvrapi.dk answered a lookup with {Error}", error);
				return new Result(null, Available: false);
			}

			return cache.Set(cacheKey, new Result(ToDto(company)), CacheFor);
		}
		catch (Exception ex) when (ex is HttpRequestException or JsonException
			|| (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
		{
			logger.LogWarning(ex, "Could not look up a company at cvrapi.dk");
			return new Result(null, Available: false);
		}
	}

	private static CompanyDto? ToDto(CvrApiCompany? company)
	{
		if (company is not { Vat: { } vat, Name: { } name })
		{
			return null;
		}

		var city = $"{company.Zipcode} {company.City}".Trim();
		var address = string.Join(", ", new[] { company.Address, city }.Where(part => !string.IsNullOrWhiteSpace(part)));
		return new CompanyDto(name, vat.ToString("D8"), address.Length > 0 ? address : null);
	}

	private sealed record CvrApiCompany(int? Vat, string? Name, string? Address, string? Zipcode, string? City, string? Error);

	[GeneratedRegex(@"\s")]
	private static partial Regex Whitespace();

	[GeneratedRegex("^[0-9]{8}$")]
	private static partial Regex CvrNumber();
}
