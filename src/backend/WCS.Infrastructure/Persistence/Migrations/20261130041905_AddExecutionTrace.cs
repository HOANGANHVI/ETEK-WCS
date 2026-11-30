using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace WCS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddExecutionTrace : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "data_changes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Seq = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EntityType = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    EntityId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    ChangeType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ChangesJson = table.Column<string>(type: "text", nullable: false),
                    Source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Actor = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_data_changes", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_rcs_callback_log_SessionId",
                table: "rcs_callback_log",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_rcs_callback_log_TaskCode",
                table: "rcs_callback_log",
                column: "TaskCode");

            migrationBuilder.CreateIndex(
                name: "IX_plc_comm_log_StationId_OccurredAt",
                table: "plc_comm_log",
                columns: new[] { "StationId", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_data_changes_EntityId",
                table: "data_changes",
                column: "EntityId");

            migrationBuilder.CreateIndex(
                name: "IX_data_changes_OccurredAt",
                table: "data_changes",
                column: "OccurredAt");

            migrationBuilder.CreateIndex(
                name: "IX_data_changes_OwnerId_Seq",
                table: "data_changes",
                columns: new[] { "OwnerId", "Seq" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "data_changes");

            migrationBuilder.DropIndex(
                name: "IX_rcs_callback_log_SessionId",
                table: "rcs_callback_log");

            migrationBuilder.DropIndex(
                name: "IX_rcs_callback_log_TaskCode",
                table: "rcs_callback_log");

            migrationBuilder.DropIndex(
                name: "IX_plc_comm_log_StationId_OccurredAt",
                table: "plc_comm_log");
        }
    }
}
