namespace Skoleoverblikket.LoadSeed;

/// <param name="Name">Made-up school name. Logins use the domain {slug}.test, which marks the school as generated.</param>
/// <param name="Students">Roughly how many students. Classes, staff, rooms and parents follow from it.</param>
/// <param name="AllLogins">Every staff member and parent gets a login; otherwise only the admin.</param>
/// <param name="UploadFiles">Upload a small PDF for every file row, so previews open.</param>
internal sealed record SchoolSpec(string Name, int Students, bool AllLogins, bool UploadFiles);

internal static class Presets
{
	/// <summary>For demo videos and trying features: a small and a typical friskole, everyone can log in.</summary>
	public static List<SchoolSpec> Demo() =>
	[
		new("Lærkely Friskole", 100, AllLogins: true, UploadFiles: true),
		new("Hyldebakkeskolen", 300, AllLogins: true, UploadFiles: true),
	];

	/// <summary>
	/// Task 80: large schools to measure, plus typical ones so the tenant filter picks one school among many.
	/// The typical schools only get an admin login.
	/// </summary>
	public static List<SchoolSpec> Load(int largeSchools, int typicalSchools) =>
	[
		.. Enumerable.Range(1, largeSchools).Select(i =>
			new SchoolSpec(i == 1 ? "Storskolen" : $"Storskolen {i}", 800, AllLogins: true, UploadFiles: false)),
		.. Enumerable.Range(1, typicalSchools).Select(i =>
			new SchoolSpec($"Typeskole {i:00}", 300, AllLogins: false, UploadFiles: false)),
	];
}
