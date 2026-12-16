using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Monteverso.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AccountProfileChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "DisplayName",
                table: "AspNetUsers",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: false,
                collation: "Latin1_General_100_CI_AS_SC",
                oldClrType: typeof(string),
                oldType: "nvarchar(80)",
                oldMaxLength: 80);

            // Names were free text before, so legacy duplicates (under the new case-insensitive collation) must be renamed
            // before the unique index exists. The account with a confirmed email (else the lowest id) keeps its name; each
            // other one gets " " + the first 8 characters of its id, plus "-2", "-3"... if that name is already taken.
            // Accounts are handled one at a time and every candidate is checked against all current names, so a rename
            // can neither match an existing account nor another generated name. The stem is cut in UTF-16 units (BIN2),
            // as the nvarchar(80) limit counts them, dropping a surrogate pair that would be split.
            migrationBuilder.Sql("""
                DECLARE @Id nvarchar(450), @Stem nvarchar(80), @Attempt int, @Suffix nvarchar(30), @Cut nvarchar(80), @Name nvarchar(80);
                DECLARE [Losers] CURSOR LOCAL STATIC FORWARD_ONLY READ_ONLY FOR
                    SELECT [Id], [DisplayName]
                    FROM (SELECT [Id], [DisplayName],
                                 ROW_NUMBER() OVER (PARTITION BY [DisplayName] ORDER BY [EmailConfirmed] DESC, [Id]) AS [Rank]
                          FROM [AspNetUsers]) AS [Ranked]
                    WHERE [Rank] > 1
                    ORDER BY [Id];
                OPEN [Losers];
                FETCH NEXT FROM [Losers] INTO @Id, @Stem;
                WHILE @@FETCH_STATUS = 0
                BEGIN
                    SET @Attempt = 1;
                    WHILE 1 = 1
                    BEGIN
                        SET @Suffix = N' ' + LEFT(REPLACE(@Id, N'-', N''), 8)
                            + CASE WHEN @Attempt = 1 THEN N'' ELSE N'-' + CAST(@Attempt AS nvarchar(11)) END;
                        SET @Cut = SUBSTRING(@Stem COLLATE Latin1_General_100_BIN2, 1, 80 - DATALENGTH(@Suffix) / 2);
                        IF UNICODE(RIGHT(@Cut COLLATE Latin1_General_100_BIN2, 1)) BETWEEN 55296 AND 56319
                            SET @Cut = LEFT(@Cut COLLATE Latin1_General_100_BIN2, DATALENGTH(@Cut) / 2 - 1);
                        SET @Name = @Cut + @Suffix;
                        IF NOT EXISTS (SELECT 1 FROM [AspNetUsers] WHERE [DisplayName] = @Name COLLATE Latin1_General_100_CI_AS_SC) BREAK;
                        SET @Attempt += 1;
                    END;
                    UPDATE [AspNetUsers] SET [DisplayName] = @Name WHERE [Id] = @Id;
                    FETCH NEXT FROM [Losers] INTO @Id, @Stem;
                END;
                CLOSE [Losers];
                DEALLOCATE [Losers];
                """);

            migrationBuilder.AddColumn<string>(
                name: "Target",
                table: "AccountChallenges",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AspNetUsers_DisplayName",
                table: "AspNetUsers",
                column: "DisplayName",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AspNetUsers_DisplayName",
                table: "AspNetUsers");

            migrationBuilder.DropColumn(
                name: "Target",
                table: "AccountChallenges");

            migrationBuilder.AlterColumn<string>(
                name: "DisplayName",
                table: "AspNetUsers",
                type: "nvarchar(80)",
                maxLength: 80,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(80)",
                oldMaxLength: 80,
                oldCollation: "Latin1_General_100_CI_AS_SC");
        }
    }
}
