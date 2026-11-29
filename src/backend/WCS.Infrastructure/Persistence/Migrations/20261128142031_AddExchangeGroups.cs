using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WCS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddExchangeGroups : Migration
    {
        // old code, new code, request type and rack kind the default process of that code has
        private static readonly (string Old, string New, string Type, string Kind)[] Codes =
        [
            ("PH2-12", "PH2-14", "PickupRequest", "Empty"), ("PH2-11", "PH2-13", "PickupRequest", "Full"), ("PH2-10", "PH2-12", "DeliveryRequest", "Full"),
            ("PH2-09", "PH2-11", "PickupRequest", "Empty"), ("PH2-08", "PH2-10", "DeliveryRequest", "Empty"), ("PH2-07", "PH2-09", "PickupRequest", "Full"),
            ("PH2-06", "PH2-08", "ManualRequest", "Full"), ("PH2-05", "PH2-07", "ManualRequest", "Empty"),
        ];

        /// <summary>All or nothing: when a target code is already taken, or a process under a source code is not of the expected request type and rack kind, no code is changed.</summary>
        private static string Renumber(bool forward)
        {
            var moves = (forward ? Codes : Codes.Reverse()).Select(c => forward ? c : (Old: c.New, New: c.Old, c.Type, c.Kind)).ToList();
            var taken = forward ? new[] { "PH2-13", "PH2-14" } : new[] { "PH2-05", "PH2-06" };
            var mismatch = string.Join(" OR ", moves.Select(m => $"(\"Code\" = '{m.Old}' AND (\"RequestType\" <> '{m.Type}' OR \"RackKind\" <> '{m.Kind}'))"));
            var updates = string.Join("\n", moves.Select(m =>
                $"""
                    INSERT INTO audit_log ("Id", "OccurredAt", "Actor", "ActorRole", "Action", "TargetType", "TargetId", "Result", "Detail")
                    SELECT gen_random_uuid(), now(), 'MIGRATION', 'System', 'PROCESS_RENUMBER', 'BusinessProcess', '{m.New}', 'Success', 'CR-073: process code {m.Old} -> {m.New} (same process, same id)'
                    FROM business_processes WHERE "Code" = '{m.Old}';
                    UPDATE business_processes SET "Code" = '{m.New}' WHERE "Code" = '{m.Old}';
                """));
            return $"""
                DO $$
                BEGIN
                  IF EXISTS (SELECT 1 FROM business_processes WHERE "Code" IN ('{taken[0]}', '{taken[1]}') OR {mismatch}) THEN
                    RAISE WARNING 'CR-073: the Phase 2 process codes were not changed: the existing processes do not match the default catalog';
                  ELSE
                {updates}
                  END IF;
                END $$;
                """;
        }

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExchangeGroup",
                table: "transport_orders",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ExchangeId",
                table: "transport_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExchangeGroup",
                table: "business_processes",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_transport_orders_ExchangeId",
                table: "transport_orders",
                column: "ExchangeId");

            // CR-073: the default Phase 2 processes move two codes up so that PH2-05/PH2-06 are free for the A3/A4 <-> D1/D2 exchange. The process rows keep their ids, versions,
            // routes, queue scopes and orders; finished orders keep the code they were created with.
            migrationBuilder.Sql(Renumber(forward: true));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // refused (the codes are left as they are) while PH2-05 or PH2-06 exist: remove or rename those processes first
            migrationBuilder.Sql(Renumber(forward: false));

            migrationBuilder.DropIndex(
                name: "IX_transport_orders_ExchangeId",
                table: "transport_orders");

            migrationBuilder.DropColumn(
                name: "ExchangeGroup",
                table: "transport_orders");

            migrationBuilder.DropColumn(
                name: "ExchangeId",
                table: "transport_orders");

            migrationBuilder.DropColumn(
                name: "ExchangeGroup",
                table: "business_processes");
        }
    }
}
