using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Cache;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Email;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Storage;
using Skoleoverblikket.Api.Tenancy;
using Skoleoverblikket.LoadSeed;

// Usage (Aspire passes these; see the seed-* resources in the AppHost):
//   demo                                   Lærkely Friskole (~100 students) and Hyldebakkeskolen (~300)
//   load [--large-schools N] [--typical-schools N]   Storskolen (~800) and 20 typical schools (~300)
//   reset                                  delete every school this tool created
//   --prod                                 production, only as scripts/loadtest-prod.ps1 runs it
Console.OutputEncoding = System.Text.Encoding.UTF8;
var mode = args.FirstOrDefault() ?? "demo";
var largeSchools = IntArg("--large-schools", 1);
var typicalSchools = IntArg("--typical-schools", 20);
var prod = args.Contains("--prod");

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
	Args = args,
	ContentRootPath = AppContext.BaseDirectory,
});

if (prod)
{
	Target.EnsureProd(builder.Environment, builder.Configuration);
	Logins.UseRandomPassword();
}
else
{
	Target.EnsureLocal(builder.Environment, builder.Configuration);
}

builder.Services.AddTenancy();
builder.Services.AddFusionCacheDefaults();
builder.Services.AddDatabase(builder.Configuration);
builder.Services.AddOptions<KeycloakOptions>().BindConfiguration(KeycloakOptions.SectionName);
builder.Services.AddKeycloakAdmin();
builder.Services.AddEmail();
builder.Services.AddObjectStorage();
builder.Services.AddStripe();
builder.Services.AddDomainServices();
builder.Services.AddScoped<Logins>();
// The API's registrations pull in MVC pieces that only resolve in a web host; this tool never uses them.
builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = false }));

// The host is never started: no hosted services (email queue, retention jobs) run here.
using var host = builder.Build();
var services = host.Services;
var clock = Stopwatch.StartNew();
await Target.EnsureSameSchemaAsync(services);

var specs = mode switch
{
	"demo" => Presets.Demo(),
	"load" => Presets.Load(largeSchools, typicalSchools),
	"reset" => [],
	_ => throw new ArgumentException($"Unknown mode '{mode}'. Use demo, load or reset."),
};

if (mode == "reset")
{
	await Reset.DeleteGeneratedSchoolsAsync(services, onlyNames: null);
}
else
{
	// A re-run starts from scratch: the same names are deleted first, other generated schools stay.
	await Reset.DeleteGeneratedSchoolsAsync(services, onlyNames: [.. specs.Select(s => s.Name)]);
	foreach (var spec in specs)
	{
		await SchoolWriter.CreateAsync(services, spec);
	}
}

Console.WriteLine(prod
	? $"Done in {clock.Elapsed:mm\\:ss}. The password is in the login files."
	: $"Done in {clock.Elapsed:mm\\:ss}. Every login's password is \"{Logins.Password}\".");
return;

int IntArg(string name, int fallback)
{
	var index = Array.IndexOf(args, name);
	return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var value) ? value : fallback;
}
