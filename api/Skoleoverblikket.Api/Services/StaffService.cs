using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Storage;
using Skoleoverblikket.Api.Tenancy;
using ZiggyCreatures.Caching.Fusion;
using static Skoleoverblikket.Api.Controllers.StaffController;
using static Skoleoverblikket.Api.Controllers.StaffMeController;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Staff members: list, look up, create, edit, admin access and delete. Admin is <see cref="Staff.IsAdmin"/>; the API
/// reads it on every request (SchoolRolesClaimsTransformer), so there's no Keycloak role to grant.
/// </summary>
public sealed class StaffService(
	AppDbContext db,
	ITenantContext tenant,
	SchoolLoginService logins,
	SubstituteService substitutes,
	IObjectStorage storage,
	IFusionCache cache,
	ILogger<StaffService> logger)
{
	public enum ChangeResult
	{
		Done,
		NotFound,
		EmailTaken,

		/// <summary>The staff member hasn't accepted their invitation, so has no login to make admin.</summary>
		NotAccepted,
		CannotRemoveOwnAdmin,
		LastAdmin,
	}

	public enum DeleteResult
	{
		Deleted,
		NotFound,
		Self,
		HasLessons,
		IsSubstitute,
	}

	public enum AvatarResult
	{
		Done,
		NotFound,
		InvalidContentType,
		InvalidSize,
		InvalidKey,
	}

	/// <summary>
	/// One staff member from an import. The caller picks the id of a new one, so later rows can point at it.
	/// Null leaves a field as it is.
	/// </summary>
	public sealed record StaffImport(
		int Row, Guid Id, bool IsNew, string? Name, string? Email, string? Phone, StaffRole? Role, bool? IsAdmin);

	private const long MaxAvatarBytes = 5 * 1024 * 1024;

	public Task<List<StaffDto>> GetAllAsync(CancellationToken cancellationToken) =>
		db.Staff.AsNoTracking()
			.OrderBy(s => s.Name)
			.Select(ToDtoExpression)
			.ToListAsync(cancellationToken);

	public Task<StaffDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
		db.Staff.AsNoTracking()
			.Where(s => s.Id == id)
			.Select(ToDtoExpression)
			.FirstOrDefaultAsync(cancellationToken);

	/// <summary>The staff member a login belongs to at this school, or null.</summary>
	public Task<StaffDto?> GetBySubjectAsync(string subject, CancellationToken cancellationToken) =>
		db.Staff.AsNoTracking()
			.Where(s => s.KeycloakSubject == subject)
			.Select(ToDtoExpression)
			.FirstOrDefaultAsync(cancellationToken);

	/// <summary>Null when another staff member already has the email.</summary>
	public async Task<StaffDto?> CreateAsync(UpsertStaffRequest req, CancellationToken cancellationToken)
	{
		if (await EmailTakenAsync(req.Email, exceptId: null, cancellationToken))
		{
			return null;
		}

		var staff = Add(Guid.NewGuid(), req.Name, req.Email, req.Phone, req.Role, req.IsAdmin);
		await db.SaveChangesAsync(cancellationToken);
		await cache.RemoveAsync(SchoolsController.OnboardingCacheKey(tenant.TenantId), token: cancellationToken);
		return ToDto(staff);
	}

	public async Task<(ChangeResult Result, StaffDto? Staff)> UpdateAsync(
		Guid id, UpsertStaffRequest req, string? currentSubject, CancellationToken cancellationToken)
	{
		var staff = await db.Staff.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
		if (staff is null)
		{
			return (ChangeResult.NotFound, null);
		}

		if (req.Email != staff.Email && await EmailTakenAsync(req.Email, exceptId: id, cancellationToken))
		{
			return (ChangeResult.EmailTaken, null);
		}

		// Admin rules only apply to someone with a login; before that IsAdmin is just a setting for the invite.
		if (staff.IsAdmin != req.IsAdmin && staff.KeycloakSubject is not null
			&& await CheckAdminChangeAsync(staff, req.IsAdmin, currentSubject, cancellationToken) is { } refused)
		{
			return (refused, null);
		}

		staff.Name = req.Name;
		staff.Email = req.Email;
		staff.Phone = req.Phone;
		staff.Role = req.Role;
		staff.IsAdmin = req.IsAdmin;
		await db.SaveChangesAsync(cancellationToken);

		return (ChangeResult.Done, ToDto(staff));
	}

	/// <summary>
	/// Creates and updates many staff members in one save. An admin change the rules refuse is left out and
	/// returned with its row number; the rest of the row still counts. The caller refreshes the onboarding
	/// checklist, once per import.
	/// </summary>
	public async Task<List<(int Row, ChangeResult Refused)>> ImportAsync(
		IReadOnlyList<StaffImport> rows, string? currentSubject, CancellationToken cancellationToken)
	{
		var ids = rows.Where(r => !r.IsNew).Select(r => r.Id).ToList();
		var staffById = await db.Staff.Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, cancellationToken);
		// Counted once and kept up to date here: nothing is saved until every row is done.
		var adminCount = await db.Staff.CountAsync(s => s.IsAdmin, cancellationToken);
		var refusedRows = new List<(int Row, ChangeResult Refused)>();

		foreach (var row in rows)
		{
			if (row.IsNew)
			{
				var isNewAdmin = row.IsAdmin ?? false;
				staffById[row.Id] = Add(
					row.Id, row.Name ?? row.Email ?? "", row.Email, row.Phone, row.Role ?? StaffRole.Teacher, isNewAdmin);
				adminCount += isNewAdmin ? 1 : 0;
				continue;
			}

			var staff = staffById[row.Id];
			staff.Name = row.Name ?? staff.Name;
			staff.Phone = row.Phone ?? staff.Phone;
			staff.Role = row.Role ?? staff.Role;

			if (row.IsAdmin is not { } isAdmin || isAdmin == staff.IsAdmin)
			{
				continue;
			}

			if (staff.KeycloakSubject is not null && CheckAdminChange(staff, isAdmin, currentSubject, adminCount) is { } refused)
			{
				refusedRows.Add((row.Row, refused));
				continue;
			}

			staff.IsAdmin = isAdmin;
			adminCount += isAdmin ? 1 : -1;
		}

		await db.SaveChangesAsync(cancellationToken);
		return refusedRows;
	}

	public async Task<(ChangeResult Result, StaffDto? Staff)> SetAdminAsync(
		Guid id, bool isAdmin, string? currentSubject, CancellationToken cancellationToken)
	{
		var staff = await db.Staff.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
		if (staff is null)
		{
			return (ChangeResult.NotFound, null);
		}

		if (staff.KeycloakSubject is null)
		{
			return (ChangeResult.NotAccepted, null);
		}

		if (staff.IsAdmin == isAdmin)
		{
			return (ChangeResult.Done, ToDto(staff));
		}

		if (await CheckAdminChangeAsync(staff, isAdmin, currentSubject, cancellationToken) is { } refused)
		{
			return (refused, null);
		}

		staff.IsAdmin = isAdmin;
		await db.SaveChangesAsync(cancellationToken);

		return (ChangeResult.Done, ToDto(staff));
	}

	/// <returns>With IsSubstitute, the lektioner they must be taken off first.</returns>
	public async Task<(DeleteResult Result, IReadOnlyList<SubstituteBooking> Bookings)> DeleteAsync(Guid id, string? currentSubject, CancellationToken cancellationToken)
	{
		var staff = await db.Staff.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
		if (staff is null)
		{
			return (DeleteResult.NotFound, []);
		}

		if (!string.IsNullOrWhiteSpace(staff.KeycloakSubject) && staff.KeycloakSubject == currentSubject)
		{
			return (DeleteResult.Self, []);
		}

		if (await db.SchemaSlots.AnyAsync(LessonStaff.Includes(id), cancellationToken))
		{
			return (DeleteResult.HasLessons, []);
		}

		// Past weeks count too: without the vikar, the ugeplan would say the absent person was there.
		await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
		if (await substitutes.RemoveHiddenBookingsAsync(id, cancellationToken) is { Count: > 0 } bookings)
		{
			return (DeleteResult.IsSubstitute, bookings);
		}

		if (!string.IsNullOrWhiteSpace(staff.KeycloakSubject))
		{
			try
			{
				await logins.DeleteIfUnusedAsync(staff.KeycloakSubject, staff.Id, cancellationToken);
			}
			catch (KeycloakException ex)
			{
				logger.LogWarning(ex, "Could not delete Keycloak account for staff {StaffId}; DB record will still be removed", id);
			}
		}

		db.Staff.Remove(staff);
		await db.SaveChangesAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
		await cache.RemoveAsync(SchoolsController.OnboardingCacheKey(tenant.TenantId), token: cancellationToken);
		return (DeleteResult.Deleted, []);
	}

	/// <summary>A presigned upload URL for the signed-in staff member's own profile picture.</summary>
	public async Task<(AvatarResult Result, AvatarPresignResponse? Upload)> PresignAvatarAsync(
		string? subject, AvatarPresignRequest req, CancellationToken cancellationToken)
	{
		if (AvatarExtension(req.ContentType) is not { } ext)
		{
			return (AvatarResult.InvalidContentType, null);
		}

		if (req.FileSizeBytes is <= 0 or > MaxAvatarBytes)
		{
			return (AvatarResult.InvalidSize, null);
		}

		var staff = await db.Staff.AsNoTracking()
			.Where(s => s.KeycloakSubject == subject)
			.Select(s => new { s.Id, s.TenantId })
			.FirstOrDefaultAsync(cancellationToken);
		if (staff is null)
		{
			return (AvatarResult.NotFound, null);
		}

		var key = $"{AvatarKeyPrefix(staff.TenantId, staff.Id)}{ext}";
		var (uploadUrl, _) = await storage.GeneratePresignedUploadUrlAsync(
			key, req.ContentType, req.FileSizeBytes, TimeSpan.FromMinutes(15), cancellationToken);

		return (AvatarResult.Done, new AvatarPresignResponse(uploadUrl, key));
	}

	/// <summary>Points the signed-in staff member's profile picture at an upload from <see cref="PresignAvatarAsync"/>.</summary>
	public async Task<AvatarResult> SetAvatarAsync(string? subject, string objectKey, CancellationToken cancellationToken)
	{
		var staff = await db.Staff.FirstOrDefaultAsync(s => s.KeycloakSubject == subject, cancellationToken);
		if (staff is null)
		{
			return AvatarResult.NotFound;
		}

		if (!objectKey.StartsWith(AvatarKeyPrefix(staff.TenantId, staff.Id), StringComparison.Ordinal))
		{
			return AvatarResult.InvalidKey;
		}

		var (_, publicUrl) = await storage.GeneratePresignedUploadUrlAsync(
			objectKey, "image/jpeg", 1, TimeSpan.FromHours(24 * 365), cancellationToken);

		staff.AvatarUrl = publicUrl;
		await db.SaveChangesAsync(cancellationToken);
		return AvatarResult.Done;
	}

	private static string AvatarKeyPrefix(Guid tenantId, Guid staffId) => $"avatars/{tenantId}/staff/{staffId}";

	private static string? AvatarExtension(string contentType) => contentType switch
	{
		"image/jpeg" => ".jpg",
		"image/png" => ".png",
		"image/webp" => ".webp",
		_ => null,
	};

	private Staff Add(Guid id, string name, string? email, string? phone, StaffRole role, bool isAdmin)
	{
		var staff = new Staff
		{
			Id = id,
			TenantId = tenant.TenantId,
			Name = name,
			Email = email,
			Phone = phone,
			Role = role,
			IsAdmin = isAdmin,
		};
		db.Staff.Add(staff);
		return staff;
	}

	private async Task<ChangeResult?> CheckAdminChangeAsync(
		Staff staff, bool newIsAdmin, string? currentSubject, CancellationToken cancellationToken) =>
		CheckAdminChange(staff, newIsAdmin, currentSubject, await db.Staff.CountAsync(s => s.IsAdmin, cancellationToken));

	/// <summary>Why the change isn't allowed, or null when it is.</summary>
	private static ChangeResult? CheckAdminChange(Staff staff, bool newIsAdmin, string? currentSubject, int adminCount)
	{
		if (newIsAdmin)
		{
			return null;
		}

		if (staff.KeycloakSubject is not null && staff.KeycloakSubject == currentSubject)
		{
			return ChangeResult.CannotRemoveOwnAdmin;
		}

		return adminCount <= 1 ? ChangeResult.LastAdmin : null;
	}

	private async Task<bool> EmailTakenAsync(string? email, Guid? exceptId, CancellationToken cancellationToken) =>
		!string.IsNullOrWhiteSpace(email)
		&& await db.Staff.AnyAsync(s => s.Id != exceptId && s.Email == email, cancellationToken);

	private static readonly Expression<Func<Staff, StaffDto>> ToDtoExpression =
		s => new StaffDto(s.Id, s.Name, s.Email, s.Phone, s.Role, s.IsAdmin, s.KeycloakSubject);

	private static readonly Func<Staff, StaffDto> ToDto = ToDtoExpression.Compile();
}
