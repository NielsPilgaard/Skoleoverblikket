using System.Text;

namespace Skoleoverblikket.LoadSeed;

/// <summary>Danish-looking made-up names. Combinations are random, so no generated person is a real one.</summary>
internal static class Names
{
	private static readonly string[] Boys =
	[
		"Noah", "William", "Oscar", "Carl", "Alfred", "Emil", "Valdemar", "Lucas", "Aksel", "Malthe", "Viggo", "Arthur",
		"Theo", "August", "Elias", "Magnus", "Victor", "Oliver", "Frederik", "Anton", "Johan", "Felix", "Liam", "Storm",
		"Konrad", "Otto", "Hugo", "Villads", "Bertram", "Asger", "Mikkel", "Sebastian", "Marius", "Bastian", "Albert",
		"Yusuf", "Ali", "Adam", "Mateusz",
	];

	private static readonly string[] Girls =
	[
		"Ida", "Emma", "Alma", "Freja", "Clara", "Ella", "Agnes", "Karla", "Sofia", "Olivia", "Asta", "Luna", "Anna",
		"Laura", "Josefine", "Nora", "Ellie", "Isabella", "Mathilde", "Lærke", "Frida", "Marie", "Liva", "Esther",
		"Vilma", "Signe", "Ingrid", "Silje", "Lily", "Merle", "Aya", "Zainab", "Elif", "Zofia", "Dagmar", "Gry",
	];

	private static readonly string[] Men =
	[
		"Mads", "Martin", "Thomas", "Jesper", "Rasmus", "Søren", "Michael", "Anders", "Christian", "Jacob", "Kasper",
		"Morten", "Lars", "Henrik", "Peter", "Jens", "Niels", "Kristian", "Simon", "Jonas", "Brian", "Kenneth",
		"Daniel", "Nikolaj", "Torben", "Ole", "Bo", "Steffen", "Ahmad", "Mohammad", "Piotr",
	];

	private static readonly string[] Women =
	[
		"Mette", "Anne", "Camilla", "Louise", "Maria", "Line", "Sara", "Marianne", "Pernille", "Signe", "Julie", "Stine",
		"Trine", "Helle", "Charlotte", "Rikke", "Lene", "Susanne", "Katrine", "Maja", "Christina", "Tina", "Birgitte",
		"Lise", "Dorthe", "Gitte", "Karina", "Malene", "Fatima", "Leyla", "Agnieszka",
	];

	private static readonly string[] Surnames =
	[
		"Nielsen", "Jensen", "Hansen", "Pedersen", "Andersen", "Christensen", "Larsen", "Sørensen", "Rasmussen",
		"Jørgensen", "Petersen", "Madsen", "Kristensen", "Olsen", "Thomsen", "Christiansen", "Poulsen", "Johansen",
		"Møller", "Mortensen", "Knudsen", "Jakobsen", "Mikkelsen", "Lauridsen", "Frederiksen", "Laursen", "Holm",
		"Schmidt", "Kjær", "Bach", "Lund", "Dahl", "Vestergaard", "Østergaard", "Iversen", "Jeppesen", "Damgaard",
		"Bertelsen", "Overgaard", "Skov", "Toft", "Nygaard", "Kjeldsen", "Bruun", "Lindholm", "Ravn", "Winther",
		"Klausen", "Mølgaard", "Brandt", "Juhl", "Hald", "Yilmaz", "Hussein", "Nowak", "Nguyen", "Ahmadi",
	];

	public static string Surname(Random random) => Pick(random, Surnames);

	public static string Child(Random random) => random.Next(2) == 0 ? Pick(random, Boys) : Pick(random, Girls);

	public static string Adult(Random random, bool woman) => woman ? Pick(random, Women) : Pick(random, Men);

	public static T Pick<T>(Random random, IReadOnlyList<T> items) => items[random.Next(items.Count)];

	/// <summary>"Lærkely Friskole" → "laerkely-friskole", for login domains.</summary>
	public static string Slug(string text)
	{
		var slug = new StringBuilder();
		foreach (var c in text.ToLowerInvariant())
		{
			slug.Append(c switch
			{
				'æ' => "ae",
				'ø' => "oe",
				'å' => "aa",
				' ' or '-' => "-",
				_ when char.IsAsciiLetterOrDigit(c) => c.ToString(),
				_ => "",
			});
		}

		return slug.ToString();
	}
}
