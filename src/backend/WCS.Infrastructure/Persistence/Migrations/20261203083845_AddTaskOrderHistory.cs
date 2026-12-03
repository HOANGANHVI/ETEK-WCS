using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WCS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTaskOrderHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ArchiveReason",
                table: "transport_tasks",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ArchivedAt",
                table: "transport_tasks",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ArchivedBy",
                table: "transport_tasks",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ArchiveReason",
                table: "transport_orders",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ArchivedAt",
                table: "transport_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ArchivedBy",
                table: "transport_orders",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_transport_tasks_ArchivedAt",
                table: "transport_tasks",
                column: "ArchivedAt");

            migrationBuilder.CreateIndex(
                name: "IX_transport_orders_ArchivedAt",
                table: "transport_orders",
                column: "ArchivedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_transport_tasks_ArchivedAt",
                table: "transport_tasks");

            migrationBuilder.DropIndex(
                name: "IX_transport_orders_ArchivedAt",
                table: "transport_orders");

            migrationBuilder.DropColumn(
                name: "ArchiveReason",
                table: "transport_tasks");

            migrationBuilder.DropColumn(
                name: "ArchivedAt",
                table: "transport_tasks");

            migrationBuilder.DropColumn(
                name: "ArchivedBy",
                table: "transport_tasks");

            migrationBuilder.DropColumn(
                name: "ArchiveReason",
                table: "transport_orders");

            migrationBuilder.DropColumn(
                name: "ArchivedAt",
                table: "transport_orders");

            migrationBuilder.DropColumn(
                name: "ArchivedBy",
                table: "transport_orders");
        }
    }
}
