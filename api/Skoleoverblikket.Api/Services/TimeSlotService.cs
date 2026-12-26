using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using static Skoleoverblikket.Api.Controllers.TimeSlotsController;

namespace Skoleoverblikket.Api.Services;

/// <summary>Reads the lektionsstruktur a schema uses: its own, else the class's, else the school's.</summary>
public sealed class TimeSlotService(AppDbContext db)
{
	/// <summary>In day order, breaks included. Null when the class has no such schema.</summary>
	public async Task<List<TimeSlotDto>?> GetForSchemaAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken)
	{
		if (!await db.Schemas.AnyAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken))
		{
			return null;
		}

		var used = await GetUsedAsync(classId, schemaId, cancellationToken);
		return used
			.Select(s => new TimeSlotDto(s.Id, s.ClassId, s.SortOrder, s.StartTime, s.EndTime, s.Label, s.IsBreak))
			.ToList();
	}

	/// <summary>
	/// The time slots a schema's lessons may use, in day order, breaks included.
	/// A schema that isn't saved yet has none of its own, so it gets what it would inherit.
	/// </summary>
	public async Task<List<TimeSlot>> GetUsedAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken)
	{
		var candidates = await db.TimeSlots
			.AsNoTracking()
			.Where(s => s.SchemaId == schemaId || (s.SchemaId == null && (s.ClassId == classId || s.ClassId == null)))
			.OrderBy(s => s.SortOrder)
			.ToListAsync(cancellationToken);

		return candidates
			.GroupBy(s => s.SchemaId is not null ? 0 : s.ClassId is not null ? 1 : 2)
			.MinBy(level => level.Key)?
			.ToList() ?? [];
	}
}
