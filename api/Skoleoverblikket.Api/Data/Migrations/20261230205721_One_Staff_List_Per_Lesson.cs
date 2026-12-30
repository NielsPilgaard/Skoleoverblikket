using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skoleoverblikket.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class One_Staff_List_Per_Lesson : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SchemaSlotStaff",
                columns: table => new
                {
                    SchemaSlotId = table.Column<Guid>(type: "uuid", nullable: false),
                    StaffId = table.Column<Guid>(type: "uuid", nullable: false),
                    TenantId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SchemaSlotStaff", x => new { x.SchemaSlotId, x.StaffId });
                    table.ForeignKey(
                        name: "FK_SchemaSlotStaff_SchemaSlots_SchemaSlotId",
                        column: x => x.SchemaSlotId,
                        principalTable: "SchemaSlots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SchemaSlotStaff_Staff_StaffId",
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
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WeekPlanSlotSubstitutes_WeekPlanSlots_WeekPlanSlotId",
                        column: x => x.WeekPlanSlotId,
                        principalTable: "WeekPlanSlots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SchemaSlotStaff_StaffId",
                table: "SchemaSlotStaff",
                column: "StaffId");

            migrationBuilder.CreateIndex(
                name: "IX_WeekPlanSlotSubstitutes_AbsentStaffId",
                table: "WeekPlanSlotSubstitutes",
                column: "AbsentStaffId");

            migrationBuilder.CreateIndex(
                name: "IX_WeekPlanSlotSubstitutes_SubstituteId",
                table: "WeekPlanSlotSubstitutes",
                column: "SubstituteId");

            // Moves the data before the old columns go, so it comes between what EF generated.
            migrationBuilder.Sql("""
                INSERT INTO "SchemaSlotStaff" ("SchemaSlotId", "StaffId", "TenantId", "Position")
                SELECT "Id", "TeacherId", "TenantId", 0 FROM "SchemaSlots";

                INSERT INTO "SchemaSlotStaff" ("SchemaSlotId", "StaffId", "TenantId", "Position")
                SELECT "Id", "AideId", "TenantId", 1 FROM "SchemaSlots" WHERE "AideId" <> "TeacherId";

                INSERT INTO "WeekPlanSlotSubstitutes" ("WeekPlanSlotId", "AbsentStaffId", "TenantId", "SubstituteId")
                SELECT w."Id", s."TeacherId", w."TenantId", w."SubstituteTeacherId"
                FROM "WeekPlanSlots" w JOIN "SchemaSlots" s ON s."Id" = w."SchemaSlotId"
                WHERE w."SubstituteTeacherId" IS NOT NULL;

                -- A vikar for a pædagog who has since been taken off the lektion has nobody to belong to, and is dropped.
                INSERT INTO "WeekPlanSlotSubstitutes" ("WeekPlanSlotId", "AbsentStaffId", "TenantId", "SubstituteId")
                SELECT w."Id", s."AideId", w."TenantId", w."SubstituteAideId"
                FROM "WeekPlanSlots" w JOIN "SchemaSlots" s ON s."Id" = w."SchemaSlotId"
                WHERE w."SubstituteAideId" IS NOT NULL AND s."AideId" IS NOT NULL
                ON CONFLICT DO NOTHING;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_SchemaSlots_Staff_AideId",
                table: "SchemaSlots");

            migrationBuilder.DropForeignKey(
                name: "FK_SchemaSlots_Staff_TeacherId",
                table: "SchemaSlots");

            migrationBuilder.DropForeignKey(
                name: "FK_WeekPlanSlots_Staff_SubstituteAideId",
                table: "WeekPlanSlots");

            migrationBuilder.DropForeignKey(
                name: "FK_WeekPlanSlots_Staff_SubstituteTeacherId",
                table: "WeekPlanSlots");

            migrationBuilder.DropIndex(
                name: "IX_WeekPlanSlots_SubstituteAideId",
                table: "WeekPlanSlots");

            migrationBuilder.DropIndex(
                name: "IX_WeekPlanSlots_SubstituteTeacherId",
                table: "WeekPlanSlots");

            migrationBuilder.DropIndex(
                name: "IX_SchemaSlots_AideId",
                table: "SchemaSlots");

            migrationBuilder.DropIndex(
                name: "IX_SchemaSlots_TeacherId",
                table: "SchemaSlots");

            migrationBuilder.DropColumn(
                name: "SubstituteAideId",
                table: "WeekPlanSlots");

            migrationBuilder.DropColumn(
                name: "SubstituteTeacherId",
                table: "WeekPlanSlots");

            migrationBuilder.DropColumn(
                name: "AideId",
                table: "SchemaSlots");

            migrationBuilder.DropColumn(
                name: "TeacherId",
                table: "SchemaSlots");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SubstituteAideId",
                table: "WeekPlanSlots",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SubstituteTeacherId",
                table: "WeekPlanSlots",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AideId",
                table: "SchemaSlots",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TeacherId",
                table: "SchemaSlots",
                type: "uuid",
                nullable: true);

            // Two people per lektion is all the old columns hold: the first becomes the lærer and the second the
            // pædagog. The others, and their vikarer, are lost.
            migrationBuilder.Sql("""
                UPDATE "SchemaSlots" s SET
                    "TeacherId" = (SELECT "StaffId" FROM "SchemaSlotStaff" t WHERE t."SchemaSlotId" = s."Id" ORDER BY "Position" LIMIT 1),
                    "AideId" = (SELECT "StaffId" FROM "SchemaSlotStaff" t WHERE t."SchemaSlotId" = s."Id" ORDER BY "Position" OFFSET 1 LIMIT 1);

                UPDATE "WeekPlanSlots" w SET
                    "SubstituteTeacherId" = (SELECT "SubstituteId" FROM "WeekPlanSlotSubstitutes" x WHERE x."WeekPlanSlotId" = w."Id" AND x."AbsentStaffId" = s."TeacherId"),
                    "SubstituteAideId" = (SELECT "SubstituteId" FROM "WeekPlanSlotSubstitutes" x WHERE x."WeekPlanSlotId" = w."Id" AND x."AbsentStaffId" = s."AideId")
                FROM "SchemaSlots" s WHERE s."Id" = w."SchemaSlotId";
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "TeacherId",
                table: "SchemaSlots",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.DropTable(
                name: "SchemaSlotStaff");

            migrationBuilder.DropTable(
                name: "WeekPlanSlotSubstitutes");

            migrationBuilder.CreateIndex(
                name: "IX_WeekPlanSlots_SubstituteAideId",
                table: "WeekPlanSlots",
                column: "SubstituteAideId");

            migrationBuilder.CreateIndex(
                name: "IX_WeekPlanSlots_SubstituteTeacherId",
                table: "WeekPlanSlots",
                column: "SubstituteTeacherId");

            migrationBuilder.CreateIndex(
                name: "IX_SchemaSlots_AideId",
                table: "SchemaSlots",
                column: "AideId");

            migrationBuilder.CreateIndex(
                name: "IX_SchemaSlots_TeacherId",
                table: "SchemaSlots",
                column: "TeacherId");

            migrationBuilder.AddForeignKey(
                name: "FK_SchemaSlots_Staff_AideId",
                table: "SchemaSlots",
                column: "AideId",
                principalTable: "Staff",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SchemaSlots_Staff_TeacherId",
                table: "SchemaSlots",
                column: "TeacherId",
                principalTable: "Staff",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_WeekPlanSlots_Staff_SubstituteAideId",
                table: "WeekPlanSlots",
                column: "SubstituteAideId",
                principalTable: "Staff",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_WeekPlanSlots_Staff_SubstituteTeacherId",
                table: "WeekPlanSlots",
                column: "SubstituteTeacherId",
                principalTable: "Staff",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
