using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WCS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBufferSensors : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "buffer_mismatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LocationCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    InventoryOccupied = table.Column<bool>(type: "boolean", nullable: false),
                    SensorOccupied = table.Column<bool>(type: "boolean", nullable: false),
                    RackCount = table.Column<int>(type: "integer", nullable: false),
                    DetectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ResolvedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_buffer_mismatches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "buffer_sensors",
                columns: table => new
                {
                    LocationCode = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PlcId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Address = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_buffer_sensors", x => x.LocationCode);
                });

            migrationBuilder.CreateIndex(
                name: "IX_buffer_mismatches_DetectedAt",
                table: "buffer_mismatches",
                column: "DetectedAt");

            migrationBuilder.CreateIndex(
                name: "IX_buffer_mismatches_LocationCode_Status",
                table: "buffer_mismatches",
                columns: new[] { "LocationCode", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "buffer_mismatches");

            migrationBuilder.DropTable(
                name: "buffer_sensors");
        }
    }
}
