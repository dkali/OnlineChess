using System;
using System.Collections.Generic;
using System.Linq;

namespace OnlineChess.Data
{
    public enum SessionState
    {
        Preparation,
        InGame
    }

    public readonly record struct ChessMove(
        int FromRow,
        int FromColumn,
        int ToRow,
        int ToColumn,
        bool IsEnPassant = false,
        bool IsCastling = false,
        bool IsPromotion = false);

    public class GameSession
    {
        private static readonly Dictionary<string, Figures> FiguresBySymbol =
            ChessFigures.Codes.ToDictionary(pair => pair.Value, pair => (Figures)pair.Key);

        private static readonly (int Row, int Column)[] KnightOffsets =
        {
            (-2, -1), (-2, 1), (-1, -2), (-1, 2),
            (1, -2), (1, 2), (2, -1), (2, 1)
        };

        private static readonly (int Row, int Column)[] KingOffsets =
        {
            (-1, -1), (-1, 0), (-1, 1), (0, -1),
            (0, 1), (1, -1), (1, 0), (1, 1)
        };

        private static readonly (int Row, int Column)[] RookDirections =
        {
            (-1, 0), (1, 0), (0, -1), (0, 1)
        };

        private static readonly (int Row, int Column)[] BishopDirections =
        {
            (-1, -1), (-1, 1), (1, -1), (1, 1)
        };

        private bool _whiteKingSideCastle = true;
        private bool _whiteQueenSideCastle = true;
        private bool _blackKingSideCastle = true;
        private bool _blackQueenSideCastle = true;
        private (int Row, int Column)? _enPassantTarget;

        public string SessionId { get; set; }
        public string OwnerId { get; set; }
        public List<string> Players { get; set; }
        public SessionState SessionState { get; set; }
        public FieldData Field { get; set; }
        public string WhitePlayer { get; set; }
        public string BlackPlayer { get; set; }
        public string OponentId { get; set; }
        public bool WhiteTurn { get; set; }
        public string EatenWhites { get; set; }
        public string EatenBlacks { get; set; }
        public string Winner { get; set; }
        public string DrawReason { get; private set; }
        public bool IsGameOver => !string.IsNullOrEmpty(Winner) || !string.IsNullOrEmpty(DrawReason);
        public List<string> Messages { get; set; }

        public GameSession()
        {
            Players = new List<string>();
            SessionId = Guid.NewGuid().ToString();
            SessionState = SessionState.Preparation;
            Field = new FieldData();
            WhiteTurn = true;
            EatenBlacks = string.Empty;
            EatenWhites = string.Empty;
            Winner = string.Empty;
            DrawReason = string.Empty;
            Messages = new List<string>();
        }

        public void StartGame()
        {
            if (string.IsNullOrWhiteSpace(WhitePlayer) ||
                string.IsNullOrWhiteSpace(BlackPlayer) ||
                WhitePlayer == BlackPlayer)
            {
                throw new InvalidOperationException("A game requires two different players.");
            }

            Field = new FieldData();
            Field.InitFigures();
            SessionState = SessionState.InGame;
            WhiteTurn = true;
            EatenWhites = string.Empty;
            EatenBlacks = string.Empty;
            Winner = string.Empty;
            DrawReason = string.Empty;
            _whiteKingSideCastle = true;
            _whiteQueenSideCastle = true;
            _blackKingSideCastle = true;
            _blackQueenSideCastle = true;
            _enPassantTarget = null;
        }

        public bool IsItMyTurn(string accountId)
        {
            return SessionState == SessionState.InGame &&
                !IsGameOver &&
                (WhiteTurn ? WhitePlayer == accountId : BlackPlayer == accountId);
        }

        public List<ChessMove> GetLegalMoves(int fromRow, int fromColumn)
        {
            if (SessionState != SessionState.InGame || IsGameOver || !IsBoardSquare(fromRow, fromColumn))
            {
                return new List<ChessMove>();
            }

            var board = GetBoardValues();
            if (!TryGetFigure(board[fromRow, fromColumn], out var figure) || IsWhiteFigure(figure) != WhiteTurn)
            {
                return new List<ChessMove>();
            }

            return GetLegalMoves(board, WhiteTurn)
                .Where(move => move.FromRow == fromRow && move.FromColumn == fromColumn)
                .ToList();
        }

        public bool IsInCheck(bool white)
        {
            return IsKingInCheck(GetBoardValues(), white);
        }

        public bool TryMove(string accountId, ChessMove requestedMove, Figures? promotionFigure = null)
        {
            if (!IsItMyTurn(accountId))
            {
                return false;
            }

            ChessMove? legalMove = GetLegalMoves(requestedMove.FromRow, requestedMove.FromColumn)
                .Where(move => move.ToRow == requestedMove.ToRow && move.ToColumn == requestedMove.ToColumn)
                .Select(move => (ChessMove?)move)
                .FirstOrDefault();

            if (legalMove is not { } move)
            {
                return false;
            }

            var movingPiece = Field.GameField[move.FromRow][move.FromColumn].Value;
            if (!TryGetFigure(movingPiece, out var movingFigure))
            {
                return false;
            }

            if (move.IsPromotion)
            {
                if (promotionFigure is null || !IsValidPromotion(promotionFigure.Value, WhiteTurn))
                {
                    return false;
                }
            }
            else if (promotionFigure is not null)
            {
                return false;
            }

            var captureRow = move.IsEnPassant ? move.FromRow : move.ToRow;
            var captureColumn = move.ToColumn;
            var capturedPiece = Field.GameField[captureRow][captureColumn].Value;
            Figures? capturedFigure = TryGetFigure(capturedPiece, out var parsedCaptured)
                ? parsedCaptured
                : null;

            UpdateCastlingRights(movingFigure, move.FromRow, move.FromColumn,
                capturedFigure, captureRow, captureColumn);

            if (!string.IsNullOrEmpty(capturedPiece))
            {
                if (WhiteTurn)
                {
                    EatenBlacks += capturedPiece;
                }
                else
                {
                    EatenWhites += capturedPiece;
                }
            }

            var board = GetBoardValues();
            ApplyMove(board, move, promotionFigure);
            CopyBoardToField(board);

            _enPassantTarget = null;
            if (movingFigure is Figures.WhiteChessPawn or Figures.BlackChessPawn &&
                Math.Abs(move.ToRow - move.FromRow) == 2)
            {
                _enPassantTarget = ((move.FromRow + move.ToRow) / 2, move.FromColumn);
            }

            WhiteTurn = !WhiteTurn;
            var resultingBoard = GetBoardValues();
            if (GetLegalMoves(resultingBoard, WhiteTurn).Count == 0)
            {
                if (IsKingInCheck(resultingBoard, WhiteTurn))
                {
                    Winner = WhiteTurn ? BlackPlayer : WhitePlayer;
                }
                else
                {
                    DrawReason = "Stalemate";
                }
            }

            return true;
        }

        public void SendTextMessage(string playerName, string newMessage)
        {
            Messages.Add($"{playerName}: {newMessage}");
        }

        private List<ChessMove> GetLegalMoves(string[,] board, bool white)
        {
            var legalMoves = new List<ChessMove>();
            for (var row = 1; row <= 8; row++)
            {
                for (var column = 1; column <= 8; column++)
                {
                    if (!TryGetFigure(board[row, column], out var figure) || IsWhiteFigure(figure) != white)
                    {
                        continue;
                    }

                    foreach (var move in GetPseudoLegalMoves(board, row, column, figure))
                    {
                        if (!LeavesKingInCheck(board, move, white))
                        {
                            legalMoves.Add(move);
                        }
                    }
                }
            }

            return legalMoves;
        }

        private List<ChessMove> GetPseudoLegalMoves(string[,] board, int row, int column, Figures figure)
        {
            var moves = new List<ChessMove>();
            var white = IsWhiteFigure(figure);

            switch (figure)
            {
                case Figures.WhiteChessPawn:
                case Figures.BlackChessPawn:
                    AddPawnMoves(board, moves, row, column, white);
                    break;
                case Figures.WhiteChessKnight:
                case Figures.BlackChessKnight:
                    AddLeaperMoves(board, moves, row, column, white, KnightOffsets);
                    break;
                case Figures.WhiteChessBishop:
                case Figures.BlackChessBishop:
                    AddSlidingMoves(board, moves, row, column, white, BishopDirections);
                    break;
                case Figures.WhiteChessRook:
                case Figures.BlackChessRook:
                    AddSlidingMoves(board, moves, row, column, white, RookDirections);
                    break;
                case Figures.WhiteChessQueen:
                case Figures.BlackChessQueen:
                    AddSlidingMoves(board, moves, row, column, white, RookDirections);
                    AddSlidingMoves(board, moves, row, column, white, BishopDirections);
                    break;
                case Figures.WhiteChessKing:
                case Figures.BlackChessKing:
                    AddLeaperMoves(board, moves, row, column, white, KingOffsets);
                    AddCastlingMoves(board, moves, row, column, white);
                    break;
            }

            return moves;
        }

        private void AddPawnMoves(string[,] board, List<ChessMove> moves, int row, int column, bool white)
        {
            var direction = white ? -1 : 1;
            var startingRow = white ? 7 : 2;
            var oneForward = row + direction;

            if (IsBoardSquare(oneForward, column) && string.IsNullOrEmpty(board[oneForward, column]))
            {
                AddMove(moves, row, column, oneForward, column, white, isPawn: true);
                var twoForward = row + direction * 2;
                if (row == startingRow && string.IsNullOrEmpty(board[twoForward, column]))
                {
                    AddMove(moves, row, column, twoForward, column, white, isPawn: true);
                }
            }

            foreach (var columnOffset in new[] { -1, 1 })
            {
                var targetColumn = column + columnOffset;
                if (!IsBoardSquare(oneForward, targetColumn))
                {
                    continue;
                }

                var targetPiece = board[oneForward, targetColumn];
                if (CanCapture(targetPiece, white))
                {
                    AddMove(moves, row, column, oneForward, targetColumn, white, isPawn: true);
                }
                else if (_enPassantTarget == (oneForward, targetColumn))
                {
                    var adjacentPiece = board[row, targetColumn];
                    if (TryGetFigure(adjacentPiece, out var adjacentFigure) &&
                        adjacentFigure == (white ? Figures.BlackChessPawn : Figures.WhiteChessPawn))
                    {
                        moves.Add(new ChessMove(row, column, oneForward, targetColumn, IsEnPassant: true));
                    }
                }
            }
        }

        private static void AddLeaperMoves(
            string[,] board,
            List<ChessMove> moves,
            int row,
            int column,
            bool white,
            IEnumerable<(int Row, int Column)> offsets)
        {
            foreach (var (rowOffset, columnOffset) in offsets)
            {
                var targetRow = row + rowOffset;
                var targetColumn = column + columnOffset;
                if (IsBoardSquare(targetRow, targetColumn) &&
                    CanMoveTo(board[targetRow, targetColumn], white))
                {
                    AddMove(moves, row, column, targetRow, targetColumn, white);
                }
            }
        }

        private static void AddSlidingMoves(
            string[,] board,
            List<ChessMove> moves,
            int row,
            int column,
            bool white,
            IEnumerable<(int Row, int Column)> directions)
        {
            foreach (var (rowOffset, columnOffset) in directions)
            {
                var targetRow = row + rowOffset;
                var targetColumn = column + columnOffset;
                while (IsBoardSquare(targetRow, targetColumn))
                {
                    var targetPiece = board[targetRow, targetColumn];
                    if (string.IsNullOrEmpty(targetPiece))
                    {
                        AddMove(moves, row, column, targetRow, targetColumn, white);
                    }
                    else
                    {
                        if (CanCapture(targetPiece, white))
                        {
                            AddMove(moves, row, column, targetRow, targetColumn, white);
                        }
                        break;
                    }

                    targetRow += rowOffset;
                    targetColumn += columnOffset;
                }
            }
        }

        private void AddCastlingMoves(string[,] board, List<ChessMove> moves, int row, int column, bool white)
        {
            var homeRow = white ? 8 : 1;
            var king = white ? Figures.WhiteChessKing : Figures.BlackChessKing;
            var rook = white ? Figures.WhiteChessRook : Figures.BlackChessRook;
            if (row != homeRow || column != 5 ||
                board[row, column] != ChessFigures.Codes[(int)king] ||
                IsSquareAttacked(board, row, column, !white))
            {
                return;
            }

            var kingSideAllowed = white ? _whiteKingSideCastle : _blackKingSideCastle;
            if (kingSideAllowed &&
                board[row, 6] == string.Empty &&
                board[row, 7] == string.Empty &&
                board[row, 8] == ChessFigures.Codes[(int)rook] &&
                !IsSquareAttacked(board, row, 6, !white) &&
                !IsSquareAttacked(board, row, 7, !white))
            {
                moves.Add(new ChessMove(row, column, row, 7, IsCastling: true));
            }

            var queenSideAllowed = white ? _whiteQueenSideCastle : _blackQueenSideCastle;
            if (queenSideAllowed &&
                board[row, 4] == string.Empty &&
                board[row, 3] == string.Empty &&
                board[row, 2] == string.Empty &&
                board[row, 1] == ChessFigures.Codes[(int)rook] &&
                !IsSquareAttacked(board, row, 4, !white) &&
                !IsSquareAttacked(board, row, 3, !white))
            {
                moves.Add(new ChessMove(row, column, row, 3, IsCastling: true));
            }
        }

        private static void AddMove(
            List<ChessMove> moves,
            int fromRow,
            int fromColumn,
            int toRow,
            int toColumn,
            bool white,
            bool isPawn = false)
        {
            var promotionRow = white ? 1 : 8;
            var isPromotion = isPawn && toRow == promotionRow;
            moves.Add(new ChessMove(fromRow, fromColumn, toRow, toColumn, IsPromotion: isPromotion));
        }

        private bool LeavesKingInCheck(string[,] board, ChessMove move, bool white)
        {
            var simulatedBoard = CloneBoard(board);
            ApplyMove(simulatedBoard, move, move.IsPromotion
                ? white ? Figures.WhiteChessQueen : Figures.BlackChessQueen
                : null);
            return IsKingInCheck(simulatedBoard, white);
        }

        private static void ApplyMove(string[,] board, ChessMove move, Figures? promotionFigure)
        {
            var movingPiece = board[move.FromRow, move.FromColumn];
            if (move.IsEnPassant)
            {
                board[move.FromRow, move.ToColumn] = string.Empty;
            }

            board[move.FromRow, move.FromColumn] = string.Empty;
            board[move.ToRow, move.ToColumn] = promotionFigure is { } promoted
                ? ChessFigures.Codes[(int)promoted]
                : movingPiece;

            if (move.IsCastling)
            {
                var kingSide = move.ToColumn > move.FromColumn;
                var rookFromColumn = kingSide ? 8 : 1;
                var rookToColumn = kingSide ? 6 : 4;
                board[move.FromRow, rookToColumn] = board[move.FromRow, rookFromColumn];
                board[move.FromRow, rookFromColumn] = string.Empty;
            }
        }

        private bool IsKingInCheck(string[,] board, bool white)
        {
            var king = ChessFigures.Codes[(int)(white ? Figures.WhiteChessKing : Figures.BlackChessKing)];
            for (var row = 1; row <= 8; row++)
            {
                for (var column = 1; column <= 8; column++)
                {
                    if (board[row, column] == king)
                    {
                        return IsSquareAttacked(board, row, column, !white);
                    }
                }
            }

            return true;
        }

        private static bool IsSquareAttacked(string[,] board, int row, int column, bool byWhite)
        {
            var pawnRow = row + (byWhite ? 1 : -1);
            var attackingPawn = ChessFigures.Codes[(int)(byWhite ? Figures.WhiteChessPawn : Figures.BlackChessPawn)];
            foreach (var pawnColumn in new[] { column - 1, column + 1 })
            {
                if (IsBoardSquare(pawnRow, pawnColumn) && board[pawnRow, pawnColumn] == attackingPawn)
                {
                    return true;
                }
            }

            foreach (var (rowOffset, columnOffset) in KnightOffsets)
            {
                var attackerRow = row + rowOffset;
                var attackerColumn = column + columnOffset;
                if (IsBoardSquare(attackerRow, attackerColumn) &&
                    TryGetFigure(board[attackerRow, attackerColumn], out var figure) &&
                    IsWhiteFigure(figure) == byWhite &&
                    figure is Figures.WhiteChessKnight or Figures.BlackChessKnight)
                {
                    return true;
                }
            }

            foreach (var (rowOffset, columnOffset) in KingOffsets)
            {
                var attackerRow = row + rowOffset;
                var attackerColumn = column + columnOffset;
                if (IsBoardSquare(attackerRow, attackerColumn) &&
                    TryGetFigure(board[attackerRow, attackerColumn], out var figure) &&
                    IsWhiteFigure(figure) == byWhite &&
                    figure is Figures.WhiteChessKing or Figures.BlackChessKing)
                {
                    return true;
                }
            }

            if (IsAttackedAlongRays(board, row, column, byWhite, RookDirections, diagonal: false) ||
                IsAttackedAlongRays(board, row, column, byWhite, BishopDirections, diagonal: true))
            {
                return true;
            }

            return false;
        }

        private static bool IsAttackedAlongRays(
            string[,] board,
            int row,
            int column,
            bool byWhite,
            IEnumerable<(int Row, int Column)> directions,
            bool diagonal)
        {
            foreach (var (rowOffset, columnOffset) in directions)
            {
                var attackerRow = row + rowOffset;
                var attackerColumn = column + columnOffset;
                while (IsBoardSquare(attackerRow, attackerColumn))
                {
                    if (!string.IsNullOrEmpty(board[attackerRow, attackerColumn]))
                    {
                        if (TryGetFigure(board[attackerRow, attackerColumn], out var figure) &&
                            IsWhiteFigure(figure) == byWhite)
                        {
                            if (diagonal
                                ? figure is Figures.WhiteChessBishop or Figures.BlackChessBishop or
                                    Figures.WhiteChessQueen or Figures.BlackChessQueen
                                : figure is Figures.WhiteChessRook or Figures.BlackChessRook or
                                    Figures.WhiteChessQueen or Figures.BlackChessQueen)
                            {
                                return true;
                            }
                        }

                        break;
                    }

                    attackerRow += rowOffset;
                    attackerColumn += columnOffset;
                }
            }

            return false;
        }

        private void UpdateCastlingRights(
            Figures movingFigure,
            int fromRow,
            int fromColumn,
            Figures? capturedFigure,
            int captureRow,
            int captureColumn)
        {
            if (movingFigure is Figures.WhiteChessKing)
            {
                _whiteKingSideCastle = false;
                _whiteQueenSideCastle = false;
            }
            else if (movingFigure is Figures.BlackChessKing)
            {
                _blackKingSideCastle = false;
                _blackQueenSideCastle = false;
            }
            else if (movingFigure is Figures.WhiteChessRook or Figures.BlackChessRook)
            {
                RevokeRookCastling(IsWhiteFigure(movingFigure), fromRow, fromColumn);
            }

            if (capturedFigure is Figures.WhiteChessRook or Figures.BlackChessRook)
            {
                RevokeRookCastling(IsWhiteFigure(capturedFigure.Value), captureRow, captureColumn);
            }
        }

        private void RevokeRookCastling(bool white, int row, int column)
        {
            var homeRow = white ? 8 : 1;
            if (row != homeRow)
            {
                return;
            }

            if (column == 1)
            {
                if (white) _whiteQueenSideCastle = false;
                else _blackQueenSideCastle = false;
            }
            else if (column == 8)
            {
                if (white) _whiteKingSideCastle = false;
                else _blackKingSideCastle = false;
            }
        }

        private static bool IsValidPromotion(Figures figure, bool white)
        {
            return white
                ? figure is Figures.WhiteChessQueen or Figures.WhiteChessRook or
                    Figures.WhiteChessBishop or Figures.WhiteChessKnight
                : figure is Figures.BlackChessQueen or Figures.BlackChessRook or
                    Figures.BlackChessBishop or Figures.BlackChessKnight;
        }

        private static bool CanMoveTo(string targetPiece, bool white)
        {
            return string.IsNullOrEmpty(targetPiece) || CanCapture(targetPiece, white);
        }

        private static bool CanCapture(string targetPiece, bool white)
        {
            if (!TryGetFigure(targetPiece, out var targetFigure) || IsWhiteFigure(targetFigure) == white)
            {
                return false;
            }

            return targetFigure is not (Figures.WhiteChessKing or Figures.BlackChessKing);
        }

        private static bool TryGetFigure(string symbol, out Figures figure)
        {
            if (!string.IsNullOrEmpty(symbol) && FiguresBySymbol.TryGetValue(symbol, out figure))
            {
                return true;
            }

            figure = default;
            return false;
        }

        private static bool IsWhiteFigure(Figures figure)
        {
            return (int)figure < 6;
        }

        private static bool IsBoardSquare(int row, int column)
        {
            return row is >= 1 and <= 8 && column is >= 1 and <= 8;
        }

        private string[,] GetBoardValues()
        {
            var board = new string[10, 10];
            for (var row = 0; row < 10; row++)
            {
                for (var column = 0; column < 10; column++)
                {
                    board[row, column] = Field.GameField[row][column].Value ?? string.Empty;
                }
            }

            return board;
        }

        private void CopyBoardToField(string[,] board)
        {
            for (var row = 1; row <= 8; row++)
            {
                for (var column = 1; column <= 8; column++)
                {
                    Field.GameField[row][column].Value = board[row, column];
                }
            }
        }

        private static string[,] CloneBoard(string[,] board)
        {
            return (string[,])board.Clone();
        }
    }
}
