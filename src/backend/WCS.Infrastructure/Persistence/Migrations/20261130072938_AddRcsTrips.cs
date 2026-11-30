using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WCS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRcsTrips : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "rcs_trip_templates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    TaskTyp = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AgvCode = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                    PathJson = table.Column<string>(type: "jsonb", nullable: false),
                    StepsJson = table.Column<string>(type: "jsonb", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rcs_trip_templates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "rcs_trips",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateName = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    TaskTyp = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AgvCode = table.Column<string>(type: "character varying(5)", maxLength: 5, nullable: true),
                    PathJson = table.Column<string>(type: "jsonb", nullable: false),
                    CreateReqCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RcsTaskId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LastRcsStatus = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    StatusCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Result = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    CloseNote = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ClosedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rcs_trips", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "rcs_trip_steps",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TripId = table.Column<Guid>(type: "uuid", nullable: false),
                    StepOrder = table.Column<int>(type: "integer", nullable: false),
                    Label = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    TaskSeq = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    WaitPosition = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ChecksJson = table.Column<string>(type: "jsonb", nullable: false),
                    ReqCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ApprovedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ApprovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CallbackSeen = table.Column<bool>(type: "boolean", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    ResponseCode = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    ResponseMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ResolvedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ResolutionNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rcs_trip_steps", x => x.Id);
                    table.ForeignKey(
                        name: "FK_rcs_trip_steps_rcs_trips_TripId",
                        column: x => x.TripId,
                        principalTable: "rcs_trips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_rcs_trip_steps_TripId_StepOrder",
                table: "rcs_trip_steps",
                columns: new[] { "TripId", "StepOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rcs_trip_templates_Name",
                table: "rcs_trip_templates",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rcs_trips_CreatedAt",
                table: "rcs_trips",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_rcs_trips_RcsTaskId",
                table: "rcs_trips",
                column: "RcsTaskId");

            migrationBuilder.CreateIndex(
                name: "ux_rcs_trips_open",
                table: "rcs_trips",
                column: "ClosedAt",
                unique: true,
                filter: "\"ClosedAt\" IS NULL")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "rcs_trip_steps");

            migrationBuilder.DropTable(
                name: "rcs_trip_templates");

            migrationBuilder.DropTable(
                name: "rcs_trips");
        }
    }
}
