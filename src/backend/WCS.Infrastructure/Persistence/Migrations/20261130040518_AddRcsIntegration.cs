using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WCS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRcsIntegration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ContinueHeld",
                table: "transport_tasks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ContinueRaisedReconciliation",
                table: "transport_tasks",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "BodyHash",
                table: "rcs_callback_log",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DuplicateCount",
                table: "rcs_callback_log",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Method",
                table: "rcs_callback_log",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PositionCode",
                table: "rcs_callback_log",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProcessedAt",
                table: "rcs_callback_log",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReqCode",
                table: "rcs_callback_log",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RobotCode",
                table: "rcs_callback_log",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SessionId",
                table: "rcs_callback_log",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "State",
                table: "rcs_callback_log",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                defaultValue: "Received");

            migrationBuilder.AddColumn<string>(
                name: "TaskCode",
                table: "rcs_callback_log",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "rcs_continue_requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    TriggerKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DestinationCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ReqCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    RcsTaskId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    State = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    BlockReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResponseCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ResponseMessage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    HttpStatus = table.Column<int>(type: "integer", nullable: true),
                    ResolvedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ResolutionNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rcs_continue_requests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "rcs_task_sessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OwnerKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreateReqCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RcsTaskId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    TaskIdSource = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    TaskTyp = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    AgvCode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    State = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    LastRcsStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    StatusCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ClosedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_rcs_task_sessions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_rcs_callback_log_ReqCode_TaskCode_BodyHash",
                table: "rcs_callback_log",
                columns: new[] { "ReqCode", "TaskCode", "BodyHash" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rcs_callback_log_State_ReceivedAt",
                table: "rcs_callback_log",
                columns: new[] { "State", "ReceivedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_rcs_continue_requests_ReqCode",
                table: "rcs_continue_requests",
                column: "ReqCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rcs_continue_requests_RequestCode_TriggerKey",
                table: "rcs_continue_requests",
                columns: new[] { "RequestCode", "TriggerKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rcs_continue_requests_State",
                table: "rcs_continue_requests",
                column: "State");

            migrationBuilder.CreateIndex(
                name: "IX_rcs_task_sessions_RcsTaskId",
                table: "rcs_task_sessions",
                column: "RcsTaskId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rcs_task_sessions_RequestCode",
                table: "rcs_task_sessions",
                column: "RequestCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_rcs_task_sessions_State",
                table: "rcs_task_sessions",
                column: "State");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "rcs_continue_requests");

            migrationBuilder.DropTable(
                name: "rcs_task_sessions");

            migrationBuilder.DropIndex(
                name: "IX_rcs_callback_log_ReqCode_TaskCode_BodyHash",
                table: "rcs_callback_log");

            migrationBuilder.DropIndex(
                name: "IX_rcs_callback_log_State_ReceivedAt",
                table: "rcs_callback_log");

            migrationBuilder.DropColumn(
                name: "ContinueHeld",
                table: "transport_tasks");

            migrationBuilder.DropColumn(
                name: "ContinueRaisedReconciliation",
                table: "transport_tasks");

            migrationBuilder.DropColumn(
                name: "BodyHash",
                table: "rcs_callback_log");

            migrationBuilder.DropColumn(
                name: "DuplicateCount",
                table: "rcs_callback_log");

            migrationBuilder.DropColumn(
                name: "Method",
                table: "rcs_callback_log");

            migrationBuilder.DropColumn(
                name: "PositionCode",
                table: "rcs_callback_log");

            migrationBuilder.DropColumn(
                name: "ProcessedAt",
                table: "rcs_callback_log");

            migrationBuilder.DropColumn(
                name: "ReqCode",
                table: "rcs_callback_log");

            migrationBuilder.DropColumn(
                name: "RobotCode",
                table: "rcs_callback_log");

            migrationBuilder.DropColumn(
                name: "SessionId",
                table: "rcs_callback_log");

            migrationBuilder.DropColumn(
                name: "State",
                table: "rcs_callback_log");

            migrationBuilder.DropColumn(
                name: "TaskCode",
                table: "rcs_callback_log");
        }
    }
}
