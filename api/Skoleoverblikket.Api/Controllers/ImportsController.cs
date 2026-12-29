using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Models;
using Skoleoverblikket.Api.Services;
using Skoleoverblikket.Api.Tenancy;
using System.ComponentModel.DataAnnotations;

namespace Skoleoverblikket.Api.Controllers;

[ApiController]
[Route("api/v1/imports")]
[Authorize(Roles = Roles.Admin)]
public sealed class ImportsController(ImportService imports) : ControllerBase
{
	public record ImportWarning([Required] int Row, [Required] string Message);

	public record ImportParentRow(
		string? Name,
		string? Email,
		string? Phone,
		string? Address,
		string? PostalCode,
		string? City);

	public record ImportStudentRow(
		[Required] string ClassName,
		[Required] string StudentName,
		ImportParentRow? Parent1,
		ImportParentRow? Parent2);

	public record ImportStudentsAndParentsRequest(
		[Required] IReadOnlyList<ImportStudentRow> Rows);

	public record ImportStudentsAndParentsResponse(
		[Required] int ClassesCreated,
		[Required] int StudentsCreated,
		[Required] int StudentsSkipped,
		[Required] int ParentsCreated,
		[Required] int ParentsUpdated,
		[Required] int ParentStudentLinksCreated,
		[Required] IReadOnlyList<ImportWarning> Warnings,
		[Required] IReadOnlyList<UninvitedParentDto> UninvitedParents);

	public record UninvitedParentDto([Required] Guid Id, [Required] string Name, [Required] string Email);

	[HttpPost("students-and-parents")]
	[RequiresModule(SubscriptionModule.ParentModule)]
	public async Task<ActionResult<ImportStudentsAndParentsResponse>> ImportStudentsAndParents(
		[FromBody] ImportStudentsAndParentsRequest req,
		CancellationToken cancellationToken) =>
		Ok(await imports.ImportStudentsAndParentsAsync(req.Rows, cancellationToken));

	public record ImportStaffRow(
		string? Name,
		string? Email,
		string? Phone,
		string? Role,
		string? Administrator);

	public record ImportStaffRequest(
		[Required] IReadOnlyList<ImportStaffRow> Rows);

	public record ImportStaffResponse(
		[Required] int StaffCreated,
		[Required] int StaffUpdated,
		[Required] int StaffSkipped,
		[Required] IReadOnlyList<ImportWarning> Warnings);

	[HttpPost("staff")]
	public async Task<ActionResult<ImportStaffResponse>> ImportStaff(
		[FromBody] ImportStaffRequest req,
		CancellationToken cancellationToken) =>
		Ok(await imports.ImportStaffAsync(req.Rows, User.GetKeycloakSubject(), cancellationToken));

	public record ImportRoomRow(
		string? Name,
		string? Description,
		string? Capacity);

	public record ImportRoomsRequest(
		[Required] IReadOnlyList<ImportRoomRow> Rows);

	public record ImportRoomsResponse(
		[Required] int RoomsCreated,
		[Required] int RoomsUpdated,
		[Required] int RoomsSkipped,
		[Required] IReadOnlyList<ImportWarning> Warnings);

	[HttpPost("rooms")]
	public async Task<ActionResult<ImportRoomsResponse>> ImportRooms(
		[FromBody] ImportRoomsRequest req,
		CancellationToken cancellationToken) =>
		Ok(await imports.ImportRoomsAsync(req.Rows, cancellationToken));

	public record ImportClassRow(
		string? Name,
		string? Description,
		string? GradeLevel);

	public record ImportClassesRequest(
		[Required] IReadOnlyList<ImportClassRow> Rows);

	public record ImportClassesResponse(
		[Required] int ClassesCreated,
		[Required] int ClassesUpdated,
		[Required] int ClassesSkipped,
		[Required] IReadOnlyList<ImportWarning> Warnings);

	[HttpPost("classes")]
	public async Task<ActionResult<ImportClassesResponse>> ImportClasses(
		[FromBody] ImportClassesRequest req,
		CancellationToken cancellationToken) =>
		Ok(await imports.ImportClassesAsync(req.Rows, cancellationToken));

	public record ImportBoardMemberRow(
		string? Name,
		string? Email,
		string? CanAccessTeacherData);

	public record ImportBoardMembersRequest(
		[Required] IReadOnlyList<ImportBoardMemberRow> Rows);

	public record ImportBoardMembersResponse(
		[Required] int BoardMembersCreated,
		[Required] int BoardMembersUpdated,
		[Required] int BoardMembersSkipped,
		[Required] IReadOnlyList<ImportWarning> Warnings);

	[HttpPost("board-members")]
	[RequiresModule(SubscriptionModule.BoardModule)]
	public async Task<ActionResult<ImportBoardMembersResponse>> ImportBoardMembers(
		[FromBody] ImportBoardMembersRequest req,
		CancellationToken cancellationToken) =>
		Ok(await imports.ImportBoardMembersAsync(req.Rows, cancellationToken));
}
