using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Monteverso.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MatchPresenceRematch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DrawDeclinedBy",
                table: "Matches",
                type: "nvarchar(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RematchBy",
                table: "Matches",
                type: "nvarchar(8)",
                maxLength: 8,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RematchDeclined",
                table: "Matches",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "RematchId",
                table: "Matches",
                type: "uniqueidentifier",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DrawDeclinedBy",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "RematchBy",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "RematchDeclined",
                table: "Matches");

            migrationBuilder.DropColumn(
                name: "RematchId",
                table: "Matches");
        }
    }
}
