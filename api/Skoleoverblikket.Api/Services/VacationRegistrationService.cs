using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Controllers;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Tenancy;
using static Skoleoverblikket.Api.Controllers.VacationRegistrationController;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// The one writer of <see cref="VacationRegistrationWindow"/> (ferieindmelding) rows. The request and response
/// records stay nested in <see cref="VacationRegistrationController"/> so their OpenAPI schema names, and with
/// them the generated web client, are unchanged.
/// </summary>
public sealed class VacationRegistrationService(AppDbContext db, ITenantContext tenant, INotificationService notifications, TimeProvider time)
{
	/// <summary>
	/// Windows parents can register in today: open, with the deadline not yet passed. The deadline is a Danish
	/// date, so it ends at midnight Danish time, not midnight UTC.
	/// </summary>
	public async Task<List<WindowDto>> GetOpenWindowsAsync(CancellationToken cancellationToken)
	{
		var today = Today();
		return await db.VacationRegistrationWindows
			.AsNoTracking()
			.Where(w => w.IsOpen && w.RegistrationDeadline >= today)
			.OrderBy(w => w.RegistrationDeadline)
			.Select(w => new WindowDto(
				w.Id, w.Title, w.RegistrationDeadline, w.CareStartDate, w.CareEndDate,
				w.Granularity, w.IsOpen, w.Entries.Count, w.CreatedAt))
			.ToListAsync(cancellationToken);
	}

	/// <summary>Creates a window and, if it starts open, notifies every parent at the school.</summary>
	public async Task<WindowDto> CreateWindowAsync(CreateWindowRequest req, CancellationToken cancellationToken)
	{
		var window = new VacationRegistrationWindow
		{
			Id = Guid.NewGuid(),
			TenantId = tenant.TenantId,
			Title = req.Title,
			RegistrationDeadline = req.RegistrationDeadline,
			CareStartDate = req.CareStartDate,
			CareEndDate = req.CareEndDate,
			Granularity = req.Granularity,
			IsOpen = req.IsOpen,
		};

		db.VacationRegistrationWindows.Add(window);
		await db.SaveChangesAsync(cancellationToken);

		if (window.IsOpen)
		{
			await NotifyAllParentsAsync(window);
		}

		return new WindowDto(
			window.Id, window.Title, window.RegistrationDeadline, window.CareStartDate, window.CareEndDate,
			window.Granularity, window.IsOpen, 0, window.CreatedAt);
	}

	/// <summary>Updates a window and notifies every parent when it goes from closed to open. False if not found.</summary>
	public async Task<bool> UpdateWindowAsync(Guid id, UpdateWindowRequest req, CancellationToken cancellationToken)
	{
		var window = await db.VacationRegistrationWindows
			.FirstOrDefaultAsync(w => w.Id == id, cancellationToken);

		if (window is null)
		{
			return false;
		}

		var wasOpen = window.IsOpen;

		window.Title = req.Title;
		window.RegistrationDeadline = req.RegistrationDeadline;
		window.CareStartDate = req.CareStartDate;
		window.CareEndDate = req.CareEndDate;
		window.Granularity = req.Granularity;
		window.IsOpen = req.IsOpen;

		await db.SaveChangesAsync(cancellationToken);

		if (!wasOpen && window.IsOpen)
		{
			await NotifyAllParentsAsync(window);
		}

		return true;
	}

	/// <summary>Deletes a window. False if not found.</summary>
	public async Task<bool> DeleteWindowAsync(Guid id, CancellationToken cancellationToken)
	{
		var window = await db.VacationRegistrationWindows
			.FirstOrDefaultAsync(w => w.Id == id, cancellationToken);

		if (window is null)
		{
			return false;
		}

		db.VacationRegistrationWindows.Remove(window);
		await db.SaveChangesAsync(cancellationToken);
		return true;
	}

	/// <summary>
	/// The calling parent's children with their entry in the window, if any. NotYourChild when the login has no
	/// parent profile, NotFound when the window doesn't exist.
	/// </summary>
	public async Task<(VacationEntryResult Result, IReadOnlyList<MyEntryDto> Entries)> GetMyEntriesAsync(
		Guid windowId, string? parentSubject, CancellationToken cancellationToken)
	{
		if (parentSubject is null)
		{
			return (VacationEntryResult.NotYourChild, []);
		}

		var students = await db.Parents
			.AsNoTracking()
			.Where(p => p.KeycloakSubject == parentSubject)
			.Select(p => p.Students.Select(s => new { s.Id, s.Name }).ToList())
			.FirstOrDefaultAsync(cancellationToken);

		if (students is null)
		{
			return (VacationEntryResult.NotYourChild, []);
		}

		if (!await db.VacationRegistrationWindows.AnyAsync(w => w.Id == windowId, cancellationToken))
		{
			return (VacationEntryResult.NotFound, []);
		}

		var studentIds = students.Select(s => s.Id).ToList();
		var existingEntries = await db.VacationRegistrationEntries
			.AsNoTracking()
			.Where(e => e.WindowId == windowId && studentIds.Contains(e.StudentId))
			.Select(e => new { e.StudentId, e.SelectedDates, e.Note, e.SubmittedAt })
			.ToDictionaryAsync(e => e.StudentId, cancellationToken);

		var result = students
			.OrderBy(s => s.Name)
			.Select(s =>
			{
				existingEntries.TryGetValue(s.Id, out var entry);
				return new MyEntryDto(
					s.Id,
					s.Name,
					entry is null || entry.SelectedDates == string.Empty
						? []
						: entry.SelectedDates.Split(',', StringSplitOptions.RemoveEmptyEntries),
					entry?.Note,
					entry?.SubmittedAt);
			})
			.ToList();

		return (VacationEntryResult.Saved, result);
	}

	/// <summary>Creates or replaces the calling parent's entry for their child while the window is open.</summary>
	public async Task<VacationEntryResult> UpsertEntryAsync(
		Guid windowId, Guid studentId, UpsertEntryRequest req, string? parentSubject, CancellationToken cancellationToken)
	{
		var parentId = await GetOwningParentIdAsync(parentSubject, studentId, cancellationToken);
		if (parentId is null)
		{
			return VacationEntryResult.NotYourChild;
		}

		var windowState = await GetWindowStateAsync(windowId, cancellationToken);
		if (windowState != VacationEntryResult.Saved)
		{
			return windowState;
		}

		var entry = await db.VacationRegistrationEntries
			.FirstOrDefaultAsync(e => e.WindowId == windowId && e.StudentId == studentId, cancellationToken);

		var selectedDates = string.Join(',', req.SelectedDates);

		if (entry is null)
		{
			db.VacationRegistrationEntries.Add(new VacationRegistrationEntry
			{
				TenantId = tenant.TenantId,
				WindowId = windowId,
				StudentId = studentId,
				SubmittedByParentId = parentId.Value,
				SelectedDates = selectedDates,
				Note = req.Note,
			});
		}
		else
		{
			entry.SelectedDates = selectedDates;
			entry.Note = req.Note;
			entry.UpdatedAt = DateTimeOffset.UtcNow;
		}

		await db.SaveChangesAsync(cancellationToken);
		return VacationEntryResult.Saved;
	}

	/// <summary>Removes the calling parent's entry for their child while the window is open.</summary>
	public async Task<VacationEntryResult> DeleteEntryAsync(
		Guid windowId, Guid studentId, string? parentSubject, CancellationToken cancellationToken)
	{
		if (await GetOwningParentIdAsync(parentSubject, studentId, cancellationToken) is null)
		{
			return VacationEntryResult.NotYourChild;
		}

		var windowState = await GetWindowStateAsync(windowId, cancellationToken);
		if (windowState != VacationEntryResult.Saved)
		{
			return windowState;
		}

		var deleted = await db.VacationRegistrationEntries
			.Where(e => e.WindowId == windowId && e.StudentId == studentId)
			.ExecuteDeleteAsync(cancellationToken);

		return deleted == 0 ? VacationEntryResult.NotFound : VacationEntryResult.Saved;
	}

	/// <summary>The parent's id when the login is a parent of <paramref name="studentId"/>, otherwise null.</summary>
	private async Task<Guid?> GetOwningParentIdAsync(string? parentSubject, Guid studentId, CancellationToken cancellationToken) =>
		parentSubject is null ? null : await db.Parents
			.Where(p => p.KeycloakSubject == parentSubject && p.Students.Any(s => s.Id == studentId))
			.Select(p => (Guid?)p.Id)
			.FirstOrDefaultAsync(cancellationToken);

	private DateOnly Today() => SchoolDayCalendar.DanishDate(time.GetUtcNow());

	/// <summary>Saved when the window takes entries today, NotFound or WindowClosed otherwise.</summary>
	private async Task<VacationEntryResult> GetWindowStateAsync(Guid windowId, CancellationToken cancellationToken)
	{
		var today = Today();
		var window = await db.VacationRegistrationWindows
			.Where(w => w.Id == windowId)
			.Select(w => new { w.IsOpen, w.RegistrationDeadline })
			.FirstOrDefaultAsync(cancellationToken);

		if (window is null)
		{
			return VacationEntryResult.NotFound;
		}

		return window.IsOpen && window.RegistrationDeadline >= today
			? VacationEntryResult.Saved
			: VacationEntryResult.WindowClosed;
	}

	// One batch for the whole school: preferences, inserts and e-mail lookups are a handful of queries
	// instead of several per parent. Not cancellable: the window is already saved as open, so a closed tab
	// must not leave parents unnotified, and a retry would not notify them again.
	private async Task NotifyAllParentsAsync(VacationRegistrationWindow window)
	{
		var parentIds = await db.Parents
			.AsNoTracking()
			.Select(p => p.Id)
			.ToListAsync(CancellationToken.None);

		var body = $"Ferietilmelding åben: {window.Title}. Frist: {window.RegistrationDeadline:d. MMMM}.";

		await notifications.CreateBatchAsync(
			parentIds.Select(id => new NotificationRequest(
				id, RecipientType.Parent, NotificationType.VacationRegistrationOpened, window.Id, body)),
			CancellationToken.None);
	}
}

public enum VacationEntryResult
{
	Saved,
	NotYourChild,
	NotFound,
	WindowClosed,
}
