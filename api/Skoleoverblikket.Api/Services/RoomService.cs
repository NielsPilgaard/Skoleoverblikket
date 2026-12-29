using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Tenancy;
using ZiggyCreatures.Caching.Fusion;
using static Skoleoverblikket.Api.Controllers.RoomsController;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// The one writer of <see cref="Room"/> (lokale) rows. The request and response records stay nested in
/// <see cref="RoomsController"/> so their OpenAPI schema names, and with them the generated web client, are unchanged.
/// </summary>
public sealed class RoomService(AppDbContext db, ITenantContext tenant, IFusionCache cache)
{
	public Task<List<RoomDto>> GetAllAsync(CancellationToken cancellationToken) =>
		db.Rooms
			.AsNoTracking()
			.OrderBy(r => r.Name)
			.Select(r => new RoomDto(r.Id, r.Name, r.Capacity, r.Description))
			.ToListAsync(cancellationToken);

	public Task<RoomDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
		db.Rooms
			.AsNoTracking()
			.Where(r => r.Id == id)
			.Select(r => new RoomDto(r.Id, r.Name, r.Capacity, r.Description))
			.FirstOrDefaultAsync(cancellationToken);

	/// <summary>
	/// One lokale from an import. The caller picks the id of a new one, so later rows can point at it.
	/// Null leaves a field as it is, and an existing lokale keeps its name.
	/// </summary>
	public sealed record RoomImport(Guid Id, bool IsNew, string Name, string? Description, int? Capacity);

	/// <summary>Creates a lokale and clears the onboarding checklist cache, which counts rooms.</summary>
	public async Task<RoomDto> CreateRoomAsync(UpsertRoomRequest req, CancellationToken cancellationToken)
	{
		var room = Add(Guid.NewGuid(), req.Name, req.Capacity, req.Description);
		await db.SaveChangesAsync(cancellationToken);
		await cache.RemoveAsync(SchoolsController.OnboardingCacheKey(tenant.TenantId), token: cancellationToken);
		return new RoomDto(room.Id, room.Name, room.Capacity, room.Description);
	}

	public async Task<RoomDto?> UpdateRoomAsync(Guid id, UpsertRoomRequest req, CancellationToken cancellationToken)
	{
		var room = await db.Rooms.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
		if (room is null)
		{
			return null;
		}

		room.Name = req.Name;
		room.Capacity = req.Capacity;
		room.Description = req.Description;
		await db.SaveChangesAsync(cancellationToken);
		return new RoomDto(room.Id, room.Name, room.Capacity, room.Description);
	}

	/// <summary>Creates and updates many lokaler in one save. The caller refreshes the onboarding checklist, once per import.</summary>
	public async Task ImportAsync(IReadOnlyList<RoomImport> rows, CancellationToken cancellationToken)
	{
		var ids = rows.Where(r => !r.IsNew).Select(r => r.Id).ToList();
		var rooms = await db.Rooms.Where(r => ids.Contains(r.Id)).ToDictionaryAsync(r => r.Id, cancellationToken);

		foreach (var row in rows)
		{
			if (row.IsNew)
			{
				rooms[row.Id] = Add(row.Id, row.Name, row.Capacity, row.Description);
				continue;
			}

			var room = rooms[row.Id];
			room.Description = row.Description ?? room.Description;
			room.Capacity = row.Capacity ?? room.Capacity;
		}

		await db.SaveChangesAsync(cancellationToken);
	}

	/// <summary>Deletes a lokale and clears the onboarding checklist cache. Returns false when it doesn't exist.</summary>
	public async Task<bool> DeleteRoomAsync(Guid id, CancellationToken cancellationToken)
	{
		var room = await db.Rooms.FirstOrDefaultAsync(r => r.Id == id, cancellationToken);
		if (room is null)
		{
			return false;
		}

		db.Rooms.Remove(room);
		await db.SaveChangesAsync(cancellationToken);
		await cache.RemoveAsync(SchoolsController.OnboardingCacheKey(tenant.TenantId), token: cancellationToken);
		return true;
	}

	private Room Add(Guid id, string name, int? capacity, string? description)
	{
		var room = new Room
		{
			Id = id,
			TenantId = tenant.TenantId,
			Name = name,
			Capacity = capacity,
			Description = description,
		};
		db.Rooms.Add(room);
		return room;
	}
}
