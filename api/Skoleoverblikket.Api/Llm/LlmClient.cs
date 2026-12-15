using System.ClientModel;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.Llm;

public enum LlmStatus
{
	Ok,
	NotConfigured,
	/// <summary>The school has turned AI features off.</summary>
	Disabled,
	/// <summary>A paying school has used its month's budget.</summary>
	BudgetExceeded,
	/// <summary>A school without a paid subscription has used its smaller budget. Subscribing gives it more.</summary>
	FreeBudgetExceeded,
	/// <summary>The model couldn't be reached, or answered with something that isn't the requested JSON twice.</summary>
	Failed,
}

public sealed record LlmResult<T>(LlmStatus Status, T? Value = null)
	where T : class;

/// <summary>
/// The only way to call the language model: picks the feature's model, stops at the school's monthly
/// budget and records what each call cost. Tests replace <see cref="IChatClient"/> underneath it.
/// The input has to be <see cref="RedactedText"/>. The instructions are a plain string: never put personal data in them.
/// </summary>
public sealed class LlmClient(
	AppDbContext db,
	ITenantContext tenant,
	IChatClient chat,
	SubscriptionService subscriptions,
	IOptions<LlmOptions> options,
	TimeProvider time,
	ILogger<LlmClient> logger)
{
	private const int Attempts = 2;

	private static readonly TimeZoneInfo DanishTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

	/// <summary>For all attempts and their retries together: nginx waits 90 seconds for the API, and reading a scanned schedule comes first.</summary>
	private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(50);

	private readonly LlmOptions _options = options.Value;

	public bool IsConfigured => _options.ApiKey.Length > 0;

	/// <summary>Whether this school can use AI features: the model is set up and the school hasn't turned them off.</summary>
	public async Task<bool> IsAllowedAsync(CancellationToken cancellationToken) =>
		IsConfigured && await SchoolAllowsAiAsync(cancellationToken);

	/// <summary>One question, one typed answer. Asks again once if the answer isn't valid JSON.</summary>
	public Task<LlmResult<T>> CompleteAsync<T>(
		string feature, string instructions, RedactedText input, CancellationToken cancellationToken)
		where T : class =>
		CompleteAsync<T>(feature, instructions, input, userId: null, temperature: 0, cancellationToken);

	/// <summary>
	/// As above, recording who asked, for a limit per person (<see cref="CallsTodayAsync"/>). A higher
	/// <paramref name="temperature"/> gives a different answer to the same question.
	/// </summary>
	public async Task<LlmResult<T>> CompleteAsync<T>(
		string feature, string instructions, RedactedText input, string? userId, float temperature, CancellationToken cancellationToken)
		where T : class
	{
		if (!IsConfigured)
		{
			return new(LlmStatus.NotConfigured);
		}

		if (!await SchoolAllowsAiAsync(cancellationToken))
		{
			return new(LlmStatus.Disabled);
		}

		var isPaying = await subscriptions.IsPayingAsync(tenant.TenantId, cancellationToken);
		var budget = isPaying ? _options.PaidMonthlyBudgetEur : _options.FreeMonthlyBudgetEur;
		var model = _options.ModelFor(feature);
		List<ChatMessage> messages = [new(ChatRole.System, instructions), new(ChatRole.User, input.Value)];
		var chatOptions = new ChatOptions
		{
			ModelId = model,
			Temperature = temperature,
			MaxOutputTokens = 16_000,
			// Copying text into JSON needs no thinking. In the task 25 eval it was as accurate without, 3 times faster and under half the price.
			Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None },
		};

		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		deadline.CancelAfter(Deadline);

		for (var attempt = 1; attempt <= Attempts; attempt++)
		{
			if (await SpentThisMonthAsync(cancellationToken) >= budget)
			{
				logger.LogInformation("School {TenantId} has used its monthly LLM budget of {Budget} EUR; {Feature} refused",
					tenant.TenantId, budget, feature);
				return new(isPaying ? LlmStatus.BudgetExceeded : LlmStatus.FreeBudgetExceeded);
			}

			ChatResponse<T> response;
			try
			{
				response = await chat.GetResponseAsync<T>(messages, chatOptions, cancellationToken: deadline.Token);
			}
			catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
			{
				// Not the exception itself: the provider's error text may quote the prompt.
				logger.LogError("LLM call for {Feature} with {Model} failed: {Error} {Status}",
					feature, model, ex.GetType().Name, (ex as ClientResultException)?.Status);
				return new(LlmStatus.Failed);
			}

			await RecordUsageAsync(feature, model, userId, response.Usage);

			if (TryGetResult(response, out var value))
			{
				return new(LlmStatus.Ok, value);
			}

			logger.LogWarning("LLM answer for {Feature} with {Model} was not valid JSON (attempt {Attempt}, finish reason {FinishReason})",
				feature, model, attempt, response.FinishReason);
		}

		return new(LlmStatus.Failed);
	}

	/// <summary>How many calls this person has made to the feature since midnight, Danish time. A retry counts too.</summary>
	public Task<int> CallsTodayAsync(string feature, string userId, CancellationToken cancellationToken)
	{
		var danishToday = SchoolDayCalendar.DanishDate(time.GetUtcNow());
		var midnight = TimeZoneInfo.ConvertTimeToUtc(danishToday.ToDateTime(TimeOnly.MinValue), DanishTimeZone);
		var since = new DateTimeOffset(midnight, TimeSpan.Zero);
		return db.LlmUsages.CountAsync(u => u.UserId == userId && u.Feature == feature && u.CreatedAt >= since, cancellationToken);
	}

	/// <summary>Deletes usage rows older than <see cref="LlmUsage.Retention"/> for every school.</summary>
	public Task<int> PruneUsageAsync(DateTimeOffset now, CancellationToken cancellationToken)
	{
		var cutoff = (now - LlmUsage.Retention).ToUniversalTime();
		// Cross-tenant on purpose: run by the retention job, which has no school, and only deletes by age.
		return db.LlmUsages.IgnoreQueryFilters().Where(u => u.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
	}

	// School.TenantId has no column, so the tenant filter can't run on School. Matching on Id scopes it to this tenant.
	private Task<bool> SchoolAllowsAiAsync(CancellationToken cancellationToken) =>
		db.Schools.IgnoreQueryFilters().Where(s => s.Id == tenant.TenantId).Select(s => s.AllowAiFeatures).SingleOrDefaultAsync(cancellationToken);

	private Task<decimal> SpentThisMonthAsync(CancellationToken cancellationToken)
	{
		var now = time.GetUtcNow();
		var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
		return db.LlmUsages.Where(u => u.CreatedAt >= monthStart).SumAsync(u => u.CostEur, cancellationToken);
	}

	// No cancellation: the call is paid for even when the user has left the page.
	private async Task RecordUsageAsync(string feature, string model, string? userId, UsageDetails? usage)
	{
		var input = usage?.InputTokenCount ?? 0;
		var output = usage?.OutputTokenCount ?? 0;
		db.LlmUsages.Add(new LlmUsage
		{
			Id = Guid.NewGuid(),
			TenantId = tenant.TenantId,
			UserId = userId,
			Feature = feature,
			Model = model,
			InputTokens = input,
			OutputTokens = output,
			CostEur = _options.Prices[model].Cost(input, output),
			CreatedAt = time.GetUtcNow(),
		});
		await db.SaveChangesAsync(CancellationToken.None);
	}

	private static bool TryGetResult<T>(ChatResponse<T> response, [NotNullWhen(true)] out T? value)
		where T : class =>
		response.TryGetResult(out value) && value is not null;
}
