using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Skoleoverblikket.Api.IntegrationTests.Infrastructure;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.IntegrationTests;

/// <summary>
/// Help articles (/api/v1/help-articles) that the "Hvad vil du?" box finds. Admins get the admin articles,
/// other staff the staff articles, parents and board get 403. Every article points to a page that exists in
/// the menu for the role it is served to, and so does every page linked in its steps, so a renamed or removed page
/// breaks this test, not Hanne.
/// </summary>
[ClassDataSource<ApiFactory>(Shared = SharedType.PerTestSession)]
public sealed partial class HelpArticlesTests(ApiFactory factory)
{
	private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

	private readonly ApiFactory _factory = factory;
	private readonly Guid _tenantId = Guid.NewGuid();

	[Before(Test)]
	public async Task SetUp() => await TestDataBuilder.CreateSchoolAsync(_factory.Services, _tenantId);

	[Test]
	public async Task EveryArticle_HasTitleKeywordsAndThreeToSixSteps()
	{
		var all = (await AdminArticlesAsync()).Concat(await StaffArticlesAsync()).DistinctBy(a => a.Slug).ToList();

		await Assert.That(all.Count).IsGreaterThanOrEqualTo(25);
		foreach (var article in all)
		{
			await Assert.That(article.Title).IsNotEmpty().Because(article.Slug);
			await Assert.That(article.Keywords.Count).IsGreaterThan(0).Because(article.Slug);
			var steps = StepRegex().Matches(article.Body).Count;
			await Assert.That(steps).IsBetween(3, 6).Because($"{article.Slug} has {steps} steps");
		}
	}

	[Test]
	public async Task Admin_GetsAdminArticles_AndNoStaffOnlyOnes()
	{
		var slugs = (await AdminArticlesAsync()).Select(a => a.Slug).ToList();

		await Assert.That(slugs).Contains("medarbejder-opret");
		await Assert.That(slugs).Contains("skoleaar-slut");
		await Assert.That(slugs).Contains("fejl-meld");
		await Assert.That(slugs).DoesNotContain("fravaer-mig");
	}

	[Test]
	public async Task Staff_GetsStaffArticles_AndNoAdminOnlyOnes()
	{
		var slugs = (await StaffArticlesAsync()).Select(a => a.Slug).ToList();

		await Assert.That(slugs).Contains("fravaer-mig");
		await Assert.That(slugs).Contains("ugeplan-skriv");
		await Assert.That(slugs).Contains("fejl-meld");
		await Assert.That(slugs).DoesNotContain("medarbejder-opret");
		await Assert.That(slugs).DoesNotContain("abonnement");
	}

	[Test]
	public async Task ParentAndBoard_AreForbidden()
	{
		await TestDataBuilder.CreateParentAsync(_factory.Services, _tenantId, "help-parent");
		await TestDataBuilder.CreateBoardMemberAsync(_factory.Services, _tenantId, "help-board");
		using var parent = CreateClient("help-parent");
		using var board = CreateClient("help-board");

		await Assert.That((await parent.GetAsync("/api/v1/help-articles")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That((await board.GetAsync("/api/v1/help-articles")).StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task EveryArticlePageAndLink_IsInTheMenuForTheRoleItIsServedTo()
	{
		var (adminPages, staffPages) = MenuPages();

		foreach (var (articles, menu) in new[] { (await AdminArticlesAsync(), adminPages), (await StaffArticlesAsync(), staffPages) })
		{
			foreach (var article in articles)
			{
				var targets = LinkRegex().Matches(article.Body).Select(m => m.Groups[1].Value).ToList();
				if (article.Page is { } page)
				{
					targets.Add(page);
				}

				foreach (var target in targets)
				{
					await Assert.That(menu).Contains(target).Because($"{article.Slug} points to {target}");
				}
			}
		}
	}

	/// <summary>
	/// Reads the sidebar's routes from web/src/components/nav/navItems.tsx. A page is in an admin's menu unless it
	/// is for parents or board only; staff see its staffTo, or its to when it isn't adminOnly.
	/// </summary>
	private static (HashSet<string> Admin, HashSet<string> Staff) MenuPages()
	{
		var source = File.ReadAllText(Path.Combine(RepoRoot(), "web", "src", "components", "nav", "navItems.tsx"));
		var admin = new HashSet<string>();
		var staff = new HashSet<string>();
		var starts = ToRegex().Matches(source).Select(m => m.Index).Append(source.Length).ToList();
		for (var i = 0; i < starts.Count - 1; i++)
		{
			var block = source[starts[i]..starts[i + 1]];
			var to = StripQuery(ToRegex().Match(block).Groups[1].Value);
			if (block.Contains("parentOnly: true") || block.Contains("boardOnly: true"))
			{
				continue;
			}

			admin.Add(to);
			var staffTo = StaffToRegex().Match(block);
			if (staffTo.Success)
			{
				staff.Add(StripQuery(staffTo.Groups[1].Value));
			}
			else if (!block.Contains("adminOnly: true"))
			{
				staff.Add(to);
			}
		}

		return (admin, staff);
	}

	private static string StripQuery(string path) => path.Split('?')[0];

	private static string RepoRoot()
	{
		var dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
		{
			dir = dir.Parent;
		}

		return dir?.FullName ?? throw new InvalidOperationException("Repo root (AGENTS.md) not found.");
	}

	private async Task<List<HelpArticleDto>> AdminArticlesAsync()
	{
		using var admin = CreateClient();
		return await GetArticlesAsync(admin);
	}

	private async Task<List<HelpArticleDto>> StaffArticlesAsync()
	{
		await TestDataBuilder.CreateStaffAsync(_factory.Services, _tenantId, "Thomas Lærer", keycloakSubject: "help-teacher");
		using var staff = CreateClient("help-teacher");
		return await GetArticlesAsync(staff);
	}

	private static async Task<List<HelpArticleDto>> GetArticlesAsync(HttpClient client)
	{
		var response = await client.GetAsync("/api/v1/help-articles");
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<List<HelpArticleDto>>(JsonOpts))!;
	}

	private HttpClient CreateClient(string? subject = null)
	{
		var client = _factory.CreateClient();
		client.DefaultRequestHeaders.Add("X-Test-TenantId", _tenantId.ToString());
		if (subject is not null)
		{
			client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
		}

		return client;
	}

	[GeneratedRegex(@"^\d+\. ", RegexOptions.Multiline)]
	private static partial Regex StepRegex();

	/// <summary>A Markdown link's target, as in [**Kalender**](/kalender).</summary>
	[GeneratedRegex(@"\]\(([^)]*)\)")]
	private static partial Regex LinkRegex();

	[GeneratedRegex(@"\bto: '([^']+)'")]
	private static partial Regex ToRegex();

	[GeneratedRegex(@"staffTo: '([^']+)'")]
	private static partial Regex StaffToRegex();
}
