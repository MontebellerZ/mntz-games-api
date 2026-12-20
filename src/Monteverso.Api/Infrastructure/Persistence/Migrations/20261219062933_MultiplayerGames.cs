using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Monteverso.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Moves Damas from dedicated columns to the generic table model: seats, game state owned by the game, rooms and
    /// tickets for any game. Existing matches, invites, queue tickets and ratings are converted, not discarded.
    /// </summary>
    public partial class MultiplayerGames : Migration
    {
        // EF's idempotent script runs ALTER and UPDATE in one batch; EXEC binds the new columns after the ALTER.
        static void Exec(MigrationBuilder migrationBuilder, string sql) =>
            migrationBuilder.Sql($"EXEC(N'{sql.Replace("'", "''")}');");

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(name: "CreatedAt", table: "Tickets", newName: "QueuedAt");
            migrationBuilder.AddColumn<string>(name: "Game", table: "Tickets", type: "nvarchar(32)", maxLength: 32, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<string>(name: "Mode", table: "Tickets", type: "nvarchar(24)", maxLength: 24, nullable: false, defaultValue: "");

            migrationBuilder.AddColumn<string>(name: "Game", table: "Matches", type: "nvarchar(32)", maxLength: 32, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<string>(name: "Mode", table: "Matches", type: "nvarchar(24)", maxLength: 24, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<string>(name: "Category", table: "Matches", type: "nvarchar(24)", maxLength: 24, nullable: true);
            migrationBuilder.AddColumn<DateTimeOffset>(name: "CreatedAt", table: "Matches", type: "datetimeoffset", nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));
            migrationBuilder.AddColumn<int>(name: "DeadlineSeat", table: "Matches", type: "int", nullable: true);

            migrationBuilder.CreateTable(
                name: "MatchSeats",
                columns: table => new
                {
                    MatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Seat = table.Column<int>(type: "int", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    ClockMs = table.Column<long>(type: "bigint", nullable: true),
                    AwaitedSince = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Place = table.Column<int>(type: "int", nullable: true),
                    Outcome = table.Column<string>(type: "nvarchar(8)", maxLength: 8, nullable: true),
                    LeftAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Abandoned = table.Column<bool>(type: "bit", nullable: false),
                    DrawOffered = table.Column<bool>(type: "bit", nullable: false),
                    DrawDeclined = table.Column<bool>(type: "bit", nullable: false),
                    Rematch = table.Column<bool>(type: "bit", nullable: false),
                    RatingJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MatchSeats", x => new { x.MatchId, x.Seat });
                    table.ForeignKey(name: "FK_MatchSeats_AspNetUsers_UserId", column: x => x.UserId,
                        principalTable: "AspNetUsers", principalColumn: "Id");
                    table.ForeignKey(name: "FK_MatchSeats_Matches_MatchId", column: x => x.MatchId,
                        principalTable: "Matches", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Rooms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(48)", maxLength: 48, nullable: false),
                    Game = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Mode = table.Column<string>(type: "nvarchar(24)", maxLength: 24, nullable: false),
                    Capacity = table.Column<int>(type: "int", nullable: false),
                    Public = table.Column<bool>(type: "bit", nullable: false),
                    HostId = table.Column<string>(type: "nvarchar(450)", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CheckDeadline = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Rooms", x => x.Id);
                    table.ForeignKey(name: "FK_Rooms_AspNetUsers_HostId", column: x => x.HostId,
                        principalTable: "AspNetUsers", principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "RoomMembers",
                columns: table => new
                {
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    RoomId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JoinedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Ready = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoomMembers", x => x.UserId);
                    table.ForeignKey(name: "FK_RoomMembers_AspNetUsers_UserId", column: x => x.UserId,
                        principalTable: "AspNetUsers", principalColumn: "Id");
                    table.ForeignKey(name: "FK_RoomMembers_Rooms_RoomId", column: x => x.RoomId,
                        principalTable: "Rooms", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
                });

            // The rating category follows the estimated duration per player with 40 increments, as in CheckersGame.
            // Legacy matches have no creation time; the start of the last turn keeps their relative order.
            Exec(migrationBuilder, """
                UPDATE m SET
                    Game = N'damas',
                    Mode = m.Rhythm,
                    Category = CASE WHEN c.Seconds IS NULL THEN N'Clássicas' WHEN c.Seconds < 180 THEN N'Bullet'
                                    WHEN c.Seconds < 600 THEN N'Blitz' ELSE N'Rápidas' END,
                    CreatedAt = m.TurnStartedAt,
                    DeadlineSeat = CASE WHEN m.Deadline IS NULL OR m.FinishedAt IS NOT NULL THEN NULL
                                        WHEN m.WhiteToMove = 1 THEN 0 ELSE 1 END,
                    StateJson = CONCAT(N'{"Position":', m.StateJson, N',"Moves":', m.MovesJson, N'}')
                FROM Matches m
                CROSS APPLY (SELECT CASE WHEN m.Rhythm = N'sem-limite' THEN NULL ELSE
                    60 * TRY_CAST(LEFT(m.Rhythm, CHARINDEX(N'+', m.Rhythm + N'+') - 1) AS int)
                    + 40 * TRY_CAST(SUBSTRING(m.Rhythm, CHARINDEX(N'+', m.Rhythm + N'+') + 1, 12) AS int) END) c(Seconds);
                """);

            // Seat 0 is white and seat 1 black. Resignations and abandonments free the losing seat at the end.
            Exec(migrationBuilder, """
                INSERT INTO MatchSeats (MatchId, Seat, UserId, ClockMs, AwaitedSince, Place, Outcome, LeftAt, Abandoned,
                    DrawOffered, DrawDeclined, Rematch, RatingJson)
                SELECT m.Id, s.Seat, s.UserId,
                    CASE WHEN m.Rhythm = N'sem-limite' THEN NULL ELSE s.Ms END,
                    CASE WHEN m.FinishedAt IS NULL AND s.Moving = 1 THEN m.TurnStartedAt END,
                    CASE WHEN m.Result IS NULL THEN NULL WHEN m.Result IN (N'draw', s.Side) THEN 1 ELSE 2 END,
                    CASE WHEN m.Result IS NULL THEN NULL WHEN m.Result = N'draw' THEN N'Draw'
                         WHEN m.Result = s.Side THEN N'Win' ELSE N'Loss' END,
                    CASE WHEN m.Result NOT IN (N'draw', s.Side) AND m.Reason IN (N'Desistência', N'Abandono por desconexão')
                         THEN m.FinishedAt END,
                    CASE WHEN m.Result NOT IN (N'draw', s.Side) AND m.Reason = N'Abandono por desconexão' THEN 1 ELSE 0 END,
                    CASE WHEN m.DrawOfferedBy = s.Side THEN 1 ELSE 0 END,
                    CASE WHEN m.DrawDeclinedBy = s.Side THEN 1 ELSE 0 END,
                    CASE WHEN m.RematchBy = s.Side THEN 1 ELSE 0 END,
                    CASE s.Seat WHEN 0 THEN JSON_QUERY(m.RatingJson, '$.White') ELSE JSON_QUERY(m.RatingJson, '$.Black') END
                FROM Matches m
                CROSS APPLY (VALUES (0, N'white', m.WhiteId, m.WhiteMs, CAST(m.WhiteToMove AS int)),
                                    (1, N'black', m.BlackId, m.BlackMs, 1 - CAST(m.WhiteToMove AS int))) s(Seat, Side, UserId, Ms, Moving);
                """);

            // Invites become private two-seat rooms hosted by their author; queue tickets keep their entry time.
            Exec(migrationBuilder, """
                UPDATE Tickets SET Game = N'damas', Mode = Rhythm;
                INSERT INTO Rooms (Id, Code, Game, Mode, Capacity, [Public], HostId, CreatedAt, CheckDeadline)
                SELECT NEWID(), InviteCode, N'damas', Rhythm, 2, 0, UserId, QueuedAt, NULL FROM Tickets WHERE InviteCode IS NOT NULL;
                INSERT INTO RoomMembers (UserId, RoomId, JoinedAt, ExpiresAt, Ready)
                SELECT t.UserId, r.Id, t.QueuedAt, t.ExpiresAt, 1 FROM Tickets t JOIN Rooms r ON r.Code = t.InviteCode;
                DELETE FROM Tickets WHERE InviteCode IS NOT NULL;
                """);

            // Ratings are keyed by the stable game id instead of the display name.
            Exec(migrationBuilder, """
                UPDATE Ratings SET Game = N'damas' WHERE Game = N'Damas';
                UPDATE RatingCenters SET Game = N'damas' WHERE Game = N'Damas';
                """);

            migrationBuilder.DropForeignKey(name: "FK_Matches_AspNetUsers_BlackId", table: "Matches");
            migrationBuilder.DropForeignKey(name: "FK_Matches_AspNetUsers_WhiteId", table: "Matches");
            migrationBuilder.DropIndex(name: "IX_Tickets_InviteCode", table: "Tickets");
            migrationBuilder.DropIndex(name: "IX_Tickets_Rhythm_CreatedAt", table: "Tickets");
            migrationBuilder.DropIndex(name: "IX_Matches_BlackId_FinishedAt", table: "Matches");
            migrationBuilder.DropIndex(name: "IX_Matches_WhiteId_FinishedAt", table: "Matches");
            migrationBuilder.DropColumn(name: "InviteCode", table: "Tickets");
            migrationBuilder.DropColumn(name: "Rhythm", table: "Tickets");
            foreach (var column in new[] { "BlackId", "BlackMs", "DrawDeclinedBy", "DrawOfferedBy", "MovesJson", "RatingJson",
                         "RematchBy", "Result", "Rhythm", "WhiteId", "WhiteMs", "WhiteToMove" })
                migrationBuilder.DropColumn(name: column, table: "Matches");

            migrationBuilder.CreateIndex(name: "IX_Tickets_Game_Mode_QueuedAt", table: "Tickets", columns: new[] { "Game", "Mode", "QueuedAt" });
            migrationBuilder.CreateIndex(name: "IX_Matches_Game_Category_Deadline", table: "Matches", columns: new[] { "Game", "Category", "Deadline" });
            migrationBuilder.CreateIndex(name: "IX_MatchSeats_UserId_LeftAt", table: "MatchSeats", columns: new[] { "UserId", "LeftAt" });
            migrationBuilder.CreateIndex(name: "IX_RoomMembers_ExpiresAt", table: "RoomMembers", column: "ExpiresAt");
            migrationBuilder.CreateIndex(name: "IX_RoomMembers_RoomId", table: "RoomMembers", column: "RoomId");
            migrationBuilder.CreateIndex(name: "IX_Rooms_CheckDeadline", table: "Rooms", column: "CheckDeadline", filter: "[CheckDeadline] IS NOT NULL");
            migrationBuilder.CreateIndex(name: "IX_Rooms_Code", table: "Rooms", column: "Code", unique: true);
            migrationBuilder.CreateIndex(name: "IX_Rooms_Game_Public_CreatedAt", table: "Rooms", columns: new[] { "Game", "Public", "CreatedAt" });
            migrationBuilder.CreateIndex(name: "IX_Rooms_HostId", table: "Rooms", column: "HostId");
        }

        /// <summary>
        /// Restores the Damas-only model. Tables of other games, tables with other seat counts, public rooms, rooms with
        /// guests and pending queue proposals cannot be represented and are discarded.
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(name: "IX_Tickets_Game_Mode_QueuedAt", table: "Tickets");
            migrationBuilder.DropIndex(name: "IX_Matches_Game_Category_Deadline", table: "Matches");

            migrationBuilder.RenameColumn(name: "QueuedAt", table: "Tickets", newName: "CreatedAt");
            migrationBuilder.AddColumn<string>(name: "InviteCode", table: "Tickets", type: "nvarchar(48)", maxLength: 48, nullable: true);
            migrationBuilder.AddColumn<string>(name: "Rhythm", table: "Tickets", type: "nvarchar(12)", maxLength: 12, nullable: false, defaultValue: "");

            migrationBuilder.AddColumn<string>(name: "Rhythm", table: "Matches", type: "nvarchar(12)", maxLength: 12, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<string>(name: "WhiteId", table: "Matches", type: "nvarchar(450)", nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<string>(name: "BlackId", table: "Matches", type: "nvarchar(450)", nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<long>(name: "WhiteMs", table: "Matches", type: "bigint", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<long>(name: "BlackMs", table: "Matches", type: "bigint", nullable: false, defaultValue: 0L);
            migrationBuilder.AddColumn<bool>(name: "WhiteToMove", table: "Matches", type: "bit", nullable: false, defaultValue: false);
            migrationBuilder.AddColumn<string>(name: "MovesJson", table: "Matches", type: "nvarchar(max)", nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<string>(name: "Result", table: "Matches", type: "nvarchar(8)", maxLength: 8, nullable: true);
            migrationBuilder.AddColumn<string>(name: "RatingJson", table: "Matches", type: "nvarchar(max)", nullable: true);
            migrationBuilder.AddColumn<string>(name: "DrawOfferedBy", table: "Matches", type: "nvarchar(8)", maxLength: 8, nullable: true);
            migrationBuilder.AddColumn<string>(name: "DrawDeclinedBy", table: "Matches", type: "nvarchar(8)", maxLength: 8, nullable: true);
            migrationBuilder.AddColumn<string>(name: "RematchBy", table: "Matches", type: "nvarchar(8)", maxLength: 8, nullable: true);

            Exec(migrationBuilder, """
                DELETE FROM Matches WHERE Game <> N'damas' OR (SELECT COUNT(*) FROM MatchSeats s WHERE s.MatchId = Matches.Id) <> 2;
                UPDATE m SET
                    Rhythm = m.Mode, WhiteId = w.UserId, BlackId = b.UserId,
                    WhiteMs = COALESCE(w.ClockMs, 0), BlackMs = COALESCE(b.ClockMs, 0),
                    WhiteToMove = CAST(JSON_VALUE(m.StateJson, '$.Position.WhiteToMove') AS bit),
                    MovesJson = COALESCE(JSON_QUERY(m.StateJson, '$.Moves'), N'[]'),
                    StateJson = JSON_QUERY(m.StateJson, '$.Position'),
                    Result = CASE WHEN w.Outcome IS NULL THEN NULL WHEN w.Outcome = N'Draw' THEN N'draw'
                                  WHEN w.Outcome = N'Win' THEN N'white' ELSE N'black' END,
                    DrawOfferedBy = CASE WHEN w.DrawOffered = 1 THEN N'white' WHEN b.DrawOffered = 1 THEN N'black' END,
                    DrawDeclinedBy = CASE WHEN w.DrawDeclined = 1 THEN N'white' WHEN b.DrawDeclined = 1 THEN N'black' END,
                    RematchBy = CASE WHEN w.Rematch = 1 THEN N'white' WHEN b.Rematch = 1 THEN N'black' END,
                    RatingJson = CASE WHEN w.RatingJson IS NOT NULL AND b.RatingJson IS NOT NULL
                                      THEN CONCAT(N'{"White":', w.RatingJson, N',"Black":', b.RatingJson, N'}') END
                FROM Matches m
                JOIN MatchSeats w ON w.MatchId = m.Id AND w.Seat = 0
                JOIN MatchSeats b ON b.MatchId = m.Id AND b.Seat = 1;
                """);

            Exec(migrationBuilder, """
                DELETE FROM Tickets WHERE Game <> N'damas';
                UPDATE Tickets SET Rhythm = Mode;
                INSERT INTO Tickets (UserId, Rhythm, InviteCode, CreatedAt, ExpiresAt, Game, Mode)
                SELECT r.HostId, r.Mode, r.Code, r.CreatedAt, h.ExpiresAt, r.Game, r.Mode
                FROM Rooms r JOIN RoomMembers h ON h.RoomId = r.Id AND h.UserId = r.HostId
                WHERE r.Game = N'damas' AND r.[Public] = 0 AND r.Capacity = 2
                    AND NOT EXISTS (SELECT 1 FROM RoomMembers g WHERE g.RoomId = r.Id AND g.UserId <> r.HostId)
                    AND NOT EXISTS (SELECT 1 FROM Tickets t WHERE t.UserId = r.HostId);
                UPDATE Ratings SET Game = N'Damas' WHERE Game = N'damas';
                UPDATE RatingCenters SET Game = N'Damas' WHERE Game = N'damas';
                """);

            migrationBuilder.DropTable(name: "MatchSeats");
            migrationBuilder.DropTable(name: "RoomMembers");
            migrationBuilder.DropTable(name: "Rooms");
            migrationBuilder.DropColumn(name: "Game", table: "Tickets");
            migrationBuilder.DropColumn(name: "Mode", table: "Tickets");
            foreach (var column in new[] { "Category", "CreatedAt", "DeadlineSeat", "Game", "Mode" })
                migrationBuilder.DropColumn(name: column, table: "Matches");

            migrationBuilder.CreateIndex(name: "IX_Tickets_InviteCode", table: "Tickets", column: "InviteCode", unique: true,
                filter: "[InviteCode] IS NOT NULL");
            migrationBuilder.CreateIndex(name: "IX_Tickets_Rhythm_CreatedAt", table: "Tickets", columns: new[] { "Rhythm", "CreatedAt" });
            migrationBuilder.CreateIndex(name: "IX_Matches_BlackId_FinishedAt", table: "Matches", columns: new[] { "BlackId", "FinishedAt" });
            migrationBuilder.CreateIndex(name: "IX_Matches_WhiteId_FinishedAt", table: "Matches", columns: new[] { "WhiteId", "FinishedAt" });
            migrationBuilder.AddForeignKey(name: "FK_Matches_AspNetUsers_BlackId", table: "Matches", column: "BlackId",
                principalTable: "AspNetUsers", principalColumn: "Id");
            migrationBuilder.AddForeignKey(name: "FK_Matches_AspNetUsers_WhiteId", table: "Matches", column: "WhiteId",
                principalTable: "AspNetUsers", principalColumn: "Id");
        }
    }
}
