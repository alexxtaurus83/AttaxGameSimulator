using System.Text.Json;
using Attax.Agents;
using Attax.Core.Utils;
using Attax.Server.Contracts.Common;
using Attax.Server.Contracts.Gameplay;

namespace Attax.Console.Economy {
    internal sealed class EconomyReplay {
        private const string GamesFile = "games.jsonl";
        private const string LongestFile = "longest-game.json";

        internal sealed record Trace(int GameIndex, int Seed, string BoardShapeId, string Red, string Blue,
            double DurationMs, bool Terminal, string RulesFingerprint, InitialState Initial, IReadOnlyList<MoveRow> Moves) {
            public int SchemaVersion => 1;
            public bool Abilities => false;
        }

        internal sealed record InitialState(int ActionCount, string SideToMove, string BlockedSquaresMask,
            string VoidSquaresMask, string StateFingerprint);
        internal sealed record MoveRow(string Side, int[] From, int[] To, ExpectedState Expect) {
            public string Kind => nameof(ActionKind.Move);
        }
        internal sealed record ExpectedState(int ActionCount, string SideToMove, string StateFingerprint, string EngineResult);

        private InitialState initial = null!;
        private readonly List<MoveRow> moves = new();

        public void OnStarted(GameState state) => initial = new InitialState(state.ActionCount, state.SideToMove.ToString(),
            HexFormat.ToHex(state.Board.BlockedSquares), HexFormat.ToHex(state.Board.VoidSquares), HexFormat.ToHex(state.ComputeFingerprint()));

        public void OnActionApplied(PlayerColor side, GameAction action, GameState state) {
            if (action.Kind != ActionKind.Move || action.Level != 0) throw new InvalidOperationException("Replay capture requires standard moves.");
            var move = action.Move;
            var engineResult = state.Result switch {
                TerminalResult.NotOver => EngineTerminalResultDto.NotOver,
                TerminalResult.RedWins => EngineTerminalResultDto.RedWon,
                TerminalResult.BlueWins => EngineTerminalResultDto.BlueWon,
                TerminalResult.Draw => EngineTerminalResultDto.Draw,
                _ => throw new InvalidOperationException($"Unknown engine result {state.Result}.")
            };
            moves.Add(new MoveRow(side.ToString(), [move.FromX, move.FromY], [move.ToX, move.ToY],
                new ExpectedState(state.ActionCount, state.SideToMove.ToString(), HexFormat.ToHex(state.ComputeFingerprint()), engineResult.ToString())));
        }

        public Trace Complete(int index, int seed, string board, string red, string blue, GameRulesConfig rules, RulesGameResult result) =>
            new Trace(index, seed, board, red, blue, result.WallMs, result.Terminal, HexFormat.ToHex(rules.Fingerprint()), initial, moves);

        internal static Trace? SelectLongest(IEnumerable<Trace> traces) => traces
            .Where(t => t.Terminal && double.IsFinite(t.DurationMs))
            .OrderByDescending(t => t.DurationMs).ThenBy(t => t.GameIndex).FirstOrDefault();

        internal static void ValidatePaths(string directory, string? summaryPath = null) {
            string dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            string games = Path.Combine(dir, GamesFile);
            string longest = Path.Combine(dir, LongestFile);
            if (File.Exists(dir) || Path.Exists(games) || Path.Exists(longest))
                throw new IOException("--replay-dir must not already contain replay artifacts or be a file.");
            if (summaryPath == null) return;

            string summary = Path.TrimEndingDirectorySeparator(Path.GetFullPath(summaryPath));
            if (Conflicts(summary) || Conflicts(summary + ".tmp"))
                throw new ArgumentException("--out conflicts with --replay-dir or a replay artifact.");

            bool Conflicts(string path) => IsAtOrUnder(dir, path) || IsAtOrUnder(path, games) || IsAtOrUnder(path, longest);
            static bool IsAtOrUnder(string path, string parent) {
                var comparer = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                return path.Equals(parent, comparer) || path.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar, comparer);
            }
        }

        internal static void Write(string directory, IReadOnlyList<Trace> traces) {
            Directory.CreateDirectory(directory);
            WriteNew(Path.Combine(directory, GamesFile), traces);
            var longest = SelectLongest(traces);
            if (longest != null) WriteNew(Path.Combine(directory, LongestFile), [longest]);

            static void WriteNew(string path, IEnumerable<Trace> rows) {
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write);
                try {
                    using (stream)
                    using (var writer = new StreamWriter(stream)) {
                        foreach (var trace in rows) {
                            writer.Write(JsonSerializer.Serialize(trace, EconomyLog.Json));
                            writer.Write('\n');
                        }
                    }
                    File.Move(temp, path);
                } finally {
                    File.Delete(temp);
                }
            }
        }
    }
}
