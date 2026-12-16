using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Models;

/// <summary>
/// Cost of one call to the language model. Written by <see cref="Llm.LlmClient"/>, which sums the school's
/// month against its budget. Never holds the prompt or the answer.
/// </summary>
[Index(nameof(CreatedAt))]
public sealed class LlmUsage : ITenantScoped
{
	public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

	public Guid Id { get; set; }
	public Guid TenantId { get; set; }

	/// <summary>Keycloak subject of who asked, for features with a limit per person per day. Null when there is none.</summary>
	[StringLength(100)]
	public string? UserId { get; set; }

	/// <summary>Which feature made the call, e.g. "SchemaImport". Same key as in <c>Llm:Models</c>.</summary>
	[StringLength(50)]
	public required string Feature { get; set; }

	[StringLength(100)]
	public required string Model { get; set; }

	public long InputTokens { get; set; }
	public long OutputTokens { get; set; }

	[Precision(12, 6)]
	public decimal CostEur { get; set; }

	public DateTimeOffset CreatedAt { get; set; }
}
