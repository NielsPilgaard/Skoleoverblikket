using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Skoleoverblikket.Api.Data;

namespace Skoleoverblikket.Api.Models;

/// <summary>The part of a fag's hours that counts towards one category, e.g. 60 % dansk in a projekt fag.</summary>
public sealed class CourseCategoryShare : ITenantScoped, IEntityTypeConfiguration<CourseCategoryShare>
{
	public Guid TenantId { get; set; }

	public Guid CourseId { get; set; }
	public Course Course { get; set; } = null!;

	public SubjectCategory Category { get; set; }

	/// <summary>1 to 99. A fag's shares add up to 100.</summary>
	public int Percent { get; set; }

	public void Configure(EntityTypeBuilder<CourseCategoryShare> builder)
	{
		builder.HasKey(s => new { s.CourseId, s.Category });
		builder.HasOne(s => s.Course).WithMany(c => c.CategoryShares).HasForeignKey(s => s.CourseId).OnDelete(DeleteBehavior.Cascade);
	}
}
