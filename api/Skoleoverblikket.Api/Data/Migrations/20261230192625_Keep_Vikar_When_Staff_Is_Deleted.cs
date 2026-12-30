using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skoleoverblikket.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Keep_Vikar_When_Staff_Is_Deleted : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_WeekPlanSlotSubstitutes_Staff_SubstituteId",
                table: "WeekPlanSlotSubstitutes");

            migrationBuilder.AddForeignKey(
                name: "FK_WeekPlanSlotSubstitutes_Staff_SubstituteId",
                table: "WeekPlanSlotSubstitutes",
                column: "SubstituteId",
                principalTable: "Staff",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_WeekPlanSlotSubstitutes_Staff_SubstituteId",
                table: "WeekPlanSlotSubstitutes");

            migrationBuilder.AddForeignKey(
                name: "FK_WeekPlanSlotSubstitutes_Staff_SubstituteId",
                table: "WeekPlanSlotSubstitutes",
                column: "SubstituteId",
                principalTable: "Staff",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
