using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Storage;
using static Skoleoverblikket.Api.Controllers.ContactDirectoryController;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Reads the forældre contact directory. Only reads: parents are written by <see cref="ParentService"/>.
/// The response records stay nested in <see cref="Controllers.ContactDirectoryController"/> so their OpenAPI
/// schema names, and with them the generated web client, are unchanged.
/// </summary>
public sealed class ContactDirectoryService(AppDbContext db, IObjectStorage storage)
{
	public enum Viewer
	{
		Admin,
		Staff,
		Parent,
	}

	/// <summary>
	/// Admin sees every parent with every field. Staff sees parents with <c>ShareContactInfo</c>. A parent sees
	/// co-class parents with <c>ShareContactInfo</c>, and of each only the children in a class shared with the caller.
	/// Address-protected parents show no contact details to anyone but admin.
	/// </summary>
	public async Task<List<ContactDirectoryParentDto>> GetDirectoryAsync(
		string subject,
		Viewer viewer,
		CancellationToken cancellationToken)
	{
		var parents = db.Parents.AsQueryable();
		HashSet<Guid>? visibleStudentIds = null;

		if (viewer == Viewer.Parent)
		{
			var myClassIds = db.Parents
				.Where(p => p.KeycloakSubject == subject)
				.SelectMany(p => p.Students.Select(s => s.ClassId));

			var coClassStudentIds = db.Students
				.Where(s => myClassIds.Contains(s.ClassId))
				.Select(s => s.Id);

			visibleStudentIds = await coClassStudentIds.ToHashSetAsync(cancellationToken);

			parents = parents.Where(p => p.ShareContactInfo && p.Students.Any(s => coClassStudentIds.Contains(s.Id)));
		}
		else if (viewer == Viewer.Staff)
		{
			parents = parents.Where(p => p.ShareContactInfo);
		}

		var rows = await parents
			.AsNoTracking()
			.OrderBy(p => p.Name)
			.Select(p => new
			{
				p.Id,
				p.Name,
				p.Phone,
				p.Address,
				p.PostalCode,
				p.City,
				p.Email,
				p.AvatarUrl,
				p.AdresseBeskyttet,
				Students = p.Students.Select(s => new ContactDirectoryStudentDto(s.Id, s.Name)).ToList(),
			})
			.ToListAsync(cancellationToken);

		return rows.Select(p =>
		{
			var hideDetails = p.AdresseBeskyttet && viewer != Viewer.Admin;
			// A co-class parent's other children (in an unrelated class) must not leak through
			// just because the parent row itself is visible.
			var students = p.Students
				.Where(s => visibleStudentIds is null || visibleStudentIds.Contains(s.Id))
				.OrderBy(s => s.Name)
				.ToList();
			return new ContactDirectoryParentDto(
				p.Id,
				p.Name,
				hideDetails ? null : p.Phone,
				hideDetails ? null : p.Address,
				hideDetails ? null : p.PostalCode,
				hideDetails ? null : p.City,
				hideDetails ? null : p.Email,
				storage.SignedUrl(p.AvatarUrl),
				students.Select(s => s.Name).ToList(),
				students);
		}).ToList();
	}
}
