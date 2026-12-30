using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Models;

public enum ScheduleImportKind
{
	Class,
	Course,
	Teacher,
	Room,

	/// <summary>A lesson number, "1" for the first of the day. Points at one of the school's time slots.</summary>
	Period,
}

/// <summary>
/// What a short name in the school's skemaprogram stands for here, e.g. fag "DA" is Dansk. An answer the admin gave
/// in an import, remembered so it is only given once.
/// </summary>
public sealed class ScheduleImportMatch : ITenantScoped, IEntityTypeConfiguration<ScheduleImportMatch>
{
	public Guid Id { get; set; }
	public Guid TenantId { get; set; }

	public ScheduleImportKind Kind { get; set; }

	/// <summary>The short name as the file has it.</summary>
	[StringLength(200)]
	public required string Key { get; set; }

	/// <summary>
	/// The fag, medarbejder, lokale or time slot. Null means it is left out of the import. Never a klasse: after
	/// årsrul "3A" is another one. No foreign key: it points at several tables, and an id that no longer exists is ignored.
	/// </summary>
	public Guid? TargetId { get; set; }

	public void Configure(EntityTypeBuilder<ScheduleImportMatch> builder) =>
		builder.HasIndex(m => new { m.TenantId, m.Kind, m.Key }).IsUnique();
}
