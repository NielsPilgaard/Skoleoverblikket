namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Decides which existing record an imported row is about. Exact on purpose, ignoring only case and
/// surrounding spaces: an import writes without anyone checking each match, unlike
/// <see cref="ScheduleMatcher"/>, whose guesses are shown as suggestions first.
/// </summary>
public static class ImportMatcher
{
	public sealed record Known(Guid Id, string Name, string? Email = null);

	/// <summary>
	/// <see cref="Id"/> is set when exactly one record fits. <see cref="IsAmbiguous"/> means several do,
	/// so the row must be skipped: picking one could change the wrong record, and creating one adds yet another.
	/// </summary>
	public readonly record struct Match(Guid? Id, bool IsAmbiguous);

	public static Match ByName(string name, IEnumerable<Known> known) =>
		Unique(known.Where(k => IsSame(k.Name, name)));

	public static Match ByEmail(string email, IEnumerable<Known> known) =>
		Unique(known.Where(k => IsSame(k.Email, email)));

	/// <summary>
	/// An email alone decides: a new one is a new person, even when the name is known (two teachers can be
	/// called Mette Hansen). The name only counts for a row without an email.
	/// </summary>
	public static Match ByEmailOrName(string? email, string name, IEnumerable<Known> known) =>
		email is null ? ByName(name, known) : ByEmail(email, known);

	private static Match Unique(IEnumerable<Known> matches)
	{
		var firstTwo = matches.Take(2).ToList();
		return new Match(firstTwo.Count == 1 ? firstTwo[0].Id : null, firstTwo.Count > 1);
	}

	private static bool IsSame(string? known, string wanted) =>
		string.Equals(known?.Trim(), wanted.Trim(), StringComparison.OrdinalIgnoreCase);
}
