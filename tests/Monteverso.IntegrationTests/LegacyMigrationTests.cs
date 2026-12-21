using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Monteverso.Games;
using Monteverso.Games.Checkers;
using Monteverso.Games.Checkers.Domain;
using Monteverso.Infrastructure.Persistence;
using Monteverso.Platform.Accounts;
using Monteverso.Platform.Lobby;
using Monteverso.Platform.Matches;
using Monteverso.Platform.Ratings;
using Xunit;
using Regex = System.Text.RegularExpressions.Regex;

namespace Monteverso.Integration;

public sealed partial class OnlineGameTests
{
    const string LegacySchema = "20261216155927_RatingCentersAndStandings";
    const string MultiplayerGames = "20261219062933_MultiplayerGames";

    /// <summary>A row of the Damas-only Matches table that preceded the generic table model.</summary>
    sealed record LegacyMatch
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public required string WhiteId { get; init; }
        public required string BlackId { get; init; }
        public required string Rhythm { get; init; }
        public string StateJson { get; init; } = "{}";
        public string MovesJson { get; init; } = "[]";
        public long WhiteMs { get; init; }
        public long BlackMs { get; init; }
        public bool WhiteToMove { get; init; } = true;
        public DateTimeOffset TurnStartedAt { get; init; }
        public DateTimeOffset? Deadline { get; init; }
        public DateTimeOffset? FinishedAt { get; init; }
        public string? Result { get; init; }
        public string? Reason { get; init; }
        public string? DrawOfferedBy { get; init; }
        public string? DrawDeclinedBy { get; init; }
        public string? RematchBy { get; init; }
        public Guid? RematchId { get; init; }
        public bool RematchDeclined { get; init; }
        public int Version { get; init; }
        public string? RatingJson { get; init; }
    }

    /// <summary>A queue ticket or, with <see cref="InviteCode"/>, a private invite of the Damas-only lobby.</summary>
    sealed record LegacyTicket
    {
        public required string UserId { get; init; }
        public required string Rhythm { get; init; }
        public string? InviteCode { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset ExpiresAt { get; init; }
    }

    sealed record TableRow(Guid Id, string Game, string Mode, string? Category, DateTimeOffset CreatedAt, DateTimeOffset TurnStartedAt,
        DateTimeOffset? Deadline, int? DeadlineSeat, DateTimeOffset? FinishedAt, string? Reason, Guid? RematchId, bool RematchDeclined,
        int Version);

    sealed record SeatRow(Guid MatchId, int Seat, string UserId, long? ClockMs, DateTimeOffset? AwaitedSince, int? Place,
        GameOutcome? Outcome, DateTimeOffset? LeftAt, bool Abandoned, bool DrawOffered, bool DrawDeclined, bool Rematch, string? RatingJson);

    sealed record RoomRow(string Code, string Game, string Mode, int Capacity, bool Public, string? HostId, DateTimeOffset CreatedAt,
        DateTimeOffset? CheckDeadline);

    sealed record MemberRow(string Code, string UserId, DateTimeOffset JoinedAt, DateTimeOffset ExpiresAt, bool Ready);

    sealed record TicketRow(string UserId, string Game, string Mode, DateTimeOffset QueuedAt, DateTimeOffset ExpiresAt);

    /// <summary>Everything the generic model holds, in a stable order and without generated room ids.</summary>
    sealed record Conversion(List<TableRow> Tables, List<SeatRow> Seats, List<string> States, List<RoomRow> Rooms,
        List<MemberRow> Members, List<TicketRow> Tickets, List<string> Ratings);

    /// <summary>Runs raw SQL as written: EF's raw SQL APIs would treat JSON braces as format placeholders.</summary>
    static async Task Sql(AppDbContext db, string sql, params object?[] values)
    {
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            for (var i = 0; i < values.Length; i++)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@p" + i;
                parameter.Value = values[i] ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>Runs a generated script batch by batch on one connection, as sqlcmd would.</summary>
    static async Task RunScript(AppDbContext db, string script, int times = 1)
    {
        var batches = Regex.Split(script, @"(?im)^\s*GO\s*$").Where(b => !string.IsNullOrWhiteSpace(b)).ToArray();
        await db.Database.OpenConnectionAsync();
        try
        {
            for (var run = 0; run < times; run++)
                foreach (var batch in batches)
                    await Sql(db, batch);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    static string Columns<T>() => string.Join(", ", typeof(T).GetProperties().Select(p => p.Name));

    static Task Insert<T>(AppDbContext db, string table, T row) where T : notnull
    {
        var properties = typeof(T).GetProperties();
        return Sql(db, $"INSERT INTO {table} ({Columns<T>()}) VALUES ({string.Join(", ", properties.Select((_, i) => "@p" + i))})",
            [.. properties.Select(p => p.GetValue(row))]);
    }

    static Task InsertLegacy(AppDbContext db, LegacyMatch match) => Insert(db, "Matches", match);

    static async Task<List<LegacyMatch>> LegacyMatches(AppDbContext db)
    {
        var sql = "SELECT " + Columns<LegacyMatch>() + " FROM Matches";
        return [.. (await db.Database.SqlQueryRaw<LegacyMatch>(sql).ToListAsync()).OrderBy(m => m.Id)];
    }

    static async Task<List<LegacyTicket>> LegacyTickets(AppDbContext db)
    {
        var sql = "SELECT " + Columns<LegacyTicket>() + " FROM Tickets";
        return [.. (await db.Database.SqlQueryRaw<LegacyTicket>(sql).ToListAsync()).OrderBy(t => t.UserId, StringComparer.Ordinal)];
    }

    /// <summary>Ratings and rating centers as "user:game:category" keys; both live through the migration.</summary>
    static async Task<List<string>> RatingKeys(AppDbContext db) =>
    [
        .. (await db.Ratings.Select(r => r.UserId + ":" + r.Game + ":" + r.Category).ToListAsync())
            .Concat(await db.RatingCenters.Select(c => "center:" + c.Game + ":" + c.Category).ToListAsync())
            .Order(StringComparer.Ordinal)
    ];

    static async Task<Conversion> Converted(AppDbContext db)
    {
        var matches = (await db.Matches.AsNoTracking().Include(m => m.Seats).ToListAsync()).OrderBy(m => m.Id).ToList();
        var rooms = (await db.Rooms.AsNoTracking().Include(r => r.Members).ToListAsync()).OrderBy(r => r.Code, StringComparer.Ordinal).ToList();
        var tickets = await db.Tickets.AsNoTracking().ToListAsync();
        return new(
            [.. matches.Select(m => new TableRow(m.Id, m.Game, m.Mode, m.Category, m.CreatedAt, m.TurnStartedAt, m.Deadline,
                m.DeadlineSeat, m.FinishedAt, m.Reason, m.RematchId, m.RematchDeclined, m.Version))],
            [.. matches.SelectMany(m => m.Seats.OrderBy(s => s.Seat)).Select(s => new SeatRow(s.MatchId, s.Seat, s.UserId, s.ClockMs,
                s.AwaitedSince, s.Place, s.Outcome, s.LeftAt, s.Abandoned, s.DrawOffered, s.DrawDeclined, s.Rematch, s.RatingJson))],
            [.. matches.Select(m => m.StateJson)],
            [.. rooms.Select(r => new RoomRow(r.Code, r.Game, r.Mode, r.Capacity, r.Public, r.HostId, r.CreatedAt, r.CheckDeadline))],
            [.. rooms.SelectMany(r => r.Members.OrderBy(m => m.UserId, StringComparer.Ordinal)
                .Select(m => new MemberRow(r.Code, m.UserId, m.JoinedAt, m.ExpiresAt, m.Ready)))],
            [.. tickets.OrderBy(t => t.UserId, StringComparer.Ordinal).Select(t => new TicketRow(t.UserId, t.Game, t.Mode, t.QueuedAt, t.ExpiresAt))],
            await RatingKeys(db));
    }

    [Fact]
    public async Task MigrationConvertsLegacyDamasTablesInvitesTicketsAndRatingsAndRevertsThem()
    {
        await using var scratch = await ScratchDatabase.CreateAsync();
        var db = scratch.Context;
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(LegacySchema);
        var t0 = new DateTimeOffset(2026, 12, 18, 20, 0, 0, TimeSpan.FromHours(-3));
        db.Seasons.Add(new Season { Id = 1, StartsAt = t0.AddDays(-10) });
        foreach (var id in "abcdefghi")
            db.Users.Add(new AppUser { Id = id.ToString(), DisplayName = "Player " + id });
        await db.SaveChangesAsync();

        var initial = CheckersEngine.Initial();
        var opening = CheckersEngine.LegalMoves(initial)[0];
        var position = CheckersEngine.Apply(initial, opening);
        CheckersMove[] moves = [new(opening, false)];
        string whiteToMove = JsonSerializer.Serialize(initial), blackToMove = JsonSerializer.Serialize(position),
            played = JsonSerializer.Serialize(moves);
        var won = new RatingResultResponse(1, new RankResponse("Rápidas", 21, "Ouro", 1, 40, null, null, 0), 18, false);
        var lost = new RatingResultResponse(1, new RankResponse("Rápidas", 21, "Prata", 3, 12, null, null, 0), -17, false);
        // Open, black to move, white offered a draw.
        var m1 = new LegacyMatch
        {
            WhiteId = "a", BlackId = "b", Rhythm = "3+2", StateJson = blackToMove, MovesJson = played, WhiteMs = 171_000,
            BlackMs = 180_000, WhiteToMove = false, TurnStartedAt = t0, Deadline = t0.AddMinutes(3), DrawOfferedBy = "white", Version = 1
        };
        // Rated white win on time; black asked for a rematch.
        var m2 = new LegacyMatch
        {
            WhiteId = "e", BlackId = "f", Rhythm = "10+5", StateJson = blackToMove, MovesJson = played, WhiteMs = 300_000,
            WhiteToMove = false, TurnStartedAt = t0.AddHours(-2), FinishedAt = t0.AddHours(-1), Result = "white",
            Reason = "Tempo esgotado", RematchBy = "black", Version = 40,
            RatingJson = JsonSerializer.Serialize(new { White = won, Black = lost })
        };
        var m3 = new LegacyMatch
        {
            WhiteId = "a", BlackId = "e", Rhythm = "5+0", StateJson = whiteToMove, WhiteMs = 100_000, BlackMs = 90_000,
            TurnStartedAt = t0.AddHours(-3), FinishedAt = t0.AddHours(-3).AddMinutes(1), Result = "draw", Reason = "Empate por acordo",
            DrawDeclinedBy = "black", Version = 50
        };
        var m4 = new LegacyMatch
        {
            WhiteId = "f", BlackId = "g", Rhythm = "3+0", StateJson = blackToMove, MovesJson = played, WhiteMs = 60_000,
            BlackMs = 50_000, WhiteToMove = false, TurnStartedAt = t0.AddHours(-4), FinishedAt = t0.AddHours(-4).AddMinutes(2),
            Result = "white", Reason = "Desistência", RematchId = Guid.NewGuid(), Version = 9
        };
        var m5 = new LegacyMatch
        {
            WhiteId = "g", BlackId = "h", Rhythm = "10+0", StateJson = whiteToMove, WhiteMs = 400_000, BlackMs = 500_000,
            TurnStartedAt = t0.AddHours(-5), FinishedAt = t0.AddHours(-5).AddMinutes(5), Result = "black",
            Reason = "Abandono por desconexão", RematchDeclined = true, Version = 20
        };
        // Untimed and open: the deadline is the reconnection window of the player to move.
        var m6 = new LegacyMatch
        {
            WhiteId = "h", BlackId = "i", Rhythm = "sem-limite", StateJson = whiteToMove, TurnStartedAt = t0.AddMinutes(-1),
            Deadline = t0.AddMinutes(4)
        };
        LegacyMatch[] legacy = [m1, m2, m3, m4, m5, m6];
        foreach (var match in legacy) await InsertLegacy(db, match);
        var queued = new LegacyTicket { UserId = "c", Rhythm = "5+3", CreatedAt = t0.AddSeconds(-30), ExpiresAt = t0.AddSeconds(60) };
        var invite = new LegacyTicket
        {
            UserId = "d", Rhythm = "10+5", InviteCode = new string('d', 48), CreatedAt = t0.AddSeconds(-100), ExpiresAt = t0.AddDays(1)
        };
        await Insert(db, "Tickets", queued);
        await Insert(db, "Tickets", invite);
        await Sql(db, """
            INSERT INTO Ratings (UserId, Game, Category, SeasonId, Mmr, Games, Tier, Points, Shields, RetryAdvantage)
            VALUES (N'a', N'Damas', N'Blitz', 1, 900, 3, 0, 0, 0, 0), (N'e', N'Damas', N'Rápidas', 1, 1250, 25, 12, 40, 0, 0),
                   (N'a', N'Outro', N'Única', 1, 700, 1, 0, 0, 0, 0);
            INSERT INTO RatingCenters (Game, Category, SeasonId, Mmr) VALUES (N'Damas', N'Blitz', 1, 800), (N'Outro', N'Única', 1, 800);
            """);
        List<string> RatingsOf(string damas) =>
        [
            .. new[] { $"a:{damas}:Blitz", $"e:{damas}:Rápidas", "a:Outro:Única", $"center:{damas}:Blitz", "center:Outro:Única" }
                .Order(StringComparer.Ordinal)
        ];
        Assert.Equal(RatingsOf("Damas"), await RatingKeys(db));

        // Deployment path: the idempotent script, run twice. It stops at MultiplayerGames, so every migration up to it is
        // applied and any later one stays pending.
        await RunScript(db, migrator.GenerateScript(LegacySchema, MultiplayerGames, MigrationsSqlGenerationOptions.Idempotent), times: 2);
        var migrations = db.Database.GetMigrations().ToList();
        Assert.Single(migrations, id => id == MultiplayerGames);
        var throughTarget = migrations.IndexOf(MultiplayerGames) + 1;
        Assert.Equal(migrations.Take(throughTarget), await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(migrations.Skip(throughTarget), await db.Database.GetPendingMigrationsAsync());
        var converted = await Converted(db);
        TableRow[] tables =
        [
            new(m1.Id, Damas, "3+2", "Blitz", t0, t0, t0.AddMinutes(3), CheckersGame.Black, null, null, null, false, 1),
            new(m2.Id, Damas, "10+5", "Rápidas", m2.TurnStartedAt, m2.TurnStartedAt, null, null, m2.FinishedAt, "Tempo esgotado", null, false, 40),
            new(m3.Id, Damas, "5+0", "Blitz", m3.TurnStartedAt, m3.TurnStartedAt, null, null, m3.FinishedAt, "Empate por acordo", null, false, 50),
            new(m4.Id, Damas, "3+0", "Blitz", m4.TurnStartedAt, m4.TurnStartedAt, null, null, m4.FinishedAt, "Desistência", m4.RematchId, false, 9),
            new(m5.Id, Damas, "10+0", "Rápidas", m5.TurnStartedAt, m5.TurnStartedAt, null, null, m5.FinishedAt, "Abandono por desconexão",
                null, true, 20),
            new(m6.Id, Damas, "sem-limite", "Clássicas", m6.TurnStartedAt, m6.TurnStartedAt, m6.Deadline, CheckersGame.White, null, null,
                null, false, 0)
        ];
        Assert.Equal(tables.OrderBy(t => t.Id), converted.Tables);
        var modes = new CheckersGame().Info;
        Assert.All(converted.Tables, t => Assert.Equal(modes.Mode(t.Mode)!.RatingCategory, t.Category));
        SeatRow[] seats =
        [
            new(m1.Id, 0, "a", 171_000, null, null, null, null, false, true, false, false, null),
            new(m1.Id, 1, "b", 180_000, t0, null, null, null, false, false, false, false, null),
            new(m2.Id, 0, "e", 300_000, null, 1, GameOutcome.Win, null, false, false, false, false, JsonSerializer.Serialize(won)),
            new(m2.Id, 1, "f", 0, null, 2, GameOutcome.Loss, null, false, false, false, true, JsonSerializer.Serialize(lost)),
            new(m3.Id, 0, "a", 100_000, null, 1, GameOutcome.Draw, null, false, false, false, false, null),
            new(m3.Id, 1, "e", 90_000, null, 1, GameOutcome.Draw, null, false, false, true, false, null),
            new(m4.Id, 0, "f", 60_000, null, 1, GameOutcome.Win, null, false, false, false, false, null),
            new(m4.Id, 1, "g", 50_000, null, 2, GameOutcome.Loss, m4.FinishedAt, false, false, false, false, null),
            new(m5.Id, 0, "g", 400_000, null, 2, GameOutcome.Loss, m5.FinishedAt, true, false, false, false, null),
            new(m5.Id, 1, "h", 500_000, null, 1, GameOutcome.Win, null, false, false, false, false, null),
            new(m6.Id, 0, "h", null, m6.TurnStartedAt, null, null, null, false, false, false, false, null),
            new(m6.Id, 1, "i", null, null, null, null, null, false, false, false, false, null)
        ];
        Assert.Equal(seats.OrderBy(s => s.MatchId).ThenBy(s => s.Seat), converted.Seats);

        // The game resumes the open matches from the converted state.
        var states = converted.Tables.Zip(converted.States).ToDictionary(p => p.First.Id, p => JsonSerializer.Deserialize<CheckersMatch>(p.Second)!);
        Assert.Equal(JsonSerializer.Serialize(new CheckersMatch(position, moves)), JsonSerializer.Serialize(states[m1.Id]));
        Assert.Equal(JsonSerializer.Serialize(new CheckersMatch(initial, [])), JsonSerializer.Serialize(states[m6.Id]));
        Assert.NotEmpty(CheckersEngine.LegalMoves(states[m1.Id].Position));

        Assert.Equal([new RoomRow(invite.InviteCode!, Damas, "10+5", 2, false, "d", invite.CreatedAt, null)], converted.Rooms);
        Assert.Equal([new MemberRow(invite.InviteCode!, "d", invite.CreatedAt, invite.ExpiresAt, true)], converted.Members);
        Assert.Equal([new TicketRow("c", Damas, "5+3", queued.CreatedAt, queued.ExpiresAt)], converted.Tickets);
        Assert.Equal(RatingsOf(Damas), converted.Ratings);

        // Rows the Damas-only model cannot hold: another game, three seats, a public room, a room with a guest, a queue
        // proposal, a room whose host also queues, a private room of another game and a ticket of another game.
        db.ChangeTracker.Clear();
        db.Matches.AddRange(
            new Match
            {
                Game = "outro", Mode = "livre", StateJson = "{}", CreatedAt = t0, TurnStartedAt = t0,
                Seats = [new MatchSeat { Seat = 0, UserId = "c" }, new MatchSeat { Seat = 1, UserId = "d" }]
            },
            new Match
            {
                Game = Damas, Mode = "5+0", Category = "Blitz", StateJson = "{}", CreatedAt = t0, TurnStartedAt = t0,
                Seats = [new MatchSeat { Seat = 0, UserId = "g" }, new MatchSeat { Seat = 1, UserId = "h" }, new MatchSeat { Seat = 2, UserId = "i" }]
            });
        LobbyRoom Room(char code, string game, bool open, string? host, params string[] members) => new()
        {
            Code = new string(code, 48), Game = game, Mode = "5+0", Capacity = 2, Public = open, HostId = host, CreatedAt = t0,
            CheckDeadline = host is null ? t0.AddSeconds(60) : null,
            Members = [.. members.Select(m => new RoomMember { UserId = m, JoinedAt = t0, ExpiresAt = t0.AddHours(1), Ready = m == host })]
        };
        db.Rooms.AddRange(Room('e', Damas, true, "e", "e"), Room('f', Damas, false, "f", "f", "g"), Room('h', Damas, false, null, "h", "i"),
            Room('c', Damas, false, "c", "c"), Room('a', "outro", false, "a", "a"));
        db.Tickets.Add(new LobbyTicket { UserId = "b", Game = "outro", Mode = "livre", QueuedAt = t0, ExpiresAt = t0.AddMinutes(1) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(LegacySchema);
        Assert.Equal(legacy.OrderBy(m => m.Id), await LegacyMatches(db));
        Assert.Equal([queued, invite], await LegacyTickets(db));
        Assert.Equal(RatingsOf("Damas"), await RatingKeys(db));

        await migrator.MigrateAsync();
        Assert.Equal(JsonSerializer.Serialize(converted), JsonSerializer.Serialize(await Converted(db)));
    }
}
