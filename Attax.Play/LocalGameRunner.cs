#nullable enable
using System;
using Attax.Core;
using Attax.Core.Utils;
using Attax.Play;
using static Attax.Core.AtaxxAIEngine;

namespace Attax.Agents {
    public struct GameEnd {
        public bool Terminal;
        public int Plies;
        public int ResultRedPov;   // +1 red, -1 blue, 0 draw
        public BitboardState Board;
    }

    public static class LocalGameRunner {
        /// <summary>
        /// The single game loop used by self-play, arena, and local simulations. Sides strictly alternate (there are no passes): a side that
        /// cannot move makes the position terminal and winner is decided strictly by chip count via AtaxxAIEngine.GetTerminalResult. Reaching maxPlies
        /// without a terminal position is a ply-cap end whose result falls back to piece counts.
        /// </summary>
        public static GameEnd RunGame(AtaxxAIEngine referee, BitboardState board, int startPly, int maxPlies,
                                      Func<int, PlayerColor, BitboardState, MoveDecision> chooser,
                                      Action<int, PlayerColor, BitboardState, MoveDecision>? onMove = null) {
            int ply = startPly;
            while (true) {
                if (referee.IsGameOver(board)) break;
                if (ply >= maxPlies) break;
                var side = ply % 2 == 0 ? PlayerColor.Red : PlayerColor.Blue;
                var d = chooser(ply, side, board);
                if (!d.HasMove) throw new InvalidOperationException($"No move returned at ply {ply} although the game is not over.");
                if (!ActionCodec.IsLegal(d.Action, board, side))
                    throw new InvalidOperationException($"Illegal move (action {d.Action}) chosen at ply {ply} for {side}.");
                onMove?.Invoke(ply, side, board, d);
                referee.MakeMove(board, d.Move, side);
                ply++;
            }

            var end = new GameEnd { Plies = ply, Board = board };
            var terminal = referee.GetTerminalResult(board);
            if (terminal != TerminalResult.NotOver) {
                end.Terminal = true;
                end.ResultRedPov = terminal == TerminalResult.RedWins ? 1 : terminal == TerminalResult.BlueWins ? -1 : 0;
            } else {
                var (red, blue) = GetRedAndBlueCounts(board, PlayerColor.Red);
                end.ResultRedPov = red > blue ? 1 : blue > red ? -1 : 0;
            }
            return end;
        }

        // Rules only; search is never called.
        public static AtaxxAIEngine NewReferee() => new AtaxxAIEngine(EngineParamsFile.LoadBase(),
            AiTierResolver.Resolve(AiTierFile.LoadBase()).ToEngineConfig());

        public static MoveDecision RandomDecision(AtaxxAIEngine referee, BitboardState board, PlayerColor side, Random rng)
            => RandomPlayer.ChooseRandom(board, side, rng);
    }
}
