using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Monteverso.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RatingCentersAndStandings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RankedAt",
                table: "Ratings",
                type: "datetimeoffset",
                nullable: true);

            // Reconstruct only complete histories, ignoring shields, game count and the private MD3 balance.
            const string backfill = """
                ;WITH Results AS (
                    SELECT p.UserId, s.SeasonId, s.Category, s.Games, m.FinishedAt,
                        CONCAT(s.League, ':', s.Division, ':', s.Pdl, ':', s.SeriesWins, ':', s.SeriesLosses) AS Standing
                    FROM Matches m
                    CROSS APPLY (VALUES (m.WhiteId, JSON_QUERY(m.RatingJson, '$.White')),
                                        (m.BlackId, JSON_QUERY(m.RatingJson, '$.Black'))) p(UserId, Summary)
                    CROSS APPLY OPENJSON(p.Summary) WITH (
                        SeasonId int '$.Season', Category nvarchar(24) '$.Rank.Category', Games int '$.Rank.Games',
                        League nvarchar(24) '$.Rank.League', Division int '$.Rank.Division', Pdl int '$.Rank.Pdl',
                        SeriesWins int '$.Rank.SeriesWins', SeriesLosses int '$.Rank.SeriesLosses'
                    ) s
                    WHERE m.FinishedAt IS NOT NULL AND s.Games >= 5
                ), Changes AS (
                    SELECT *, LAG(Standing) OVER (PARTITION BY UserId, SeasonId, Category ORDER BY Games) AS Prior
                    FROM Results
                ), Reached AS (
                    SELECT UserId, SeasonId, Category, MAX(Games) AS Games,
                        MAX(CASE WHEN Prior IS NULL OR Prior <> Standing THEN FinishedAt END) AS RankedAt
                    FROM Changes
                    GROUP BY UserId, SeasonId, Category
                    HAVING COUNT(DISTINCT Games) = MAX(Games) - 4
                )
                UPDATE r SET RankedAt = h.RankedAt
                FROM Ratings r JOIN Reached h ON h.UserId = r.UserId AND h.SeasonId = r.SeasonId
                    AND h.Category = r.Category AND h.Games = r.Games
                WHERE r.Game = N'Damas';
                """;
            // EF's idempotent script puts ALTER and UPDATE in one batch. Bind RankedAt after the ALTER.
            migrationBuilder.Sql($"EXEC(N'{backfill.Replace("'", "''")}');");

            migrationBuilder.CreateTable(
                name: "RatingCenters",
                columns: table => new
                {
                    Game = table.Column<string>(type: "nvarchar(48)", maxLength: 48, nullable: false),
                    Category = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    SeasonId = table.Column<int>(type: "int", nullable: false),
                    Mmr = table.Column<double>(type: "float", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RatingCenters", x => new { x.Game, x.Category, x.SeasonId });
                    table.ForeignKey(
                        name: "FK_RatingCenters_Seasons_SeasonId",
                        column: x => x.SeasonId,
                        principalTable: "Seasons",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RatingCenters_SeasonId",
                table: "RatingCenters",
                column: "SeasonId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RatingCenters");

            migrationBuilder.DropColumn(
                name: "RankedAt",
                table: "Ratings");
        }
    }
}
