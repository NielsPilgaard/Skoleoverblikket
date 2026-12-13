using System.Collections.Concurrent;
using Microsoft.Extensions.AI;

namespace Skoleoverblikket.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Stands in for the language model. Shared by every test, so a test sets its answers for a marker only its
/// own prompts contain, such as a unique class name. Records the prompts it was sent.
/// </summary>
public sealed class StubChatClient : IChatClient
{
	private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _answers = new();
	private readonly ConcurrentQueue<string> _prompts = new();

	/// <summary>Answers in order. The last one repeats.</summary>
	public void Answer(string marker, params string[] answers) => _answers[marker] = new(answers);

	public List<string> Prompts(string marker) => [.. _prompts.Where(p => p.Contains(marker, StringComparison.Ordinal))];

	public Task<ChatResponse> GetResponseAsync(
		IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
	{
		var prompt = string.Join("\n", messages.Select(m => m.Text));
		_prompts.Enqueue(prompt);

		var answers = _answers.Single(a => prompt.Contains(a.Key, StringComparison.Ordinal)).Value;
		var answer = answers.Count > 1 && answers.TryDequeue(out var next) ? next : answers.First();
		return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer))
		{
			Usage = new UsageDetails { InputTokenCount = 1_000, OutputTokenCount = 1_000 },
		});
	}

	public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
		IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException();

	public object? GetService(Type serviceType, object? serviceKey = null) => null;

	public void Dispose()
	{
	}
}
