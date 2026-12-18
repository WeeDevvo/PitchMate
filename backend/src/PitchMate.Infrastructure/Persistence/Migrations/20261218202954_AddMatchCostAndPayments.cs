using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PitchMate.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMatchCostAndPayments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_paid",
                table: "match_participant",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "paid_at",
                table: "match_participant",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "currency",
                table: "match",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<string>(
                name: "payment_notes",
                table: "match",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "total_cost",
                table: "match",
                type: "numeric(10,2)",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_match_total_cost_positive",
                table: "match",
                sql: "total_cost IS NULL OR total_cost > 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_match_total_cost_positive",
                table: "match");

            migrationBuilder.DropColumn(
                name: "is_paid",
                table: "match_participant");

            migrationBuilder.DropColumn(
                name: "paid_at",
                table: "match_participant");

            migrationBuilder.DropColumn(
                name: "currency",
                table: "match");

            migrationBuilder.DropColumn(
                name: "payment_notes",
                table: "match");

            migrationBuilder.DropColumn(
                name: "total_cost",
                table: "match");
        }
    }
}
