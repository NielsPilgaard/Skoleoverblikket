using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Tenancy;
using static Skoleoverblikket.Api.Controllers.ParentsController;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Creates <see cref="Parent"/> rows and owns their link to elever. Logins, invitations and deletion are in
/// <see cref="ParentInvitationService"/>. The request and response records stay nested in
/// <see cref="Controllers.ParentsController"/> so their OpenAPI schema names, and with them the generated web client, are unchanged.
/// </summary>
public sealed class ParentService(AppDbContext db, ITenantContext tenant)
{
	public enum LinkResult
	{
		Linked,
		NotFound,
		AlreadyLinked,
	}

	public enum ContactResult
	{
		Done,
		NotFound,
		NameMissing,
		InvalidPhone,
		InvalidPostalCode,
	}

	/// <summary>
	/// One parent of one elev from an import. The caller picks the id of a new parent, so later rows
	/// (siblings) can point at it. Null leaves a field as it is. Phone and postal code are already checked.
	/// </summary>
	public sealed record ParentImport(
		Guid Id,
		bool IsNew,
		Guid StudentId,
		string? Name,
		string? Email,
		string? Phone,
		string? Address,
		string? PostalCode,
		string? City);

	public Task<List<ParentSummaryDto>> GetAllAsync(CancellationToken cancellationToken) =>
		db.Parents
			.AsNoTracking()
			.OrderBy(p => p.Name)
			.Select(p => new ParentSummaryDto(
				p.Id,
				p.Name,
				p.Email,
				p.Phone,
				p.Address,
				p.PostalCode,
				p.City,
				p.Students.Select(s => new StudentRefDto(s.Id, s.Name, s.ClassId, s.Class.Name)).ToList(),
				p.KeycloakSubject != null,
				// Expired ones too. The login exists from the moment of inviting, so this, not the login,
				// says whether a resend is still needed.
				db.ParentInvitations.Any(i => i.ParentId == p.Id && i.AcceptedAt == null),
				p.CreatedAt,
				p.AdresseBeskyttet))
			.ToListAsync(cancellationToken);

	public async Task<ParentDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken)
	{
		var parent = await db.Parents
			.AsNoTracking()
			.Where(p => p.Id == id)
			.Select(p => new ParentDto(
				p.Id,
				p.Name,
				p.Email,
				p.Phone,
				p.Address,
				p.PostalCode,
				p.City,
				p.Students.Select(s => new StudentRefDto(s.Id, s.Name, s.ClassId, s.Class.Name)).ToList(),
				p.KeycloakSubject != null,
				p.CreatedAt,
				p.AdresseBeskyttet,
				null))
			.FirstOrDefaultAsync(cancellationToken);
		if (parent is null)
		{
			return null;
		}

		var studentIds = parent.Students.Select(s => s.Id).ToList();
		var coParent = await db.Parents
			.AsNoTracking()
			.Where(p => p.Id != id && p.Students.Any(s => studentIds.Contains(s.Id)))
			.OrderBy(p => p.Name)
			.Select(p => new CoParentDto(p.Id, p.Name))
			.FirstOrDefaultAsync(cancellationToken);

		return parent with { CoParent = coParent };
	}

	/// <summary>
	/// Creates a parent linked to <paramref name="studentIds"/>. Null when one of them isn't an elev at this school.
	/// </summary>
	public async Task<Parent?> CreateAsync(
		string name, string email, string? keycloakSubject, IReadOnlyList<Guid> studentIds, CancellationToken cancellationToken)
	{
		var students = await db.Students.Where(s => studentIds.Contains(s.Id)).ToListAsync(cancellationToken);
		if (students.Count != studentIds.Count)
		{
			return null;
		}

		var parent = Add(Guid.NewGuid(), name, email);
		parent.KeycloakSubject = keycloakSubject;
		foreach (var student in students)
		{
			parent.Students.Add(student);
		}

		await db.SaveChangesAsync(cancellationToken);
		return parent;
	}

	/// <summary>Creates, updates and links many parents in one save. Their elever must already be saved.</summary>
	public async Task ImportAsync(IReadOnlyList<ParentImport> rows, CancellationToken cancellationToken)
	{
		var ids = rows.Where(r => !r.IsNew).Select(r => r.Id).Distinct().ToList();
		var parents = await db.Parents
			.Include(p => p.Students)
			.Where(p => ids.Contains(p.Id))
			.ToDictionaryAsync(p => p.Id, cancellationToken);

		var studentIds = rows.Select(r => r.StudentId).Distinct().ToList();
		var students = await db.Students
			.Where(s => studentIds.Contains(s.Id))
			.ToDictionaryAsync(s => s.Id, cancellationToken);

		foreach (var row in rows)
		{
			if (row.IsNew)
			{
				parents[row.Id] = Add(row.Id, row.Name ?? row.Email ?? "", row.Email ?? "");
			}

			var parent = parents[row.Id];
			parent.Name = row.Name ?? parent.Name;
			parent.Phone = row.Phone ?? parent.Phone;
			parent.Address = row.Address ?? parent.Address;
			parent.PostalCode = row.PostalCode ?? parent.PostalCode;
			parent.City = row.City ?? parent.City;

			if (parent.Students.All(s => s.Id != row.StudentId))
			{
				parent.Students.Add(students[row.StudentId]);
			}
		}

		await db.SaveChangesAsync(cancellationToken);
	}

	/// <summary>Links an elev to a parent. Both must be at this school.</summary>
	public async Task<LinkResult> LinkStudentAsync(Guid id, Guid studentId, CancellationToken cancellationToken)
	{
		var parent = await db.Parents.Include(p => p.Students).FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
		var student = await db.Students.FirstOrDefaultAsync(s => s.Id == studentId, cancellationToken);
		if (parent is null || student is null)
		{
			return LinkResult.NotFound;
		}

		if (parent.Students.Any(s => s.Id == studentId))
		{
			return LinkResult.AlreadyLinked;
		}

		parent.Students.Add(student);
		await db.SaveChangesAsync(cancellationToken);
		return LinkResult.Linked;
	}

	/// <summary>False when the parent doesn't exist or isn't linked to the elev.</summary>
	public async Task<bool> UnlinkStudentAsync(Guid id, Guid studentId, CancellationToken cancellationToken)
	{
		var parent = await db.Parents.Include(p => p.Students).FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
		if (parent?.Students.FirstOrDefault(s => s.Id == studentId) is not { } student)
		{
			return false;
		}

		parent.Students.Remove(student);
		await db.SaveChangesAsync(cancellationToken);
		return true;
	}

	/// <summary>False when the parent doesn't exist.</summary>
	public async Task<bool> SetAdresseBeskyttelseAsync(Guid id, bool adresseBeskyttet, CancellationToken cancellationToken)
	{
		var parent = await db.Parents.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
		if (parent is null)
		{
			return false;
		}

		parent.AdresseBeskyttet = adresseBeskyttet;
		await db.SaveChangesAsync(cancellationToken);
		return true;
	}

	public async Task<ContactResult> UpdateContactAsync(Guid id, UpdateParentContactRequest req, CancellationToken cancellationToken)
	{
		var parent = await db.Parents.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
		if (parent is null)
		{
			return ContactResult.NotFound;
		}

		var name = req.Name.Trim();
		if (name.Length == 0)
		{
			return ContactResult.NameMissing;
		}

		if (!ContactValidation.TryNormalizePhone(req.Phone, out var phone))
		{
			return ContactResult.InvalidPhone;
		}

		if (!ContactValidation.TryNormalizePostalCode(req.PostalCode, out var postalCode))
		{
			return ContactResult.InvalidPostalCode;
		}

		parent.Name = name;
		parent.Phone = phone;
		parent.Address = req.Address;
		parent.PostalCode = postalCode;
		parent.City = req.City;
		await db.SaveChangesAsync(cancellationToken);
		return ContactResult.Done;
	}

	private Parent Add(Guid id, string name, string email)
	{
		var parent = new Parent
		{
			Id = id,
			TenantId = tenant.TenantId,
			Name = name,
			Email = email,
		};
		db.Parents.Add(parent);
		return parent;
	}
}
