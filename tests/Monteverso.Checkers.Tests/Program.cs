using System.Text.Json;
using Monteverso.Games;
using Monteverso.Games.Checkers;
using Monteverso.Games.Checkers.Domain;
using static Monteverso.Games.Checkers.Domain.CheckersEngine;

var cases = new (string Name, Action Run)[]
{
    ("Abertura e orientação", Opening),
    ("Movimento e captura para trás", Men),
    ("Maioria global, cadeia completa e jogadas inválidas", Majority),
    ("Empates de quantidade sem preferência por dama", EqualChoice),
    ("Dama voadora: alcance e pousos", FlyingKing),
    ("Dama não atravessa peças contíguas nem da própria cor", Blockers),
    ("Retirada adiada impede inverter sobre a peça tomada", DeferredLifting),
    ("Duas cadeias legais retornam à casa inicial", RevisitedOrigin),
    ("Coroação apenas ao concluir", Promotion),
    ("Vitórias por captura e bloqueio, antes do empate", Wins),
    ("Repetição não consecutiva após reidratar estado", Repetition),
    ("Mesma posição com outro jogador não é repetição", SideMatters),
    ("20 lances de cada lado e reinício por pedra ou captura", KingClock),
    ("Contagens integrais de 5 e 20 sem injetar histórico", EntireDrawClocks),
    ("Cinco lances completos em todos os materiais tabelados", MaterialEndings),
    ("Contagem do final começa na posição estabelecida", EnteringEnding),
    ("Mudança de material não reinicia final tabelado", ContinuingEnding),
    ("Domínio da grande diagonal em ambas as cores", LongDiagonal),
    ("Playouts determinísticos, simetria e persistência", Playouts),
    ("CheckersGame: definição, modos e categorias", GameDefinition),
    ("CheckersGame: vez, trajetória e ação malformada", GameTurns),
    ("CheckersGame: vitória, empate e tempo esgotado", GameEnds),
    ("CheckersGame: lances legais só para quem joga", GameView),
    ("CheckersGame: estado legado convertido continua jogável", LegacyState)
};
int failed = 0;
foreach (var (name, run) in cases)
{
    try { run(); Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failed++; Console.Error.WriteLine($"FAIL {name}: {ex}"); }
}
Console.WriteLine($"{cases.Length - failed}/{cases.Length} passed");
return failed == 0 ? 0 : 1;

static int Square(string algebraic) => (8 - (algebraic[1] - '0')) * 8 + algebraic[0] - 'a';
static int[] Path(string moves) => moves.Split('-').Select(Square).ToArray();
static CheckersState Pos(bool white, params string[] pieces)
{
    var board = new string('.', 64).ToCharArray();
    foreach (var piece in pieces)
    {
        int square = Square(piece[1..]);
        Expect(board[square] == '.' && ((square / 8 + square % 8) % 2 == 1), $"bad fixture: {piece}");
        board[square] = piece[0];
    }
    return new CheckersState(new string(board), white);
}
static CheckersState Go(CheckersState s, string path) => Apply(s, Path(path));
static string Key(int[] path) => string.Join("-", path);
static void Expect(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
static void Moves(CheckersState state, params string[] expected)
{
    var actual = LegalMoves(state).Select(Key).Order().ToArray();
    var want = expected.Select(p => Key(Path(p))).Order().ToArray();
    Expect(actual.SequenceEqual(want), $"expected [{string.Join(", ", want)}]; actual [{string.Join(", ", actual)}]");
}
static void Reject(CheckersState state, int[] path)
{
    try { Apply(state, path); }
    catch (ArgumentException) { return; }
    throw new Exception($"accepted {Key(path)}");
}
static CheckersState Reload(CheckersState s) =>
    JsonSerializer.Deserialize<CheckersState>(JsonSerializer.Serialize(s))!;
static void Opening()
{
    var s = Initial();
    Expect(s.Board.Length == 64 && s.WhiteToMove && Result(s) == null, "initial state");
    for (int i = 0; i < 64; i++)
    {
        char expected = ((i / 8 + i % 8) % 2 == 0) ? '.' : i / 8 < 3 ? 'b' : i / 8 >= 5 ? 'w' : '.';
        Expect(s.Board[i] == expected, $"initial square {i}");
    }
    Moves(s, "a3-b4", "c3-b4", "c3-d4", "e3-d4", "e3-f4", "g3-f4", "g3-h4");
    var next = Go(s, "a3-b4");
    Expect(!next.WhiteToMove && s.Board[Square("a3")] == 'w' && next.Board[Square("a3")] == '.', "immutable turn");
    Moves(next, "b6-a5", "b6-c5", "d6-c5", "d6-e5", "f6-e5", "f6-g5", "h6-g5");
}
static void Men()
{
    Moves(Pos(true, "wc3", "bh8"), "c3-b4", "c3-d4");
    var s = Pos(true, "we5", "Bd4", "ba7");
    Moves(s, "e5-c3");
    var next = Go(s, "e5-c3");
    Expect(next.Board[Square("c3")] == 'w' && next.Board[Square("d4")] == '.', "backward capture");
}
static void Majority()
{
    var s = Pos(true, "wc3", "wg3", "bb4", "bd4", "bf6", "Bh4");
    Moves(s, "c3-e5-g7");
    foreach (var path in new[] { "c3-a5", "c3-e5", "g3-f4", "c3-g7", "c3-e5-g7-h8" }) Reject(s, Path(path));
    Reject(s, []); Reject(s, [Square("c3")]); Reject(s, [-1, 200]);
    var n = Go(s, "c3-e5-g7");
    Expect(n.Board[Square("b4")] == 'b' && n.Board[Square("h4")] == 'B' &&
        n.Board[Square("d4")] == '.' && n.Board[Square("f6")] == '.', "lift only selected victims");
    Moves(Pos(true, "wa3", "wg3", "Bb4", "bf4", "bf6"), "g3-e5-g7");
}
static void EqualChoice()
{
    Moves(Pos(true, "wc3", "Bb4", "bd4"), "c3-a5", "c3-e5");
    Moves(Pos(true, "wa3", "Wg3", "Bb4", "bf4"), "a3-c5", "g3-e5", "g3-d6", "g3-c7", "g3-b8");
}
static void FlyingKing()
{
    Moves(Pos(true, "Wa1", "bc7"), "a1-b2", "a1-c3", "a1-d4", "a1-e5", "a1-f6", "a1-g7", "a1-h8");
    Moves(Pos(true, "Wa1", "bc3"), "a1-d4", "a1-e5", "a1-f6", "a1-g7", "a1-h8");
    Moves(Pos(true, "Wa1", "bc3", "bf4"), "a1-e5-g3", "a1-e5-h2");
}
static void Blockers()
{
    Moves(Pos(true, "Wa1", "bc3", "bd4"), "a1-b2");
    var s = Pos(true, "Wa1", "wc3", "bg7");
    Reject(s, Path("a1-h8")); Reject(s, Path("a1-e5"));
}
static void DeferredLifting()
{
    Moves(Pos(true, "Wd4", "bc3", "bf6"), "d4-b2", "d4-a1", "d4-g7", "d4-h8");
}
static void RevisitedOrigin()
{
    var s = Pos(true, "wc3", "bd4", "bd6", "bb6", "bb4");
    Moves(s, "c3-e5-c7-a5-c3", "c3-a5-c7-e5-c3");
    var n = Go(s, "c3-e5-c7-a5-c3");
    Expect(n.Board[Square("c3")] == 'w' && Result(n) == "white", "return to origin");
}
static void Promotion()
{
    var s = Pos(true, "wb6", "bc7", "be7");
    Moves(s, "b6-d8-f6");
    Expect(Go(s, "b6-d8-f6").Board[Square("f6")] == 'w', "merely passing through crown row");
    s = Pos(true, "wb6", "bc7", "bf6");
    Moves(s, "b6-d8");
    Expect(Go(s, "b6-d8").Board[Square("d8")] == 'W', "no flying continuation on crowning");
    Expect(Go(Pos(false, "bb2", "wa7"), "b2-a1").Board[Square("a1")] == 'B', "black quiet promotion");
}
static void Wins()
{
    var blackWins = Pos(true, "wa7", "bb8");
    Expect(Result(blackWins) == "black", "blocked");
    Moves(blackWins);
    var s = Pos(true, "Wa1", "Bc3") with { EndingPlies = 9 };
    var n = Go(s, "a1-h8");
    Expect(Result(n) == "white", "last piece captured on deadline");
    Moves(n); Reject(n, Path("h8-a1"));
    var blockedAtLimit = Pos(true, "wa7", "Bb8") with { QuietKingPlies = 40 };
    Expect(Result(blockedAtLimit) == "black", "blockade precedes clock");
}
static void Repetition()
{
    var s = Pos(true, "Wa1", "Bh6", "wc1", "bb8");
    foreach (var p in new[] { "a1-b2", "h6-g5", "b2-a1", "g5-h6" }) s = Go(s, p);
    Expect(Result(s) == null, "two occurrences are not a draw");
    s = Reload(s);
    foreach (var p in new[] { "a1-c3", "h6-f4", "c3-a1", "f4-h6" }) s = Go(s, p);
    Expect(Result(s) == "draw", "third occurrence of starting position by a different cycle");
    Moves(s); Reject(s, Path("a1-b2"));
}
static void SideMatters()
{
    var s = Pos(true, "Wa1", "Bh6", "wc1", "bb8");
    foreach (var p in new[] { "a1-b2", "h6-g5", "b2-a1", "g5-h6" }) s = Go(s, p);
    foreach (var p in new[] { "a1-c3", "h6-f4", "c3-a1", "f4-h6" }) s = Go(s, p);
    Expect(Result(s) == "draw" && Result(s with { WhiteToMove = false }) == null, "side in repetition key");
}
static void KingClock()
{
    var s = Pos(true, "Wa1", "Bh6", "wc1", "bb8") with { QuietKingPlies = 38 };
    s = Go(s, "a1-b2");
    Expect(Result(s) == null && s.QuietKingPlies == 39, "one half move short");
    Expect(Result(Go(Reload(s), "h6-g5")) == "draw", "20 moves each");
    Expect(Go(s, "b8-c7").QuietKingPlies == 0, "man resets quiet clock");
    var taking = Pos(true, "Wa1", "Bc3", "ba7") with { QuietKingPlies = 39 };
    Expect(Go(taking, "a1-h8").QuietKingPlies == 0, "king capture resets quiet clock");
}
static void EntireDrawClocks()
{
    // Independent cycles of lengths 4 and 3. No position can occur three times before ply 48.
    string[] whites = ["a1", "b2", "c3", "d4"], blacks = ["h6", "g5", "f4"];
    foreach (int limit in new[] { 10, 40 })
    {
        var s = limit == 10 ? Pos(true, "Wa1", "Bh6") : Pos(true, "Wa1", "Bh6", "wc1", "bb8");
        for (int ply = 0; ply < limit; ply++)
        {
            Expect(Result(s) == null, $"premature draw on ply {ply} of {limit}");
            var cycle = s.WhiteToMove ? whites : blacks;
            int n = ply / 2;
            s = Go(Reload(s), $"{cycle[n % cycle.Length]}-{cycle[(n + 1) % cycle.Length]}");
        }
        Expect(Result(s) == "draw", $"missing draw after {limit} plies");
    }
}
static void MaterialEndings()
{
    string[][] fixtures =
    [
        ["Wa1", "Bh6"], ["Wa1", "Wc1", "Bh6"], ["Wa1", "wc1", "Bh6"],
        ["Wa1", "Wc1", "Bh6", "Bb8"], ["Wa1", "Wc1", "Bh6", "bb8"],
        ["Wa3", "Wc1", "We1", "Bh8"], ["Wa3", "Wc1", "we1", "Bh8"], ["Wa3", "wc1", "we1", "Bh8"]
    ];
    foreach (var pieces in fixtures)
    {
        var s = Pos(true, pieces) with { EndingPlies = 8 };
        s = Go(s, pieces[0] == "Wa3" ? "a3-b4" : "a1-b2");
        Expect(s.EndingPlies == 9 && Result(s) == null, "ninth half move: " + string.Join(" ", pieces));
        s = Go(Reload(s), pieces[^1] == "Bh8" ? "h8-g7" : "h6-g5");
        Expect(Result(s) == "draw", "tenth half move: " + string.Join(" ", pieces));
    }
}
static void EnteringEnding()
{
    var s = Pos(true, "Wa1", "Bc3", "Bh6", "Bb8");
    s = Go(s, "a1-d4");
    Expect(s.EndingPlies == 0, "move establishing material not counted");
    s = Go(s, "h6-g5");
    Expect(s.EndingPlies == 1, "first subsequent move counts");
}
static void ContinuingEnding()
{
    var s = Pos(true, "Wa1", "Wc1", "Bc3", "bh6") with { EndingPlies = 8 };
    s = Go(s, "a1-d4");
    Expect(s.EndingPlies == 0, "no automatic draw when the other side has only a man");
    s = Pos(true, "Wa1", "Wc1", "bc3", "Bh6") with { EndingPlies = 8 };
    s = Go(s, "a1-d4");
    Expect(s.EndingPlies == 9, "capture between two listed endings does not restart timer");
    Expect(Result(Go(s, "h6-g5")) == "draw", "capture preserved prior moves");
    var p = Pos(true, "Wa1", "wb6", "Bh6") with { EndingPlies = 9 };
    Expect(Result(Go(p, "b6-c7")) == "draw", "man move in ending does not reset timer");
    p = Pos(true, "Wa1", "wc7", "Bh6") with { EndingPlies = 9 };
    Expect(Result(Go(p, "c7-b8")) == "draw", "promotion between listed endings preserves timer");
}
static void LongDiagonal()
{
    var off = Pos(true, "Wa3", "Wc1", "We1", "Bh6");
    Expect(Go(off, "a3-b4").EndingPlies == 0, "off-diagonal 3:1 isn't a five-move ending");
    var leaving = Pos(false, "Wa3", "Wc1", "We1", "Bc3") with { EndingPlies = 7 };
    Expect(Go(leaving, "c3-b4").EndingPlies == 0, "departure from controlled diagonal ends special ending");
    var contested = Pos(true, "Wa1", "Wc1", "We1", "Bh8");
    Expect(Go(contested, "c1-b2").EndingPlies == 0, "shared diagonal is not controlled by the lone king");
    var on = Pos(false, "Wa1", "Bc7", "Be7", "bg7");
    var n = Go(on, "g7-h6");
    Expect(n.EndingPlies == 0, "clearing diagonal establishes the ending");
    n = Go(n, "a1-b2");
    Expect(n.EndingPlies == 1, "color mirror: lone white king");
}
static void Playouts()
{
    for (var seed = 0; seed < 12; seed++)
    {
        var rng = new Random(seed);
        var s = Initial();
        int turns = 0;
        while (Result(s) == null)
        {
            Expect(++turns < 1200, "playout not terminating");
            var moves = LegalMoves(s);
            var mirror = new CheckersState(new string(s.Board.Reverse().Select(c => c switch {
                'w' => 'b', 'W' => 'B', 'b' => 'w', 'B' => 'W', _ => '.' }).ToArray()), !s.WhiteToMove);
            var actual = moves.Select(p => Key(p.Select(i => 63 - i).ToArray())).Order();
            Expect(actual.SequenceEqual(LegalMoves(mirror).Select(Key).Order()), "rotational symmetry");
            var chosen = moves[rng.Next(moves.Count)];
            var next = Apply(s, chosen);
            Expect(Result(next) == Result(Reload(next)) && next.WhiteToMove != s.WhiteToMove, "persistent and alternating");
            s = next;
        }
        Moves(s);
    }
}

static IGame Damas() => new CheckersGame();
static GameContext<string> Turn(string state, int seat, string mode = "3+0") =>
    new(state, Damas().Info.Mode(mode)!, seat, 2, [0, 1], new FirstRandom());
static string Encode(CheckersState position, string moves = "[]") =>
    $$"""{"Position":{{JsonSerializer.Serialize(position)}},"Moves":{{moves}}}""";
static JsonElement Act(string json) => JsonDocument.Parse(json).RootElement;
static GameRuleException Refused(Action act)
{
    try { act(); }
    catch (GameRuleException ex) { return ex; }
    throw new Exception("action accepted");
}
static CheckersView See(string state, int? seat, bool finished = false)
{
    var game = Damas();
    var awaiting = JsonSerializer.Deserialize<CheckersMatch>(state)!.Position.WhiteToMove ? 0 : 1;
    return (CheckersView)game.View(new GameSight<string>(state, game.Info.Mode("3+0")!, seat, 2, [awaiting], finished));
}
static void Results(GameEnd? end, string reason, params (int Place, GameOutcome Outcome)[] seats)
{
    Expect(end is not null && end.Reason == reason, $"expected end '{reason}', got '{end?.Reason}'");
    Expect(end!.Seats.Select(s => (s.Place, s.Outcome)).SequenceEqual(seats), "seat results");
}
static void GameDefinition()
{
    var info = Damas().Info;
    Expect(info.Id == "damas" && info.Name == "Damas" && info.AgreedDraws, "identity");
    Expect(info.Problems().Count == 0, string.Join("; ", info.Problems()));
    Expect(info.ReconnectWindow == TimeSpan.FromSeconds(60) && info.FirstTurnGrace == TimeSpan.FromSeconds(5), "presence rules");
    var modes = info.Modes.Select(m => $"{m.Id}|{m.Name}|{m.RatingCategory}|{m.Clock?.Initial.TotalSeconds}|{m.Clock?.Increment.TotalSeconds}");
    Expect(modes.SequenceEqual([
        "3+0|3 + 0|Blitz|180|0", "3+2|3 + 2|Blitz|180|2", "5+0|5 + 0|Blitz|300|0", "5+3|5 + 3|Blitz|300|3",
        "10+0|10 + 0|Rápidas|600|0", "10+5|10 + 5|Rápidas|600|5", "sem-limite|Sem limite|Clássicas||"]), string.Join(", ", modes));
    Expect(info.Modes.All(m => (m.MinSeats, m.MaxSeats, m.QueueSeats) == (2, 2, 2)), "duels only");
    Expect(info.RatingCategories.SequenceEqual(["Bullet", "Blitz", "Rápidas", "Clássicas"]), "categories");
    static string Of(int seconds, int increment) =>
        CheckersGame.Category(new TimeControl(TimeSpan.FromSeconds(seconds), TimeSpan.FromSeconds(increment)));
    Expect(Of(179, 0) == "Bullet" && Of(60, 2) == "Bullet" && Of(100, 2) == "Blitz" && Of(180, 0) == "Blitz", "bullet/blitz boundary");
    Expect(Of(599, 0) == "Blitz" && Of(600, 0) == "Rápidas" && Of(400, 5) == "Rápidas", "blitz/rápidas boundary");
}
static void GameTurns()
{
    var game = Damas();
    var start = game.Start(new GameStart(game.Info.Mode("3+0")!, 2, new FirstRandom()));
    Expect(start.End is null && start.Awaiting.SequenceEqual([0]) && start.Timers is null, "white starts");
    var wrongTurn = Refused(() => game.Act(Turn(start.State, 1), Act("""{"path":[17,24]}""")));
    Expect(wrongTurn.Conflict && wrongTurn.Message == "Aguarde a sua vez.", "black waits");
    foreach (var bad in new[] { """{"path":[40,33,26]}""", """{"path":[40]}""", """{"path":[40,40,40,40,40,40,40,40,40,40,40,40,40,40]}""" })
    {
        var refused = Refused(() => game.Act(Turn(start.State, 0), Act(bad)));
        Expect(!refused.Conflict && refused.Message == "Trajetória inválida ou captura incompleta.", $"rejects {bad}");
    }
    foreach (var malformed in new[] { "{}", """{"path":null}""", """{"path":"a3-b4"}""", "[]", "7" })
    {
        var refused = Refused(() => game.Act(Turn(start.State, 0), Act(malformed)));
        Expect(!refused.Conflict && refused.Message == "Jogada inválida.", $"malformed {malformed}");
    }
    var quiet = game.Act(Turn(start.State, 0), Act($$"""{"path":[{{Square("a3")}},{{Square("b4")}}]}"""));
    Expect(quiet.End is null && quiet.Awaiting.SequenceEqual([1]), "black to move");
    var moves = JsonSerializer.Deserialize<CheckersMatch>(quiet.State)!.Moves;
    Expect(moves.Count == 1 && !moves[0].Capture && Key(moves[0].Path) == Key(Path("a3-b4")), "quiet move recorded");
    var capture = game.Act(Turn(Encode(Pos(false, "wc3", "wa1", "bd4")), 1), Act($$"""{"path":{{JsonSerializer.Serialize(Path("d4-b2"))}}}"""));
    var captured = JsonSerializer.Deserialize<CheckersMatch>(capture.State)!;
    Expect(captured.Moves.Single().Capture && captured.Position.Board[Square("c3")] == '.', "black capture recorded");
}
static void GameEnds()
{
    var game = Damas();
    var win = game.Act(Turn(Encode(Pos(true, "wc3", "bd4")), 0), Act($$"""{"path":{{JsonSerializer.Serialize(Path("c3-e5"))}}}"""));
    Expect(win.Awaiting.Count == 0, "nobody awaited after the end");
    Results(win.End, "Adversário sem lance legal", (1, GameOutcome.Win), (2, GameOutcome.Loss));
    var blackWin = game.Act(Turn(Encode(Pos(false, "wc3", "bd4", "bb6")), 1), Act($$"""{"path":{{JsonSerializer.Serialize(Path("d4-b2"))}}}"""));
    Results(blackWin.End, "Adversário sem lance legal", (2, GameOutcome.Loss), (1, GameOutcome.Win));
    var draw = game.Act(Turn(Encode(Pos(true, "Wa1", "wb6", "Bh6") with { EndingPlies = 9 }), 0),
        Act($$"""{"path":{{JsonSerializer.Serialize(Path("b6-c7"))}}}"""));
    Results(draw.End, "Empate pelo regulamento", (1, GameOutcome.Draw), (1, GameOutcome.Draw));
    var start = game.Start(new GameStart(game.Info.Mode("3+0")!, 2, new FirstRandom()));
    Results(game.Timeout(Turn(start.State, 0)).End, "Tempo esgotado", (2, GameOutcome.Loss), (1, GameOutcome.Win));
    var afterMove = game.Act(Turn(start.State, 0), Act($$"""{"path":{{JsonSerializer.Serialize(Path("a3-b4"))}}}"""));
    Results(game.Timeout(Turn(afterMove.State, 1)).End, "Tempo esgotado", (1, GameOutcome.Win), (2, GameOutcome.Loss));
    try
    {
        game.Leave(Turn(start.State, 0));
        throw new Exception("duels never continue after a seat leaves");
    }
    catch (NotSupportedException) { }
}
static void GameView()
{
    var state = Damas().Start(new GameStart(Damas().Info.Mode("sem-limite")!, 2, new FirstRandom())).State;
    var white = See(state, 0);
    Expect(white.WhiteToMove && white.Board == Initial().Board && white.Moves.Count == 0, "position");
    Expect(white.LegalMoves.Select(Key).Order().SequenceEqual(LegalMoves(Initial()).Select(Key).Order()), "white sees its moves");
    Expect(See(state, 1).LegalMoves.Count == 0, "black does not see white's moves");
    Expect(See(state, null).LegalMoves.Count == 0, "spectator sees no moves");
    Expect(See(state, 0, finished: true).LegalMoves.Count == 0, "finished match has no moves");
    var json = JsonSerializer.Serialize(Damas().View(new GameSight<string>(state, Damas().Info.Mode("3+0")!, 0, 2, [0], false)),
        new JsonSerializerOptions(JsonSerializerDefaults.Web));
    Expect(json.StartsWith("""{"board":""") && json.Contains("\"whiteToMove\":true") && json.Contains("\"legalMoves\":[[") &&
        json.EndsWith("\"moves\":[]}"), json);
}
static void LegacyState()
{
    // Shape produced by the MultiplayerGames migration: CONCAT('{"Position":', StateJson, ',"Moves":', MovesJson, '}').
    var position = Apply(Initial(), Path("a3-b4"));
    var legacy = $$"""{"Position":{{JsonSerializer.Serialize(position)}},"Moves":[{"Path":{{JsonSerializer.Serialize(Path("a3-b4"))}},"Capture":false}]}""";
    var view = See(legacy, 1);
    Expect(!view.WhiteToMove && view.Moves.Single().Path.SequenceEqual(Path("a3-b4")) && view.LegalMoves.Count > 0, "legacy view");
    var next = Damas().Act(Turn(legacy, 1), Act($$"""{"path":{{JsonSerializer.Serialize(LegalMoves(position)[0])}}}"""));
    var stored = JsonDocument.Parse(next.State).RootElement;
    Expect(stored.GetProperty("Moves").GetArrayLength() == 2 && stored.GetProperty("Position").GetProperty("WhiteToMove").GetBoolean(),
        "state keeps PascalCase members");
    var replayed = Apply(position, LegalMoves(position)[0]);
    var restored = JsonSerializer.Deserialize<CheckersMatch>(next.State)!.Position;
    Expect(restored.Board == replayed.Board && restored.WhiteToMove == replayed.WhiteToMove &&
        restored.QuietKingPlies == replayed.QuietKingPlies && restored.EndingPlies == replayed.EndingPlies &&
        restored.PriorPositions.SequenceEqual(replayed.PriorPositions), "round trip keeps the draw counters");
    Expect(Result(restored) is null, "still playing");
}

sealed class FirstRandom : IGameRandom
{
    public int Next(int maxExclusive) => 0;
}
