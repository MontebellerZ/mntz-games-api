namespace Monteverso.Games.Checkers.Domain;

public static class CheckersEngine
{
    private static readonly (int Row, int Col)[] Directions = [(-1, -1), (-1, 1), (1, -1), (1, 1)];
    private sealed record Move(int[] Path, ulong Victims);

    public static CheckersState Initial()
    {
        var board = new char[64];
        for (int i = 0; i < board.Length; i++)
            board[i] = !Playable(i) ? '.' : i / 8 < 3 ? 'b' : i / 8 >= 5 ? 'w' : '.';
        return new CheckersState(new string(board), true);
    }

    public static IReadOnlyList<int[]> LegalMoves(CheckersState state)
    {
        Validate(state);
        if (Elimination(state) != null || IsDraw(state)) return [];
        return Generate(state).Select(m => m.Path).ToArray();
    }

    public static CheckersState Apply(CheckersState state, int[] path)
    {
        ArgumentNullException.ThrowIfNull(path);
        Validate(state);
        var move = path.Length is >= 2 and <= 13 && Elimination(state) == null && !IsDraw(state)
            ? Generate(state).Find(m => path.AsSpan().SequenceEqual(m.Path)) : null;
        if (move == null) throw new ArgumentException("Trajetória ilegal nesta posição.", nameof(path));

        var board = state.Board.ToCharArray();
        int from = move.Path[0], to = move.Path[^1];
        char piece = board[from];
        board[from] = '.';
        for (int i = 0; i < 64; i++)
            if ((move.Victims & (1UL << i)) != 0) board[i] = '.';
        board[to] = piece switch { 'w' when to < 8 => 'W', 'b' when to >= 56 => 'B', _ => piece };

        var next = new CheckersState(new string(board), !state.WhiteToMove);
        bool reversible = move.Victims == 0 && King(piece);
        return next with
        {
            QuietKingPlies = reversible ? state.QuietKingPlies + 1 : 0,
            PriorPositions = reversible ? state.PriorPositions.Add(PositionKey(state)) : [],
            EndingPlies = FiveMoveEnding(state.Board) && FiveMoveEnding(next.Board) ? state.EndingPlies + 1 : 0
        };
    }

    public static string? Result(CheckersState state)
    {
        Validate(state);
        if (Elimination(state) is { } winner) return winner;
        if (Generate(state).Count == 0) return state.WhiteToMove ? "black" : "white";
        return IsDraw(state) ? "draw" : null;
    }

    private static string? Elimination(CheckersState s)
    {
        if (s.Board.AsSpan().IndexOfAny('w', 'W') < 0) return "black";
        if (s.Board.AsSpan().IndexOfAny('b', 'B') < 0) return "white";
        return null;
    }

    private static string PositionKey(CheckersState s) => (s.WhiteToMove ? "w" : "b") + s.Board;

    private static bool IsDraw(CheckersState s)
    {
        if (s.QuietKingPlies >= 40 || (s.EndingPlies >= 10 && FiveMoveEnding(s.Board))) return true;
        if (s.PriorPositions.Length < 2) return false;
        string current = PositionKey(s);
        return s.PriorPositions.Count(p => p == current) >= 2;
    }

    private static bool FiveMoveEnding(string board)
    {
        int wk = 0, bk = 0, wm = 0, bm = 0, onDiagonal = 0;
        char diagonalPiece = '.';
        for (int i = 0; i < 64; i++)
        {
            char piece = board[i];
            switch (piece)
            {
                case 'W': wk++; break;
                case 'B': bk++; break;
                case 'w': wm++; break;
                case 'b': bm++; break;
                default: continue;
            }
            if (i / 8 + i % 8 == 7) { onDiagonal++; diagonalPiece = piece; }
        }
        return Listed(wk, wm, bk, bm, onDiagonal == 1 && diagonalPiece == 'B')
            || Listed(bk, bm, wk, wm, onDiagonal == 1 && diagonalPiece == 'W');

        static bool Listed(int kings, int men, int otherKings, int otherMen, bool opponentControlsDiagonal) =>
            (kings, men, otherKings, otherMen) switch
            {
                (1, 0, 1, 0) or (2, 0, 1, 0) or (1, 1, 1, 0) or (2, 0, 2, 0) or (2, 0, 1, 1) => true,
                (3, 0, 1, 0) or (2, 1, 1, 0) or (1, 2, 1, 0) => opponentControlsDiagonal,
                _ => false
            };
    }

    private static bool King(char piece) => piece is 'W' or 'B';
    private static bool White(char piece) => piece is 'w' or 'W';
    private static bool Playable(int i) => ((i / 8 + i % 8) & 1) == 1;
    private static bool Inside(int row, int col) => (uint)row < 8 && (uint)col < 8;

    private static void Validate(CheckersState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Board is not { Length: 64 } || s.QuietKingPlies < 0 || s.EndingPlies < 0 || s.PriorPositions.IsDefault)
            throw new ArgumentException("Estado de damas inválido.", nameof(s));
        int white = 0, black = 0;
        for (int i = 0; i < 64; i++)
        {
            char p = s.Board[i];
            if (p == '.') continue;
            if (p is not ('w' or 'W' or 'b' or 'B') || !Playable(i))
                throw new ArgumentException($"Peça inválida na casa {i}.", nameof(s));
            if (White(p)) white++; else black++;
        }
        if (white > 12 || black > 12 || white + black == 0)
            throw new ArgumentException("Quantidade de peças inválida.", nameof(s));
    }

    private static List<Move> Generate(CheckersState state)
    {
        var board = state.Board.ToCharArray();
        List<Move> best = [];
        int maximum = 0;
        List<int> path = [];
        for (int from = 0; from < board.Length; from++)
        {
            char piece = board[from];
            if (piece == '.' || White(piece) != state.WhiteToMove) continue;
            // Only the moving piece is lifted. Jumped pieces stay on their original squares.
            board[from] = '.';
            path.Add(from);
            Search(from, piece, 0);
            path.Clear();
            board[from] = piece;
        }
        if (best.Count != 0) return best;

        for (int from = 0; from < board.Length; from++)
        {
            char piece = board[from];
            if (piece == '.' || White(piece) != state.WhiteToMove) continue;
            foreach (var (dr, dc) in Directions)
            {
                if (!King(piece) && dr != (state.WhiteToMove ? -1 : 1)) continue;
                int r = from / 8 + dr, c = from % 8 + dc;
                while (Inside(r, c) && board[r * 8 + c] == '.')
                {
                    best.Add(new Move([from, r * 8 + c], 0));
                    if (!King(piece)) break;
                    r += dr; c += dc;
                }
            }
        }
        return best;

        void Search(int at, char piece, ulong victims)
        {
            bool continued = false, king = King(piece);
            foreach (var (dr, dc) in Directions)
            {
                int r = at / 8 + dr, c = at % 8 + dc;
                if (king)
                    while (Inside(r, c) && board[r * 8 + c] == '.') { r += dr; c += dc; }
                if (!Inside(r, c)) continue;
                int target = r * 8 + c;
                char opponent = board[target];
                ulong bit = 1UL << target;
                if (opponent == '.' || White(opponent) == state.WhiteToMove || (victims & bit) != 0) continue;
                r += dr; c += dc;
                while (Inside(r, c) && board[r * 8 + c] == '.')
                {
                    continued = true;
                    int landing = r * 8 + c;
                    path.Add(landing);
                    Search(landing, piece, victims | bit);
                    path.RemoveAt(path.Count - 1);
                    if (!king) break;
                    r += dr; c += dc;
                }
            }
            int captures = path.Count - 1;
            if (continued || captures == 0 || captures < maximum) return;
            if (captures > maximum) { best.Clear(); maximum = captures; }
            best.Add(new Move([.. path], victims));
        }
    }
}
