using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Algara.Web.ShopMigrations
{
    /// <inheritdoc />
    public partial class AddVisitScheduling : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SchedulePeople",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SchedulePeople", x => x.N);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleTeams",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleTeams", x => x.N);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleTeamMembers",
                columns: table => new
                {
                    TeamN = table.Column<int>(type: "int", nullable: false),
                    PersonN = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleTeamMembers", x => new { x.TeamN, x.PersonN });
                    table.ForeignKey(
                        name: "FK_ScheduleTeamMembers_SchedulePeople_PersonN",
                        column: x => x.PersonN,
                        principalTable: "SchedulePeople",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScheduleTeamMembers_ScheduleTeams_TeamN",
                        column: x => x.TeamN,
                        principalTable: "ScheduleTeams",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleVisits",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    OrderN = table.Column<int>(type: "int", nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Delivery = table.Column<bool>(type: "bit", nullable: false),
                    Assembly = table.Column<bool>(type: "bit", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    ArrivalFrom = table.Column<TimeOnly>(type: "time(0)", precision: 0, nullable: true),
                    ArrivalTo = table.Column<TimeOnly>(type: "time(0)", precision: 0, nullable: true),
                    TeamN = table.Column<int>(type: "int", nullable: true),
                    TeamName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleVisits", x => x.N);
                    table.CheckConstraint("CK_ScheduleVisits_Agreed", "[Status] NOT IN (1, 2) OR ([TeamN] IS NOT NULL AND [ArrivalFrom] IS NOT NULL)");
                    table.CheckConstraint("CK_ScheduleVisits_Arrival", "([ArrivalFrom] IS NULL AND [ArrivalTo] IS NULL) OR ([ArrivalFrom] IS NOT NULL AND [ArrivalTo] IS NOT NULL AND [ArrivalFrom] < [ArrivalTo])");
                    table.CheckConstraint("CK_ScheduleVisits_Scope", "[Delivery] = 1 OR [Assembly] = 1");
                    table.CheckConstraint("CK_ScheduleVisits_Status", "[Status] BETWEEN 0 AND 3");
                    table.ForeignKey(
                        name: "FK_ScheduleVisits_Orders_OrderN",
                        column: x => x.OrderN,
                        principalTable: "Orders",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScheduleVisits_ScheduleTeams_TeamN",
                        column: x => x.TeamN,
                        principalTable: "ScheduleTeams",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleVisitEvents",
                columns: table => new
                {
                    N = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    VisitN = table.Column<int>(type: "int", nullable: false),
                    Action = table.Column<string>(type: "nvarchar(48)", maxLength: 48, nullable: false),
                    ActorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    AtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Details = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleVisitEvents", x => x.N);
                    table.ForeignKey(
                        name: "FK_ScheduleVisitEvents_ScheduleVisits_VisitN",
                        column: x => x.VisitN,
                        principalTable: "ScheduleVisits",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleVisitMembers",
                columns: table => new
                {
                    VisitN = table.Column<int>(type: "int", nullable: false),
                    PersonN = table.Column<int>(type: "int", nullable: false),
                    PersonName = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleVisitMembers", x => new { x.VisitN, x.PersonN });
                    table.ForeignKey(
                        name: "FK_ScheduleVisitMembers_SchedulePeople_PersonN",
                        column: x => x.PersonN,
                        principalTable: "SchedulePeople",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScheduleVisitMembers_ScheduleVisits_VisitN",
                        column: x => x.VisitN,
                        principalTable: "ScheduleVisits",
                        principalColumn: "N",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SchedulePeople_Name",
                table: "SchedulePeople",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleTeamMembers_PersonN",
                table: "ScheduleTeamMembers",
                column: "PersonN");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleTeams_Name",
                table: "ScheduleTeams",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleVisitEvents_VisitN_AtUtc",
                table: "ScheduleVisitEvents",
                columns: new[] { "VisitN", "AtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleVisitMembers_PersonN",
                table: "ScheduleVisitMembers",
                column: "PersonN");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleVisits_Date_Status",
                table: "ScheduleVisits",
                columns: new[] { "Date", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleVisits_OrderAssembly",
                table: "ScheduleVisits",
                column: "OrderN",
                unique: true,
                filter: "[Assembly] = 1 AND [Status] <> 3");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleVisits_OrderDelivery",
                table: "ScheduleVisits",
                column: "OrderN",
                unique: true,
                filter: "[Delivery] = 1 AND [Status] <> 3");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleVisits_OrderN",
                table: "ScheduleVisits",
                column: "OrderN");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleVisits_SubmissionId",
                table: "ScheduleVisits",
                column: "SubmissionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleVisits_TeamN",
                table: "ScheduleVisits",
                column: "TeamN");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM SchedulePeople) OR EXISTS (SELECT 1 FROM ScheduleTeams)
                    OR EXISTS (SELECT 1 FROM ScheduleVisits)
                    THROW 51034, 'Cannot remove scheduling while roster or visit records exist.', 1;
                """);
            migrationBuilder.DropTable(
                name: "ScheduleTeamMembers");

            migrationBuilder.DropTable(
                name: "ScheduleVisitEvents");

            migrationBuilder.DropTable(
                name: "ScheduleVisitMembers");

            migrationBuilder.DropTable(
                name: "SchedulePeople");

            migrationBuilder.DropTable(
                name: "ScheduleVisits");

            migrationBuilder.DropTable(
                name: "ScheduleTeams");
        }
    }
}
