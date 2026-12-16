using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Monteverso.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountChallengeLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Pending challenges stored code and token together; they are invalidated and a new email is needed.
            migrationBuilder.Sql("UPDATE [AccountChallenges] SET [Secret] = NULL;");

            migrationBuilder.AddColumn<byte[]>(
                name: "LinkHash",
                table: "AccountChallenges",
                type: "varbinary(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountChallenges_LinkHash",
                table: "AccountChallenges",
                column: "LinkHash",
                unique: true,
                filter: "[LinkHash] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AccountChallenges_LinkHash",
                table: "AccountChallenges");

            migrationBuilder.DropColumn(
                name: "LinkHash",
                table: "AccountChallenges");
        }
    }
}
