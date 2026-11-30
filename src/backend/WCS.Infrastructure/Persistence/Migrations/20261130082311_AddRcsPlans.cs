using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WCS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRcsPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "leg_trigger_states",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LegId = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Phase = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Stage = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ArrivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ArrivedBy = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    PermittedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PermittedBy = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    LeftAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LeftBy = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Note = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_leg_trigger_states", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "process_rcs_plans",
                columns: table => new
                {
                    ProcessCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    PlanJson = table.Column<string>(type: "jsonb", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_process_rcs_plans", x => x.ProcessCode);
                });

            migrationBuilder.CreateIndex(
                name: "IX_leg_trigger_states_LegId_Phase",
                table: "leg_trigger_states",
                columns: new[] { "LegId", "Phase" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_leg_trigger_states_Stage",
                table: "leg_trigger_states",
                column: "Stage");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "leg_trigger_states");

            migrationBuilder.DropTable(
                name: "process_rcs_plans");
        }
    }
}
