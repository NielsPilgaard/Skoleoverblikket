using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Skoleoverblikket.Api.Auth;
using Skoleoverblikket.Api.Services;

namespace Skoleoverblikket.Api.Controllers;

/// <summary>The skema of a whole school, from a file its skemaprogram exports.</summary>
[ApiController]
[Route("api/v1/schedule-import")]
[Authorize(Roles = Roles.Admin)]
public sealed class ScheduleImportController(ScheduleImportService import) : ControllerBase
{
	private const long MaxBytes = 10 * 1024 * 1024;

	/// <summary>Reads the files and returns what is in them. Saves nothing, not even the files.</summary>
	[HttpPost("read")]
	[Consumes("multipart/form-data")]
	[RequestSizeLimit(MaxBytes)]
	public ActionResult<ImportedSchedule> Read(List<IFormFile> files)
	{
		var streams = files.ConvertAll(f => (f.FileName, Content: f.OpenReadStream()));
		try
		{
			var (status, schedule) = UntisReader.Read(streams);
			return status switch
			{
				UntisReader.Status.Ok => Ok(schedule),
				UntisReader.Status.StudentFile => ImportProblem(422, "En af filerne har oplysninger om elever (GPU010, GPU015 eller GPU017). Af hensyn til børnenes privatliv læser vi dem ikke. Vælg kun GPU001 og GPU003 til GPU006."),
				UntisReader.Status.NoTimetable => ImportProblem(422, "Filen GPU001.TXT mangler. Det er den, der har dage og tidspunkter. Eksporter den fra Untis, og vælg den sammen med de andre."),
				UntisReader.Status.TooLarge => ImportProblem(422, "Filen har for mange lektioner. Prøv med en fil, der kun har ét skoleår."),
				UntisReader.Status.Unreadable => ImportProblem(422, "Filen kunne ikke læses. Eksporter den igen fra Untis, og prøv en gang til."),
				// 415 makes the page offer our help with a new format.
				_ => ImportProblem(415, "Vi kender ikke formatet på filen."),
			};
		}
		finally
		{
			streams.ForEach(s => s.Content.Dispose());
		}
	}

	/// <summary>What the import would change. Saves nothing.</summary>
	[HttpPost("preview")]
	public async Task<ActionResult<ScheduleImportPreview>> Preview(ScheduleImportRequest request, CancellationToken cancellationToken)
	{
		var (status, preview) = await import.PreviewAsync(request, cancellationToken);
		return status == ScheduleImportService.Status.Ok ? Ok(preview) : NotImported(status);
	}

	[HttpPost("apply")]
	public async Task<ActionResult<ScheduleImportResult>> Apply(ApplyScheduleImportRequest request, CancellationToken cancellationToken)
	{
		var (status, result) = await import.ApplyAsync(request, cancellationToken);
		return status == ScheduleImportService.Status.Ok ? Ok(result) : NotImported(status);
	}

	private ObjectResult NotImported(ScheduleImportService.Status status) => status switch
	{
		ScheduleImportService.Status.NoTimeSlots => ImportProblem(422, "Skolen har ingen lektionstider endnu. Sæt skoledagen op under Indstillinger først, så lektionerne kan placeres."),
		ScheduleImportService.Status.Unanswered => ImportProblem(422, "Nogle navne fra filen mangler et svar. Gå tilbage, og vælg, hvad de er."),
		ScheduleImportService.Status.LosesContent => ImportProblem(409, "Ugeplanerne er ændret, siden du så ændringerne. Se dem igennem igen, før du indlæser."),
		_ => ImportProblem(422, "Noget af det, du valgte, findes ikke længere. Genindlæs siden, og prøv igen."),
	};

	private ObjectResult ImportProblem(int statusCode, string detail) =>
		Problem(title: "Skemaet kunne ikke indlæses", detail: detail, statusCode: statusCode);
}
