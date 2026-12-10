using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Storage;

namespace Skoleoverblikket.Api.Services;

/// <summary>A parent on an elev's contact card. Phone, email and address are null when <see cref="AdresseBeskyttet"/>.</summary>
public sealed record StudentParentContactDto(
	Guid Id,
	string Name,
	string? Phone,
	string? Email,
	string? Address,
	string? PostalCode,
	string? City,
	string? AvatarUrl,
	bool AdresseBeskyttet);

public sealed record StudentDetailDto(
	Guid Id,
	string Name,
	string? AvatarUrl,
	Guid ClassId,
	string ClassName,
	Guid? ClassSchemaId,
	bool IsEnrolledInSfo,
	IReadOnlyList<StudentParentContactDto> Parents);

/// <summary>
/// Reads for the elev contact card. Create, edit and delete still live in the legacy
/// <c>StudentsController</c>.
/// </summary>
public sealed class StudentService(AppDbContext db, ClassPermissionService classPermissions, IObjectStorage storage)
{
	/// <summary>
	/// Null when the elev doesn't exist or is in a class the caller can't work with (the fravær rule).
	/// Nobody, admins included, gets the phone, email or address of an <c>AdresseBeskyttet</c> parent.
	/// </summary>
	public async Task<StudentDetailDto?> GetStudentAsync(
		Guid id, string? subject, bool isAdminRole, CancellationToken cancellationToken)
	{
		var query = db.Students.AsNoTracking().Where(s => s.Id == id);
		var allowed = await classPermissions.GetEditableClassIdsAsync(subject, isAdminRole, cancellationToken);
		if (allowed is not null)
		{
			query = query.Where(s => allowed.Contains(s.ClassId));
		}

		var student = await query
			.Select(s => new
			{
				s.Id,
				s.Name,
				s.AvatarUrl,
				s.ClassId,
				ClassName = s.Class.Name,
				s.IsEnrolledInSfo,
				Parents = s.Parents
					.OrderBy(p => p.Name)
					.Select(p => new { p.Id, p.Name, p.Phone, p.Email, p.Address, p.PostalCode, p.City, p.AvatarUrl, p.AdresseBeskyttet })
					.ToList(),
			})
			.FirstOrDefaultAsync(cancellationToken);
		if (student is null)
		{
			return null;
		}

		var schemaIds = await ActiveSchemas.ForClassesAsync(db, [student.ClassId], cancellationToken);
		var parents = student.Parents.Select(p =>
		{
			var hide = p.AdresseBeskyttet;
			return new StudentParentContactDto(
				p.Id,
				p.Name,
				hide ? null : p.Phone,
				hide ? null : p.Email,
				hide ? null : p.Address,
				hide ? null : p.PostalCode,
				hide ? null : p.City,
				storage.SignedUrl(p.AvatarUrl),
				p.AdresseBeskyttet);
		}).ToList();

		return new StudentDetailDto(
			student.Id,
			student.Name,
			storage.SignedUrl(student.AvatarUrl),
			student.ClassId,
			student.ClassName,
			schemaIds.GetValueOrDefault(student.ClassId),
			student.IsEnrolledInSfo,
			parents);
	}
}
