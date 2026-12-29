using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Storage;
using Skoleoverblikket.Api.Tenancy;
using static Skoleoverblikket.Api.Controllers.StudentsController;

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
/// The one writer of <see cref="Student"/> (elev) rows. The older request and response records stay nested in
/// <see cref="Controllers.StudentsController"/> so their OpenAPI schema names, and with them the generated web client, are unchanged.
/// </summary>
public sealed class StudentService(
	AppDbContext db, ITenantContext tenant, ClassPermissionService classPermissions, IObjectStorage storage)
{
	public enum UpdateResult
	{
		Done,
		NotFound,
		ClassNotFound,
	}

	public enum AvatarResult
	{
		Done,
		NotFound,
		InvalidContentType,
		InvalidSize,
		InvalidKey,
	}

	/// <summary>A new elev from an import. The caller picks the id, so the parents can be linked to it.</summary>
	public sealed record StudentImport(Guid Id, string Name, Guid ClassId);

	private const long MaxAvatarBytes = 5 * 1024 * 1024;

	public Task<List<StudentDto>> GetAllAsync(Guid? classId, CancellationToken cancellationToken) =>
		db.Students
			.AsNoTracking()
			.Where(s => classId == null || s.ClassId == classId)
			.OrderBy(s => s.Class.Name)
			.ThenBy(s => s.Name)
			.Select(s => new StudentDto(s.Id, s.Name, s.ClassId, s.Class.Name, s.IsEnrolledInSfo, s.CreatedAt))
			.ToListAsync(cancellationToken);

	/// <summary>Null when the klasse doesn't exist at this school.</summary>
	public async Task<StudentDto?> CreateAsync(UpsertStudentRequest req, CancellationToken cancellationToken)
	{
		if (await ClassNameAsync(req.ClassId, cancellationToken) is not { } className)
		{
			return null;
		}

		var student = Add(Guid.NewGuid(), req.Name, req.ClassId, req.IsEnrolledInSfo);
		await db.SaveChangesAsync(cancellationToken);
		return ToDto(student, className);
	}

	/// <summary>Creates many elever in one save. Their klasser must already be saved.</summary>
	public async Task ImportAsync(IReadOnlyList<StudentImport> rows, CancellationToken cancellationToken)
	{
		foreach (var row in rows)
		{
			Add(row.Id, row.Name, row.ClassId, isEnrolledInSfo: false);
		}

		await db.SaveChangesAsync(cancellationToken);
	}

	public async Task<(UpdateResult Result, StudentDto? Student)> UpdateAsync(
		Guid id, UpsertStudentRequest req, CancellationToken cancellationToken)
	{
		var student = await db.Students.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
		if (student is null)
		{
			return (UpdateResult.NotFound, null);
		}

		if (await ClassNameAsync(req.ClassId, cancellationToken) is not { } className)
		{
			return (UpdateResult.ClassNotFound, null);
		}

		student.Name = req.Name;
		student.ClassId = req.ClassId;
		student.IsEnrolledInSfo = req.IsEnrolledInSfo;
		await db.SaveChangesAsync(cancellationToken);
		return (UpdateResult.Done, ToDto(student, className));
	}

	/// <summary>False when the elev doesn't exist.</summary>
	public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
	{
		var student = await db.Students.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
		if (student is null)
		{
			return false;
		}

		db.Students.Remove(student);
		await db.SaveChangesAsync(cancellationToken);
		return true;
	}

	/// <summary>A presigned upload URL for the elev's picture.</summary>
	public async Task<(AvatarResult Result, AvatarPresignResponse? Upload)> PresignAvatarAsync(
		Guid id, AvatarPresignRequest req, CancellationToken cancellationToken)
	{
		if (AvatarExtension(req.ContentType) is not { } extension)
		{
			return (AvatarResult.InvalidContentType, null);
		}

		if (req.FileSizeBytes is <= 0 or > MaxAvatarBytes)
		{
			return (AvatarResult.InvalidSize, null);
		}

		if (!await db.Students.AnyAsync(s => s.Id == id, cancellationToken))
		{
			return (AvatarResult.NotFound, null);
		}

		var key = $"{AvatarKeyPrefix(id)}{extension}";
		var (uploadUrl, _) = await storage.GeneratePresignedUploadUrlAsync(
			key, req.ContentType, req.FileSizeBytes, TimeSpan.FromMinutes(15), cancellationToken);
		return (AvatarResult.Done, new AvatarPresignResponse(uploadUrl, key));
	}

	/// <summary>Points the elev's picture at an upload from <see cref="PresignAvatarAsync"/>.</summary>
	public async Task<AvatarResult> SetAvatarAsync(Guid id, string objectKey, CancellationToken cancellationToken)
	{
		var student = await db.Students.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
		if (student is null)
		{
			return AvatarResult.NotFound;
		}

		if (!objectKey.StartsWith(AvatarKeyPrefix(id), StringComparison.Ordinal))
		{
			return AvatarResult.InvalidKey;
		}

		var (_, publicUrl) = await storage.GeneratePresignedUploadUrlAsync(
			objectKey, "image/jpeg", 1, TimeSpan.FromSeconds(1), cancellationToken);
		student.AvatarUrl = publicUrl;
		await db.SaveChangesAsync(cancellationToken);
		return AvatarResult.Done;
	}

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

	private Student Add(Guid id, string name, Guid classId, bool isEnrolledInSfo)
	{
		var student = new Student
		{
			Id = id,
			TenantId = tenant.TenantId,
			Name = name,
			ClassId = classId,
			IsEnrolledInSfo = isEnrolledInSfo,
		};
		db.Students.Add(student);
		return student;
	}

	private Task<string?> ClassNameAsync(Guid classId, CancellationToken cancellationToken) =>
		db.Classes.Where(c => c.Id == classId).Select(c => c.Name).FirstOrDefaultAsync(cancellationToken);

	private string AvatarKeyPrefix(Guid id) => $"avatars/{tenant.TenantId}/students/{id}";

	private static string? AvatarExtension(string contentType) => contentType switch
	{
		"image/jpeg" => ".jpg",
		"image/png" => ".png",
		"image/webp" => ".webp",
		_ => null,
	};

	private static StudentDto ToDto(Student s, string className) =>
		new(s.Id, s.Name, s.ClassId, className, s.IsEnrolledInSfo, s.CreatedAt);
}
