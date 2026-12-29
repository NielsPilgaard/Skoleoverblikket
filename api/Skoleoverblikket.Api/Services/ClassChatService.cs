using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Storage;
using static Skoleoverblikket.Api.Controllers.ClassChatController;

namespace Skoleoverblikket.Api.Services;

/// <summary>The caller's identity within the chat, resolved once per request.</summary>
public sealed record ClassChatCaller(SenderType SenderType, Guid Id, string Name, bool IsAdmin);

public enum ClassChatAccess
{
	Allowed,
	ClassNotFound,
	Forbidden,
}

/// <summary>
/// Klassechat. Who may read and moderate, and reading a thread's posts, live here so far; the other
/// <see cref="ClassChatController"/> endpoints move in when their logic changes.
/// The response records stay nested in the controller so their OpenAPI schema names,
/// and with them the generated web client, are unchanged.
/// </summary>
public sealed class ClassChatService(
	AppDbContext db,
	ClassMembershipService membership,
	FileUploadService uploads,
	IObjectStorage storage)
{
	/// <summary>
	/// Resolves the caller to a Parent or Staff row. An admin claim without a Staff row is
	/// rejected here — posting requires a real identity to attribute the message to.
	/// </summary>
	public async Task<ClassChatCaller?> ResolveCallerAsync(
		string? keycloakSubject, bool isParent, bool hasAdminRole, CancellationToken cancellationToken)
	{
		if (string.IsNullOrEmpty(keycloakSubject))
		{
			return null;
		}

		if (isParent)
		{
			var parent = await db.Parents.AsNoTracking()
				.Where(p => p.KeycloakSubject == keycloakSubject)
				.Select(p => new { p.Id, p.Name })
				.FirstOrDefaultAsync(cancellationToken);

			return parent is null ? null : new ClassChatCaller(SenderType.Parent, parent.Id, parent.Name, IsAdmin: false);
		}

		var staff = await db.Staff.AsNoTracking()
			.Where(s => s.KeycloakSubject == keycloakSubject)
			.Select(s => new { s.Id, s.Name, s.IsAdmin })
			.FirstOrDefaultAsync(cancellationToken);

		if (staff is null)
		{
			return null;
		}

		return new ClassChatCaller(SenderType.Staff, staff.Id, staff.Name, staff.IsAdmin || hasAdminRole);
	}

	/// <summary>Class ids the caller may read and post in. Admins get every klasse in the tenant.</summary>
	public async Task<List<Guid>> GetAccessibleClassIdsAsync(ClassChatCaller caller, CancellationToken cancellationToken)
	{
		if (caller.IsAdmin)
		{
			return await db.Classes.AsNoTracking().Select(c => c.Id).ToListAsync(cancellationToken);
		}

		return caller.SenderType == SenderType.Parent
			? await membership.GetClassIdsForParentAsync(caller.Id, cancellationToken)
			: await membership.GetClassIdsForStaffAsync(caller.Id, cancellationToken);
	}

	/// <summary>
	/// True when the caller can moderate any post in the klasse: tenant admins, and staff on the
	/// klasse's roster. Parents can only ever delete their own posts.
	/// </summary>
	public async Task<bool> CanModerateAsync(ClassChatCaller caller, Guid classId, CancellationToken cancellationToken)
	{
		if (caller.IsAdmin)
		{
			return true;
		}

		if (caller.SenderType != SenderType.Staff)
		{
			return false;
		}

		var rosterStaffIds = await membership.GetStaffIdsAsync(classId, cancellationToken);
		return rosterStaffIds.Contains(caller.Id);
	}

	/// <summary>
	/// One page of a klasse's posts. Page 1 holds the newest posts, so a long thread always opens on
	/// what was just written; within a page the posts are oldest first, the way a chat is read.
	/// </summary>
	public async Task<(ClassChatAccess Access, PagedResult<ClassChatMessageDto>? Messages)> GetMessagesAsync(
		ClassChatCaller caller, Guid classId, int page, int pageSize, CancellationToken cancellationToken)
	{
		pageSize = Math.Clamp(pageSize, 1, 100);
		page = Math.Max(page, 1);

		var classExists = await db.Classes.AsNoTracking().AnyAsync(c => c.Id == classId, cancellationToken);
		if (!classExists)
		{
			return (ClassChatAccess.ClassNotFound, null);
		}

		var classIds = await GetAccessibleClassIdsAsync(caller, cancellationToken);
		if (!classIds.Contains(classId))
		{
			return (ClassChatAccess.Forbidden, null);
		}

		var canModerate = await CanModerateAsync(caller, classId, cancellationToken);

		var query = db.ClassChatMessages.AsNoTracking()
			.Where(m => m.ClassId == classId && m.DeletedAt == null);

		var total = await query.CountAsync(cancellationToken);

		var skip = (long)(page - 1) * pageSize;
		if (skip > total)
		{
			skip = total;
		}

		var messages = await query
			.OrderByDescending(m => m.SentAt)
			.ThenByDescending(m => m.Id)
			.Skip((int)skip)
			.Take(pageSize)
			.Select(m => new
			{
				m.Id,
				m.SenderType,
				m.SenderId,
				m.Body,
				m.SentAt,
				Attachments = m.Attachments
					.Select(a => new { a.Id, a.FileName, a.ContentType, a.SizeBytes, a.StorageKey })
					.ToList(),
			})
			.ToListAsync(cancellationToken);
		messages.Reverse();

		var senders = await ResolveSenderNamesAsync(
			messages.Select(m => (m.SenderType, m.SenderId)), cancellationToken);

		var items = messages.Select(m =>
		{
			var sender = senders.GetValueOrDefault((m.SenderType, m.SenderId));
			var isOwn = m.SenderType == caller.SenderType && m.SenderId == caller.Id;

			return new ClassChatMessageDto(
				m.Id,
				m.SenderType,
				m.SenderId,
				sender.Name ?? "Ukendt",
				storage.SignedUrl(sender.AvatarUrl),
				m.Body,
				m.SentAt,
				isOwn || canModerate,
				m.Attachments
					.Select(a => new ClassChatAttachmentDto(a.Id, a.FileName, a.ContentType, a.SizeBytes, uploads.DownloadUrl(a.StorageKey)))
					.ToList());
		}).ToList();

		return (ClassChatAccess.Allowed, new PagedResult<ClassChatMessageDto>(items, total, page, pageSize));
	}

	/// <summary>Looks up display name + avatar for a mixed set of Parent/Staff sender ids.</summary>
	public async Task<Dictionary<(SenderType, Guid), (string? Name, string? AvatarUrl)>> ResolveSenderNamesAsync(
		IEnumerable<(SenderType SenderType, Guid SenderId)> senders,
		CancellationToken cancellationToken)
	{
		var list = senders.Distinct().ToList();
		var result = new Dictionary<(SenderType, Guid), (string? Name, string? AvatarUrl)>();
		if (list.Count == 0)
		{
			return result;
		}

		var parentIds = list.Where(s => s.SenderType == SenderType.Parent).Select(s => s.SenderId).ToList();
		var staffIds = list.Where(s => s.SenderType == SenderType.Staff).Select(s => s.SenderId).ToList();

		if (parentIds.Count > 0)
		{
			var parents = await db.Parents.AsNoTracking()
				.Where(p => parentIds.Contains(p.Id))
				.Select(p => new { p.Id, p.Name, p.AvatarUrl })
				.ToListAsync(cancellationToken);

			foreach (var p in parents)
			{
				result[(SenderType.Parent, p.Id)] = (p.Name, p.AvatarUrl);
			}
		}

		if (staffIds.Count > 0)
		{
			var staff = await db.Staff.AsNoTracking()
				.Where(s => staffIds.Contains(s.Id))
				.Select(s => new { s.Id, s.Name, s.AvatarUrl })
				.ToListAsync(cancellationToken);

			foreach (var s in staff)
			{
				result[(SenderType.Staff, s.Id)] = (s.Name, s.AvatarUrl);
			}
		}

		return result;
	}
}
