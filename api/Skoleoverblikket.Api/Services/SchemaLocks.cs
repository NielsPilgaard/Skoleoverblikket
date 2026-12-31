using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Row locks on the skemaer, held until the caller's transaction ends. Always taken before any other lock, so two
/// requests can't wait for each other.
/// </summary>
public static class SchemaLocks
{
	/// <summary>
	/// Holds every skema of the school and its lektioner: nobody can change them, book a vikar, or write in the
	/// ugeplan for a lektion that has nothing yet.
	/// </summary>
	public static async Task HoldAllAsync(AppDbContext db, Guid tenantId, CancellationToken cancellationToken)
	{
		await db.Database.ExecuteSqlAsync(
			$"SELECT 1 FROM \"Schemas\" WHERE \"TenantId\" = {tenantId} ORDER BY \"Id\" FOR NO KEY UPDATE", cancellationToken);
		await db.Database.ExecuteSqlAsync(
			$"SELECT 1 FROM \"SchemaSlots\" WHERE \"TenantId\" = {tenantId} ORDER BY \"Id\" FOR UPDATE", cancellationToken);
	}

	/// <summary>Keeps anyone from changing who is on the skema's lektioner, but lets others do the same meanwhile.</summary>
	public static Task KeepStaffAsync(AppDbContext db, Guid tenantId, Guid schemaId, CancellationToken cancellationToken) =>
		db.Database.ExecuteSqlAsync(
			$"SELECT 1 FROM \"Schemas\" WHERE \"Id\" = {schemaId} AND \"TenantId\" = {tenantId} FOR SHARE", cancellationToken);
}
