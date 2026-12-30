using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Skoleoverblikket.Api.Data;
using Skoleoverblikket.Api.Models;

namespace Skoleoverblikket.Api.Services;

public sealed class ExcelReportBuilder(AppDbContext db)
{
	private const string XlsxMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

	public async Task<List<SchemaSlot>> GetActiveSlotsAsync(CancellationToken cancellationToken)
	{
		var inUse = await ActiveSchemas.InUseOnAsync(db, SchoolDayCalendar.Today(), cancellationToken);
		return await db.SchemaSlots
			.AsNoTrackingWithIdentityResolution()
			.Where(s => inUse.Contains(s.SchemaId))
			.Include(s => s.Course)
			.Include(s => s.Schema).ThenInclude(sc => sc.Class)
			.Include(s => s.TimeSlot)
			.Include(s => s.Teacher)
			.Include(s => s.ExtraTeachers).ThenInclude(t => t.Staff)
			.Include(s => s.Room)
			.ToListAsync(cancellationToken);
	}

	public static void StyleHeader(IXLRow row)
	{
		row.Style.Font.Bold = true;
		row.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e3a5f");
		row.Style.Font.FontColor = XLColor.White;
	}

	public static FileStreamResult ToXlsx(XLWorkbook wb, string filename)
	{
		var stream = new MemoryStream();
		wb.SaveAs(stream);
		stream.Position = 0;
		return new FileStreamResult(stream, XlsxMime) { FileDownloadName = filename };
	}

	public static string RoleLabel(StaffRole role) => role switch
	{
		StaffRole.Teacher => "Lærer",
		StaffRole.Aide => "Pædagog",
		StaffRole.Substitute => "Vikar",
		_ => role.ToString()
	};

	public static string DayLabel(DayOfWeek day) => day switch
	{
		DayOfWeek.Monday => "Mandag",
		DayOfWeek.Tuesday => "Tirsdag",
		DayOfWeek.Wednesday => "Onsdag",
		DayOfWeek.Thursday => "Torsdag",
		DayOfWeek.Friday => "Fredag",
		_ => day.ToString()
	};
}
