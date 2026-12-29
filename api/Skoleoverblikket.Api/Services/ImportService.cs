using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;
using static Skoleoverblikket.Api.Controllers.ImportsController;
using static Skoleoverblikket.Api.Services.ImportMatcher;

namespace Skoleoverblikket.Api.Services;

/// <summary>
/// Imports pasted rows: finds the record each row is about (<see cref="ImportMatcher"/>), decides to create or
/// update it, and collects warnings per row. Writing is left to the service that owns the record, in one save,
/// so an import is all or nothing. An empty cell never clears a field.
/// The request and response records stay nested in <see cref="Controllers.ImportsController"/> so their OpenAPI
/// schema names, and with them the generated web client, are unchanged.
/// </summary>
public sealed class ImportService(
	AppDbContext db,
	ClassService classes,
	RoomService rooms,
	StaffService staff,
	BoardMemberInvitationService boardMembers,
	StudentService students,
	ParentService parents,
	OnboardingService onboarding)
{
	/// <summary>Collects warnings with the number of the row being read.</summary>
	private sealed class RowWarnings
	{
		private readonly List<ImportWarning> _warnings = [];

		public int Row { get; set; }

		public void Add(string message) => AddFor(Row, message);

		public void AddFor(int row, string message) => _warnings.Add(new ImportWarning(row, message));

		public List<ImportWarning> InRowOrder() => [.. _warnings.OrderBy(w => w.Row)];
	}

	public async Task<ImportStudentsAndParentsResponse> ImportStudentsAndParentsAsync(
		IReadOnlyList<ImportStudentRow> rows, CancellationToken cancellationToken)
	{
		var warnings = new RowWarnings();
		var newClasses = new List<ClassService.ClassImport>();
		var newStudents = new List<StudentService.StudentImport>();
		var parentRows = new List<ParentService.ParentImport>();
		int studentsSkipped = 0, linksCreated = 0;

		var knownClasses = await KnownClassesAsync(cancellationToken);
		var studentsByClass = (await db.Students
			.AsNoTracking()
			.Select(s => new { s.Id, s.Name, s.ClassId })
			.ToListAsync(cancellationToken))
			.GroupBy(s => s.ClassId)
			.ToDictionary(g => g.Key, g => g.Select(s => new Known(s.Id, s.Name)).ToList());

		var existingParents = await db.Parents
			.AsNoTracking()
			.Select(p => new { p.Id, p.Name, p.Email, StudentIds = p.Students.Select(s => s.Id).ToList() })
			.ToListAsync(cancellationToken);
		var knownParents = existingParents.Select(p => new Known(p.Id, p.Name, p.Email)).ToList();
		var parentsByStudent = existingParents
			.SelectMany(p => p.StudentIds, (p, studentId) => (StudentId: studentId, ParentId: p.Id))
			.GroupBy(l => l.StudentId)
			.ToDictionary(g => g.Key, g => g.Select(l => l.ParentId).ToList());

		foreach (var row in rows)
		{
			warnings.Row++;

			if (Text(row.ClassName) is not { } className || Text(row.StudentName) is not { } studentName)
			{
				warnings.Add("Klasse og elevnavn er påkrævet — rækken blev sprunget over");
				continue;
			}

			var classMatch = ByName(className, knownClasses);
			if (classMatch.IsAmbiguous)
			{
				warnings.Add($"Klasse '{className}' findes flere gange — rækken blev sprunget over");
				continue;
			}

			if (classMatch.Id is not { } classId)
			{
				classId = Guid.NewGuid();
				newClasses.Add(new(classId, IsNew: true, className, Description: null, GradeLevel: null));
				knownClasses.Add(new Known(classId, className));
			}

			var classmates = ListFor(studentsByClass, classId);
			var studentMatch = ByName(studentName, classmates);
			if (studentMatch.IsAmbiguous)
			{
				// Linking parents to the wrong child would show them another family's data.
				warnings.Add($"Elev '{studentName}' findes flere gange i klasse '{className}' — rækken blev sprunget over");
				studentsSkipped++;
				continue;
			}

			if (studentMatch.Id is { } studentId)
			{
				warnings.Add($"Elev '{studentName}' i klasse '{className}' findes allerede — forældre behandles stadig");
				studentsSkipped++;
			}
			else
			{
				studentId = Guid.NewGuid();
				newStudents.Add(new(studentId, studentName, classId));
				classmates.Add(new Known(studentId, studentName));
			}

			var ownParentIds = ListFor(parentsByStudent, studentId);
			foreach (var (parentRow, label) in new[] { (row.Parent1, "Forælder 1"), (row.Parent2, "Forælder 2") })
			{
				if (parentRow is null || ReadParent(parentRow, label, studentId, knownParents, ownParentIds, warnings) is not { } parent)
				{
					continue;
				}

				parentRows.Add(parent);

				// Later rows see this one as already imported, also under a new name.
				if (parent.IsNew)
				{
					knownParents.Add(new Known(parent.Id, parent.Name!, parent.Email));
				}
				else if (parent.Name is not null)
				{
					Rename(knownParents, parent.Id, parent.Name);
				}

				if (!ownParentIds.Contains(parent.Id))
				{
					ownParentIds.Add(parent.Id);
					linksCreated++;
				}
			}
		}

		// Three owners, one import: either all of it is saved or none of it.
		await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
		{
			await classes.ImportAsync(newClasses, cancellationToken);
			await students.ImportAsync(newStudents, cancellationToken);
			await parents.ImportAsync(parentRows, cancellationToken);
			await transaction.CommitAsync(cancellationToken);
		}

		await onboarding.RefreshAsync(cancellationToken);

		var parentIds = parentRows.Select(p => p.Id).Distinct().ToList();
		var uninvitedParents = await db.Parents
			.AsNoTracking()
			.Where(p => parentIds.Contains(p.Id) && p.KeycloakSubject == null && p.Email != "")
			.OrderBy(p => p.Name)
			.Select(p => new UninvitedParentDto(p.Id, p.Name, p.Email))
			.ToListAsync(cancellationToken);

		return new ImportStudentsAndParentsResponse(
			newClasses.Count,
			newStudents.Count,
			studentsSkipped,
			parentRows.Count(p => p.IsNew),
			parentRows.Count(p => !p.IsNew),
			linksCreated,
			warnings.InRowOrder(),
			uninvitedParents);
	}

	public async Task<ImportStaffResponse> ImportStaffAsync(
		IReadOnlyList<ImportStaffRow> rows, string? currentSubject, CancellationToken cancellationToken)
	{
		var warnings = new RowWarnings();
		var staffRows = new List<StaffService.StaffImport>();
		var skipped = 0;

		var known = await db.Staff
			.AsNoTracking()
			.Select(s => new Known(s.Id, s.Name, s.Email))
			.ToListAsync(cancellationToken);

		foreach (var row in rows)
		{
			warnings.Row++;

			var name = Text(row.Name);
			var email = Text(row.Email);
			if ((name ?? email) is not { } displayName)
			{
				skipped++;
				continue;
			}

			if (email is not null && !IsValidEmail(email))
			{
				warnings.Add($"Ugyldig e-mail '{email}' — rækken blev sprunget over");
				skipped++;
				continue;
			}

			var match = ByEmailOrName(email, displayName, known);
			if (match.IsAmbiguous)
			{
				warnings.Add(email is null
					? $"Navn '{name}' matcher flere medarbejdere — rækken blev sprunget over (angiv e-mail)"
					: $"E-mail '{email}' bruges af flere medarbejdere — rækken blev sprunget over");
				skipped++;
				continue;
			}

			var isNew = match.Id is null;
			var staffRow = new StaffService.StaffImport(
				warnings.Row,
				match.Id ?? Guid.NewGuid(),
				isNew,
				isNew ? displayName : name,
				email,
				ReadPhone(row.Phone, warnings),
				ReadRole(row.Role, isNew, warnings),
				ReadYesNo(row.Administrator, warnings));
			staffRows.Add(staffRow);

			// Later rows see this one as already imported, also under a new name.
			if (isNew)
			{
				known.Add(new Known(staffRow.Id, displayName, email));
			}
			else if (name is not null)
			{
				Rename(known, staffRow.Id, name);
			}
		}

		foreach (var (row, refused) in await staff.ImportAsync(staffRows, currentSubject, cancellationToken))
		{
			warnings.AddFor(row, refused == StaffService.ChangeResult.CannotRemoveOwnAdmin
				? "Du kan ikke fjerne din egen administratoradgang — feltet blev ikke ændret"
				: "Der skal altid være mindst én administrator — feltet blev ikke ændret");
		}

		await onboarding.RefreshAsync(cancellationToken);

		return new ImportStaffResponse(
			staffRows.Count(s => s.IsNew), staffRows.Count(s => !s.IsNew), skipped, warnings.InRowOrder());
	}

	public async Task<ImportRoomsResponse> ImportRoomsAsync(IReadOnlyList<ImportRoomRow> rows, CancellationToken cancellationToken)
	{
		var warnings = new RowWarnings();
		var roomRows = new List<RoomService.RoomImport>();
		var skipped = 0;

		var known = await db.Rooms
			.AsNoTracking()
			.Select(r => new Known(r.Id, r.Name, null))
			.ToListAsync(cancellationToken);

		foreach (var row in rows)
		{
			warnings.Row++;

			if (Text(row.Name) is not { } name)
			{
				skipped++;
				continue;
			}

			var match = ByName(name, known);
			if (match.IsAmbiguous)
			{
				warnings.Add($"Lokale '{name}' findes flere gange — rækken blev sprunget over");
				skipped++;
				continue;
			}

			int? capacity = null;
			if (Text(row.Capacity) is { } capacityText)
			{
				if (int.TryParse(capacityText, out var number) && number > 0)
				{
					capacity = number;
				}
				else
				{
					warnings.Add($"Kapacitet '{row.Capacity}' er ikke et tal — felt ignoreret");
				}
			}

			var roomRow = new RoomService.RoomImport(
				match.Id ?? Guid.NewGuid(), match.Id is null, name, Text(row.Description), capacity);
			roomRows.Add(roomRow);
			if (roomRow.IsNew)
			{
				known.Add(new Known(roomRow.Id, name));
			}
		}

		await rooms.ImportAsync(roomRows, cancellationToken);
		await onboarding.RefreshAsync(cancellationToken);

		return new ImportRoomsResponse(
			roomRows.Count(r => r.IsNew), roomRows.Count(r => !r.IsNew), skipped, warnings.InRowOrder());
	}

	public async Task<ImportClassesResponse> ImportClassesAsync(IReadOnlyList<ImportClassRow> rows, CancellationToken cancellationToken)
	{
		var warnings = new RowWarnings();
		var classRows = new List<ClassService.ClassImport>();
		var skipped = 0;
		var known = await KnownClassesAsync(cancellationToken);

		foreach (var row in rows)
		{
			warnings.Row++;

			if (Text(row.Name) is not { } name)
			{
				skipped++;
				continue;
			}

			var match = ByName(name, known);
			if (match.IsAmbiguous)
			{
				warnings.Add($"Klasse '{name}' findes flere gange — rækken blev sprunget over");
				skipped++;
				continue;
			}

			int? gradeLevel = null;
			if (Text(row.GradeLevel) is { } gradeText)
			{
				if (int.TryParse(gradeText, out var grade) && grade is >= 0 and <= 10)
				{
					gradeLevel = grade;
				}
				else
				{
					warnings.Add($"Klassetrin '{row.GradeLevel}' er ikke et tal mellem 0 og 10 — felt ignoreret");
				}
			}

			var classRow = new ClassService.ClassImport(
				match.Id ?? Guid.NewGuid(), match.Id is null, name, Text(row.Description), gradeLevel);
			classRows.Add(classRow);
			if (classRow.IsNew)
			{
				known.Add(new Known(classRow.Id, name));
			}
		}

		await classes.ImportAsync(classRows, cancellationToken);
		await onboarding.RefreshAsync(cancellationToken);

		return new ImportClassesResponse(
			classRows.Count(c => c.IsNew), classRows.Count(c => !c.IsNew), skipped, warnings.InRowOrder());
	}

	public async Task<ImportBoardMembersResponse> ImportBoardMembersAsync(
		IReadOnlyList<ImportBoardMemberRow> rows, CancellationToken cancellationToken)
	{
		var warnings = new RowWarnings();
		var memberRows = new List<BoardMemberInvitationService.BoardMemberImport>();
		var skipped = 0;

		var known = await db.BoardMembers
			.AsNoTracking()
			.Select(m => new Known(m.Id, m.Name, m.Email))
			.ToListAsync(cancellationToken);

		foreach (var row in rows)
		{
			warnings.Row++;

			if (Text(row.Name) is not { } name || Text(row.Email) is not { } email)
			{
				skipped++;
				continue;
			}

			if (!IsValidEmail(email))
			{
				warnings.Add($"Ugyldig e-mail '{email}' — rækken blev sprunget over");
				skipped++;
				continue;
			}

			var match = ByEmail(email, known);
			if (match.IsAmbiguous)
			{
				warnings.Add($"E-mail '{email}' bruges af flere bestyrelsesmedlemmer — rækken blev sprunget over");
				skipped++;
				continue;
			}

			var memberRow = new BoardMemberInvitationService.BoardMemberImport(
				match.Id ?? Guid.NewGuid(), match.Id is null, name, email, ReadYesNo(row.CanAccessTeacherData, warnings));
			memberRows.Add(memberRow);
			if (memberRow.IsNew)
			{
				known.Add(new Known(memberRow.Id, name, email));
			}
		}

		await boardMembers.ImportAsync(memberRows, cancellationToken);

		return new ImportBoardMembersResponse(
			memberRows.Count(m => m.IsNew), memberRows.Count(m => !m.IsNew), skipped, warnings.InRowOrder());
	}

	/// <summary>
	/// Null when there is nothing to import. A parent without an email is only looked for among the elev's own
	/// parents, so importing a sheet again doesn't add them twice, and two fathers called Jens Hansen stay two people.
	/// </summary>
	private static ParentService.ParentImport? ReadParent(
		ImportParentRow row,
		string label,
		Guid studentId,
		IReadOnlyList<Known> allParents,
		IReadOnlyList<Guid> ownParentIds,
		RowWarnings warnings)
	{
		var name = Text(row.Name);
		var typedEmail = Text(row.Email);
		var email = typedEmail is not null && IsValidEmail(typedEmail) ? typedEmail : null;
		if ((name ?? email) is not { } displayName)
		{
			if (typedEmail is not null)
			{
				warnings.Add($"{label} har ugyldig e-mail '{typedEmail}' og intet navn — forælder sprunget over");
			}

			return null;
		}

		var match = ByEmailOrName(email, displayName, email is null ? allParents.Where(p => ownParentIds.Contains(p.Id)) : allParents);
		if (match.IsAmbiguous)
		{
			warnings.Add($"{label} '{displayName}' matcher flere forældre — forælder sprunget over");
			return null;
		}

		var isNew = match.Id is null;
		var withoutLogin = isNew ? "forælder oprettet uden loginkonto" : "e-mailen blev ikke ændret";
		if (typedEmail is not null && email is null)
		{
			warnings.Add($"{label} har ugyldig e-mail '{typedEmail}' — {withoutLogin}");
		}
		else if (isNew && email is null)
		{
			warnings.Add($"{label} mangler e-mail — {withoutLogin}");
		}

		if (!ContactValidation.TryNormalizePostalCode(row.PostalCode, out var postalCode))
		{
			warnings.Add($"{label} har ugyldigt postnummer '{Text(row.PostalCode)}' — feltet blev sprunget over");
		}

		return new ParentService.ParentImport(
			match.Id ?? Guid.NewGuid(),
			isNew,
			studentId,
			isNew ? displayName : name,
			email,
			ReadPhone(row.Phone, warnings, label),
			Text(row.Address),
			postalCode,
			Text(row.City));
	}

	private Task<List<Known>> KnownClassesAsync(CancellationToken cancellationToken) =>
		db.Classes
			.AsNoTracking()
			.Select(c => new Known(c.Id, c.Name, null))
			.ToListAsync(cancellationToken);

	private static void Rename(List<Known> known, Guid id, string name)
	{
		var index = known.FindIndex(k => k.Id == id);
		known[index] = known[index] with { Name = name };
	}

	private static List<T> ListFor<T>(Dictionary<Guid, List<T>> lists, Guid id)
	{
		if (!lists.TryGetValue(id, out var list))
		{
			lists[id] = list = [];
		}

		return list;
	}

	/// <summary>The trimmed cell, or null when it's empty.</summary>
	private static string? Text(string? cell) => string.IsNullOrWhiteSpace(cell) ? null : cell.Trim();

	private static string? ReadPhone(string? cell, RowWarnings warnings, string? label = null)
	{
		if (!ContactValidation.TryNormalizePhone(cell, out var phone))
		{
			warnings.Add(label is null
				? $"Ugyldigt telefonnummer '{Text(cell)}' — feltet blev sprunget over"
				: $"{label} har ugyldigt telefonnummer '{Text(cell)}' — feltet blev sprunget over");
		}

		return phone;
	}

	private static bool? ReadYesNo(string? cell, RowWarnings warnings)
	{
		switch (Text(cell)?.ToLowerInvariant())
		{
			case null:
				return null;
			case "ja" or "true" or "1":
				return true;
			case "nej" or "false" or "0":
				return false;
			default:
				warnings.Add($"Ukendt værdi '{cell}' for ja/nej-felt — feltet blev ikke ændret");
				return null;
		}
	}

	/// <summary>Null leaves an existing person's role alone, and makes a new one Lærer.</summary>
	private static StaffRole? ReadRole(string? cell, bool isNew, RowWarnings warnings)
	{
		switch (Text(cell)?.ToLowerInvariant())
		{
			case null:
				return null;
			case "lærer" or "laerer" or "teacher":
				return StaffRole.Teacher;
			case "pædagog" or "paedagog" or "aide":
				return StaffRole.Aide;
			case "vikar" or "substitute":
				return StaffRole.Substitute;
			default:
				warnings.Add($"Ukendt rolle '{cell}' — {(isNew ? "sat til 'Lærer'" : "rollen blev ikke ændret")}");
				return null;
		}
	}

	private static bool IsValidEmail(string email) =>
		System.Net.Mail.MailAddress.TryCreate(email, out var address) && address.Address == email;
}
