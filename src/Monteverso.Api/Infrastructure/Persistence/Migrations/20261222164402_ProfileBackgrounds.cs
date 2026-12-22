using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Monteverso.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProfileBackgrounds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProfileBackgroundColor",
                table: "AspNetUsers",
                type: "nvarchar(7)",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProfileBackgroundId",
                table: "AspNetUsers",
                type: "uniqueidentifier",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ProfileBackgroundColor",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "ProfileBackgroundId",
                table: "AspNetUsers");
        }
    }
}
