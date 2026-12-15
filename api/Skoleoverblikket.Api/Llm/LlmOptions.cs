using System.ComponentModel.DataAnnotations;

namespace Skoleoverblikket.Api.Llm;

/// <summary>
/// The EU-hosted language model (docs/adr/ai-data-boundary.md). Any OpenAI-compatible API works; switching
/// model or provider is a config change. Without <see cref="ApiKey"/> the AI features are hidden.
/// </summary>
public sealed class LlmOptions
{
	public const string SectionName = "Llm";

	[Required, Url]
	public string BaseUrl { get; init; } = "";

	public string ApiKey { get; init; } = "";

	[Required]
	public string Model { get; init; } = "";

	/// <summary>Model per feature, when it isn't <see cref="Model"/>.</summary>
	public Dictionary<string, string> Models { get; init; } = [];

	/// <summary>What one paying school can use in a calendar month (UTC).</summary>
	[Range(0, 10_000)]
	public decimal PaidMonthlyBudgetEur { get; init; } = 10;

	/// <summary>The same for a school without a paid subscription: on trial, or with free access.</summary>
	[Range(0, 10_000)]
	public decimal FreeMonthlyBudgetEur { get; init; } = 3;

	/// <summary>Price per model, so the budgets can be enforced. Every model in use must have one.</summary>
	public Dictionary<string, LlmPrice> Prices { get; init; } = [];

	public string ModelFor(string feature) => Models.GetValueOrDefault(feature, Model);

	public bool EveryModelHasPrice() => Models.Values.Append(Model).All(model =>
		Prices.GetValueOrDefault(model) is { InputPerM: >= 0, OutputPerM: >= 0 });
}

/// <summary>EUR per million tokens. Null when left out, which is not the same as free.</summary>
public sealed class LlmPrice
{
	public decimal? InputPerM { get; init; }
	public decimal? OutputPerM { get; init; }

	public decimal Cost(long inputTokens, long outputTokens) =>
		(inputTokens * InputPerM!.Value + outputTokens * OutputPerM!.Value) / 1_000_000m;
}
