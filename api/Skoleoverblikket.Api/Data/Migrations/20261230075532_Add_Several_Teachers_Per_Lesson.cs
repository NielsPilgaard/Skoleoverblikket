using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skoleoverblikket.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Add_Several_Teachers_Per_Lesson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SchemaSlotTeachers",
                columns: table => new
                {
                    SchemaSlotId = table.Column<Guid>(type: "uuid", nullable: false),
                    StaffId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SchemaSlotTeachers", x => new { x.SchemaSlotId, x.StaffId });
                    table.ForeignKey(
                        name: "FK_SchemaSlotTeachers_SchemaSlots_SchemaSlotId",
                        column: x => x.SchemaSlotId,
                        principalTable: "SchemaSlots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SchemaSlotTeachers_Staff_StaffId",
                        column: x => x.StaffId,
                        principalTable: "Staff",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WeekPlanSlotSubstitutes",
                columns: table => new
                {
                    WeekPlanSlotId = table.Column<Guid>(type: "uuid", nullable: false),
                    AbsentStaffId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubstituteId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WeekPlanSlotSubstitutes", x => new { x.WeekPlanSlotId, x.AbsentStaffId });
                    table.ForeignKey(
                        name: "FK_WeekPlanSlotSubstitutes_Staff_AbsentStaffId",
                        column: x => x.AbsentStaffId,
                        principalTable: "Staff",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_WeekPlanSlotSubstitutes_Staff_SubstituteId",
                        column: x => x.SubstituteId,
                        principalTable: "Staff",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_WeekPlanSlotSubstitutes_WeekPlanSlots_WeekPlanSlotId",
                        column: x => x.WeekPlanSlotId,
                        principalTable: "WeekPlanSlots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SchemaSlotTeachers_StaffId",
                table: "SchemaSlotTeachers",
                column: "StaffId");

            migrationBuilder.CreateIndex(
                name: "IX_WeekPlanSlotSubstitutes_AbsentStaffId",
                table: "WeekPlanSlotSubstitutes",
                column: "AbsentStaffId");

            migrationBuilder.CreateIndex(
                name: "IX_WeekPlanSlotSubstitutes_SubstituteId",
                table: "WeekPlanSlotSubstitutes",
                column: "SubstituteId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SchemaSlotTeachers");

            migrationBuilder.DropTable(
                name: "WeekPlanSlotSubstitutes");
        }
    }
}
