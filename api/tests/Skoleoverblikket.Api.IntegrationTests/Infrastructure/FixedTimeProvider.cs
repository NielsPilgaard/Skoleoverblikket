namespace Skoleoverblikket.Api.IntegrationTests.Infrastructure;

/// <summary>A clock stopped at <paramref name="now"/>. Swap it in with <c>WithWebHostBuilder</c>.</summary>
public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
	public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
}
