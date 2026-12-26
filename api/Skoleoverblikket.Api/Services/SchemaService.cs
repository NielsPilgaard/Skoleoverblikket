using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Tenancy;

namespace Skoleoverblikket.Api.Services;

public record SchemaDto(Guid Id, Guid ClassId, string Name, DateOnly? StartDate, DateOnly? EndDate);

public record SetDateRangeRequest(DateOnly? StartDate, DateOnly? EndDate);

public record CreateSchemaRequest([Required][MinLength(1)] string Name, Guid? CopyTimeSlotsFromSchemaId = null);

public record CopySchemaRequest([Required][MinLength(1)] string Name);

public record RenameSchemaRequest([Required][MinLength(1)] string Name);

/// <summary>The only writer of <see cref="Schema"/>. A lektion may only use a time slot its skema uses.</summary>
public sealed class SchemaService(AppDbContext db, ITenantContext tenant, TimeSlotService timeSlots)
{
	public enum DateRangeStatus { Ok, NotFound, StartAfterEnd }

	/// <summary>Null when the class doesn't exist.</summary>
	public async Task<SchemaDto?> CreateAsync(Guid classId, CreateSchemaRequest req, CancellationToken cancellationToken)
	{
		if (!await db.Classes.AnyAsync(c => c.Id == classId, cancellationToken))
		{
			return null;
		}

		var schema = Add(classId, req.Name);
		if (req.CopyTimeSlotsFromSchemaId is { } sourceId)
		{
			AddTimeSlotCopies(schema, await db.TimeSlots.AsNoTracking().Where(s => s.SchemaId == sourceId).ToListAsync(cancellationToken));
		}

		await db.SaveChangesAsync(cancellationToken);
		return ToDto(schema);
	}

	/// <summary>
	/// Copies a skema and its lektioner to a class, the same or another. The copy gets its own time slots unless
	/// the class already uses the same ones. Null when the skema or the target class doesn't exist.
	/// </summary>
	public async Task<SchemaDto?> CopyAsync(
		Guid classId, Guid schemaId, Guid targetClassId, CopySchemaRequest req, CancellationToken cancellationToken)
	{
		var source = await db.Schemas
			.AsNoTracking()
			.Include(s => s.Slots)
			.FirstOrDefaultAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken);
		if (source is null || !await db.Classes.AnyAsync(c => c.Id == targetClassId, cancellationToken))
		{
			return null;
		}

		var copy = Add(targetClassId, req.Name);

		var sourceTimeSlots = await timeSlots.GetUsedAsync(classId, schemaId, cancellationToken);
		var inherited = await timeSlots.GetUsedAsync(targetClassId, copy.Id, cancellationToken);
		var newIds = inherited.Select(s => s.Id).ToHashSet().SetEquals(sourceTimeSlots.Select(s => s.Id))
			? sourceTimeSlots.ToDictionary(s => s.Id, s => s.Id)
			: AddTimeSlotCopies(copy, sourceTimeSlots);

		foreach (var slot in source.Slots)
		{
			// Not in the source's own grid either, so there is no cell to copy it to.
			if (!newIds.TryGetValue(slot.TimeSlotId, out var timeSlotId))
			{
				continue;
			}

			db.SchemaSlots.Add(new SchemaSlot
			{
				Id = Guid.NewGuid(),
				TenantId = tenant.TenantId,
				SchemaId = copy.Id,
				TimeSlotId = timeSlotId,
				Weekday = slot.Weekday,
				CourseId = slot.CourseId,
				TeacherId = slot.TeacherId,
				RoomId = slot.RoomId,
				AideId = slot.AideId,
			});
		}

		await db.SaveChangesAsync(cancellationToken);
		return ToDto(copy);
	}

	public async Task<(DateRangeStatus Status, SchemaDto? Schema)> SetDateRangeAsync(
		Guid classId, Guid schemaId, SetDateRangeRequest req, CancellationToken cancellationToken)
	{
		var schema = await FindAsync(classId, schemaId, cancellationToken);
		if (schema is null)
		{
			return (DateRangeStatus.NotFound, null);
		}

		if (req.StartDate > req.EndDate)
		{
			return (DateRangeStatus.StartAfterEnd, null);
		}

		schema.StartDate = req.StartDate;
		schema.EndDate = req.EndDate;
		await db.SaveChangesAsync(cancellationToken);
		return (DateRangeStatus.Ok, ToDto(schema));
	}

	public async Task<SchemaDto?> RenameAsync(
		Guid classId, Guid schemaId, RenameSchemaRequest req, CancellationToken cancellationToken)
	{
		var schema = await FindAsync(classId, schemaId, cancellationToken);
		if (schema is null)
		{
			return null;
		}

		schema.Name = req.Name;
		await db.SaveChangesAsync(cancellationToken);
		return ToDto(schema);
	}

	/// <summary>The database deletes its lektioner and own time slots with it.</summary>
	public async Task<bool> DeleteAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken)
	{
		var schema = await FindAsync(classId, schemaId, cancellationToken);
		if (schema is null)
		{
			return false;
		}

		db.Schemas.Remove(schema);
		await db.SaveChangesAsync(cancellationToken);
		return true;
	}

	private Task<Schema?> FindAsync(Guid classId, Guid schemaId, CancellationToken cancellationToken) =>
		db.Schemas.FirstOrDefaultAsync(s => s.Id == schemaId && s.ClassId == classId, cancellationToken);

	private Schema Add(Guid classId, string name)
	{
		var schema = new Schema { Id = Guid.NewGuid(), TenantId = tenant.TenantId, ClassId = classId, Name = name };
		db.Schemas.Add(schema);
		return schema;
	}

	/// <summary>Gives the skema its own copy of the time slots. Returns old id → new id.</summary>
	private Dictionary<Guid, Guid> AddTimeSlotCopies(Schema schema, IReadOnlyList<TimeSlot> source)
	{
		var newIds = source.ToDictionary(s => s.Id, _ => Guid.NewGuid());
		db.TimeSlots.AddRange(source.Select(s => new TimeSlot
		{
			Id = newIds[s.Id],
			TenantId = tenant.TenantId,
			ClassId = schema.ClassId,
			SchemaId = schema.Id,
			SortOrder = s.SortOrder,
			StartTime = s.StartTime,
			EndTime = s.EndTime,
			Label = s.Label,
			IsBreak = s.IsBreak,
		}));
		return newIds;
	}

	private static SchemaDto ToDto(Schema s) => new(s.Id, s.ClassId, s.Name, s.StartDate, s.EndDate);
}
