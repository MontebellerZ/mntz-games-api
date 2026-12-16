using System.Text.Json;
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
    ("Playouts determinísticos, simetria e persistência", Playouts)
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
