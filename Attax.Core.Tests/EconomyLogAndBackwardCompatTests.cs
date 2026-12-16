using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Attax.Console;
using Attax.Console.Economy;
using Attax.Core.Utils;
using Attax.Data;
using Attax.Play;
using Attax.Server.Contracts.Common;
using CommandLine;
using Xunit;

namespace Attax.Core.Tests {
    /// <summary>Economy simulation and v4 (ATLG) training log generation remain separate.</summary>
    public class EconomyLogAndBackwardCompatTests {
        [Theory]
        [InlineData("abilities", true)]
        [InlineData("swap-colors", false)]
        public void EconomyBooleanOptions_RequireExplicitValuesAndKeepDefaults(string option, bool defaultValue) {
            using var parser = new Parser(settings => settings.HelpWriter = null);
            var args = new[] { "economy-sim", "--out", "unused" };
            bool Read(params string[] extra) {
                var parsed = Assert.IsType<Parsed<EconomySimOptions>>(parser.ParseArguments<EconomySimOptions>(args.Concat(extra))).Value;
                return Program.ReadEconomyBoolean(option, option == "abilities" ? parsed.Abilities : parsed.SwapColors, defaultValue);
            }

            Assert.Equal(defaultValue, Read());
            Assert.False(Read("--" + option, "FaLsE"));
            Assert.True(Read("--" + option, "TrUe"));
            var invalid = RunConsole(args.Concat(new[] { "--" + option, "maybe" }).ToArray());
            Assert.NotEqual(0, invalid.exit);
            Assert.Contains("--" + option + " expects true or false", invalid.output);
            var missing = RunConsole(args.Concat(new[] { "--" + option }).ToArray());
            Assert.NotEqual(0, missing.exit);
            Assert.Contains("--" + option + " expects true or false", missing.output);
        }

        [Theory]
        [InlineData("economy")]
        [InlineData("economy-analyze")]
        public void RemovedEconomyVerbs_AreRejected(string verb) {
            var result = RunConsole(verb, "--apply");
            Assert.NotEqual(0, result.exit);
            Assert.Contains($"Verb '{verb}' is not recognized", result.output);
        }

        private static (int exit, string output) RunConsole(params string[] args) {
            string dll = Path.Combine(AppContext.BaseDirectory, "Attax.Console.dll");
            Assert.True(File.Exists(dll), "Attax.Console.dll must be next to the test assembly");
            var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add(dll);
            foreach (string a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, stdout + stderr);
        }

        [Fact]
        public void SelfPlay_StillWritesAValidV4Log() {
            string dir = Path.Combine(Path.GetTempPath(), "attax-compat-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string log = Path.Combine(dir, "g.bin");
                var play = RunConsole("selfplay", "--games", "2", "--seed", "3", "--out", log, "--red", "classic:depth=1", "--samples", "4", "--parallel", "1");
                Assert.True(play.exit == 0, play.output);
                var validate = RunConsole("validate-log", "--path", log);
                Assert.True(validate.exit == 0, validate.output);
                Assert.Contains("Log is valid: 2 games", validate.output);

                int games = new LogV3Reader().ReadGames(log).Count();
                Assert.Equal(2, games);
            } finally {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void EconomySim_Verb_WritesAJsonlLogNotAnAtlgLog() {
            string dir = Path.Combine(Path.GetTempPath(), "attax-compat-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try {
                string log = Path.Combine(dir, "e.jsonl");
                var r = RunConsole("economy-sim", "--boards", "default", "--games", "1", "--red", "classic:depth=1,qdepth=0", "--abilities", "true", "--opening-plies", "4", "--parallel", "1", "--out", log);
                Assert.True(r.exit == 0, r.output);
                Assert.Contains("SUMMARY games=1", r.output);
                Assert.False(File.Exists(log + ".tmp"));
                string first = File.ReadLines(log).First();
                Assert.StartsWith("{", first);
                Assert.Single(Directory.GetFileSystemEntries(dir));
                var record = Assert.Single(EconomyLog.Read(log));
                Assert.Equal(4, record.OpeningPliesPlayed);
                Assert.Equal(record.RedTurnStarts, record.RedIncome.TurnStartCredits!.Count);
                Assert.DoesNotContain(record.Casts, c => c.Ply < 4);
                Assert.NotEqual(0, RunConsole("validate-log", "--path", log).exit);
            } finally {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void AbilityTrace_RejectsReplayArtifactPath() {
            string dir = Path.Combine(Path.GetTempPath(), "attax-ability-trace-conflict-" + Guid.NewGuid().ToString("N"));
            var result = RunConsole(["economy-sim", "--out", dir + ".jsonl", "--replay-dir", dir,
                "--trace-out", Path.Combine(dir, "games.jsonl")]);
            Assert.NotEqual(0, result.exit);
            Assert.Contains("conflicts with --replay-dir", result.output);
            Assert.False(Directory.Exists(dir));
        }

        [Fact]
        public void AbilityTrace_SamplesWholeGames_WithoutChangingDecisions_AndPositionsRestore() {
            string dir = Path.Combine(Path.GetTempPath(), "attax-ability-trace-" + Guid.NewGuid().ToString("N"));
            try {
                string tracePath = Path.Combine(dir, "trace.jsonl");
                string normalPath = Path.Combine(dir, "normal.jsonl");
                string tracedPath = Path.Combine(dir, "traced.jsonl");
                string[] args = ["economy-sim", "--boards", "default", "--games", "3", "--seed", "416",
                    "--red", "classic:depth=1,qdepth=0", "--parallel", "2"];
                var normal = RunConsole([.. args, "--out", normalPath]);
                Assert.True(normal.exit == 0, normal.output);
                var traced = RunConsole([.. args, "--out", tracedPath, "--trace-out", tracePath, "--trace-sample", "2"]);
                Assert.True(traced.exit == 0, traced.output);
                var records = EconomyLog.Read(tracedPath);
                Assert.Equal(EconomySim.DeterministicHash(EconomyLog.Read(normalPath)), EconomySim.DeterministicHash(records));

                var rules = EconomyContext.Load(null, null).Rules;
                var json = new JsonSerializerOptions(EconomyLog.Json) { IncludeFields = true, Converters = { new JsonStringEnumConverter() } };
                var games = new System.Collections.Generic.HashSet<int>();
                int currentGame = -1, casts = 0;
                foreach (var line in File.ReadLines(tracePath)) {
                    using var doc = JsonDocument.Parse(line);
                    var row = doc.RootElement;
                    int game = row.GetProperty("game").GetInt32();
                    if (game != currentGame) Assert.True(games.Add(game), "Trace rows interleaved games.");
                    currentGame = game;
                    Assert.Equal(1, row.GetProperty("schemaVersion").GetInt32());
                    Assert.Equal(records[game].RulesHash, row.GetProperty("rulesHash").GetString());
                    Assert.Equal(records[game].AiConfigHash, row.GetProperty("aiConfigHash").GetString());
                    var d = row.GetProperty("decision");
                    ulong Mask(string key) => d.GetProperty(key).GetUInt64();
                    int Number(string key) => d.GetProperty(key).GetInt32();
                    var side = d.GetProperty("side").Deserialize<PlayerColor>(json);
                    var state = GameState.Restore(Mask("redMask"), Mask("blueMask"), Mask("blockedMask"), Mask("redFootprints"), Mask("blueFootprints"),
                        side, Number("redCredits"), Number("blueCredits"), Number("turnNumber"), Number("actionCount"), Number("movesRemaining"),
                        Number("abilityActionsUsed"), rules, Mask("voidMask"), Mask("frozenSources"), Mask("forbiddenLandings"));
                    Assert.Equal(Number("emptyPlayable"), BitboardOps.PopCount(state.Board.EmptySquares()));
                    Assert.Equal(Number("credits"), state.GetCredits(side));
                    if (d.TryGetProperty("chosenAction", out var action)) {
                        Assert.Equal(ActionError.None, AttaxGame.TryApply(state, side, action.Deserialize<GameAction>(json), out _));
                        Assert.Contains(records[game].Casts, c => c.Ply == Number("actionCount"));
                        casts++;
                    }
                }
                Assert.Equal(new[] { 0, 2 }, games.OrderBy(i => i));
                Assert.Equal(records[0].Casts.Count + records[2].Casts.Count, casts);
                Assert.Equal(3, Directory.GetFiles(dir).Length);
            } finally {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void ReplayExport_ReappliesEveryMoveAndKeepsCappedTraceWithoutSelection() {
            string dir = Path.Combine(Path.GetTempPath(), "attax-replay-" + Guid.NewGuid().ToString("N"));
            try {
                string summary = Path.Combine(dir, "summary.jsonl");
                string replayDir = Path.Combine(dir, "finished");
                (int exit, string output) Run(params string[] extra) => RunConsole(new[] {
                    "economy-sim", "--boards", "default", "--games", "1", "--red", "classic:depth=1,qdepth=0",
                    "--opening-plies", "2", "--parallel", "1", "--out", summary
                }.Concat(extra).ToArray());

                var invalid = Run("--replay-dir", replayDir);
                Assert.NotEqual(0, invalid.exit);
                Assert.Contains("requires --abilities false", invalid.output);
                Assert.False(Directory.Exists(dir));
                var conflict = Run("--abilities", "false", "--replay-dir", summary);
                Assert.NotEqual(0, conflict.exit);
                Assert.Contains("conflicts", conflict.output);

                var completed = Run("--abilities", "false", "--replay-dir", replayDir);
                Assert.True(completed.exit == 0, completed.output);
                string selected = File.ReadAllText(Path.Combine(replayDir, "longest-game.json"));
                Assert.Equal(selected, File.ReadAllText(Path.Combine(replayDir, "games.jsonl")));
                var trace = JsonSerializer.Deserialize<EconomyReplay.Trace>(selected, EconomyLog.Json)!;
                Assert.Equal(1, trace.SchemaVersion);
                Assert.True(trace.Terminal);
                Assert.False(trace.Abilities);
                var rules = EconomyContext.Load(null, null).Rules;
                var state = GameState.CreateInitial(StartBoard.CreateFromShape(trace.BoardShapeId, trace.Seed), PlayerColor.Red, rules);
                Assert.Equal(HexFormat.ToHex(rules.Fingerprint()), trace.RulesFingerprint);
                Assert.Equal(HexFormat.ToHex(0), trace.Initial.BlockedSquaresMask);
                Assert.Equal(HexFormat.ToHex(state.Board.VoidSquares), trace.Initial.VoidSquaresMask);
                Assert.Equal(HexFormat.ToHex(state.ComputeFingerprint()), trace.Initial.StateFingerprint);
                Assert.Equal(0, trace.Initial.ActionCount);
                Assert.Equal("Red", trace.Initial.SideToMove);
                Assert.Contains(trace.Moves, row => Math.Max(Math.Abs(row.From[0] - row.To[0]), Math.Abs(row.From[1] - row.To[1])) == 1);
                foreach (var row in trace.Moves) {
                    Assert.Equal("Move", row.Kind);
                    Assert.Equal(row.Side, state.SideToMove.ToString());
                    var action = GameAction.MoveAction(new Move(row.From[0], row.From[1], row.To[0], row.To[1]));
                    Assert.Equal(TerminalResult.NotOver, state.Result);
                    Assert.Equal(ActionError.None, AttaxGame.TryApply(state, state.SideToMove, action, out _));
                    Assert.Equal(row.Expect.ActionCount, state.ActionCount);
                    Assert.Equal(row.Expect.SideToMove, state.SideToMove.ToString());
                    Assert.Equal(row.Expect.StateFingerprint, HexFormat.ToHex(state.ComputeFingerprint()));
                }
                string[] results = ["NotOver", "RedWon", "BlueWon", "Draw"];
                Assert.NotEqual(TerminalResult.NotOver, state.Result);
                Assert.Equal(results[(int)state.Result], trace.Moves.Last().Expect.EngineResult);
                Assert.Equal(trace.Moves.Count, Assert.Single(EconomyLog.Read(summary)).Plies);
                var existing = Run("--abilities", "false", "--replay-dir", replayDir);
                Assert.NotEqual(0, existing.exit);
                Assert.Equal(selected, File.ReadAllText(Path.Combine(replayDir, "longest-game.json")));
                Assert.Equal(2, Directory.GetFileSystemEntries(replayDir).Length);

                string cappedDir = Path.Combine(dir, "capped");
                var capped = Run("--abilities", "false", "--replay-dir", cappedDir, "--maxPlies", "1");
                Assert.True(capped.exit == 0, capped.output);
                Assert.Contains("naturally completed=0, capped=1", capped.output);
                Assert.False(File.Exists(Path.Combine(cappedDir, "longest-game.json")));
                var cappedTrace = JsonSerializer.Deserialize<EconomyReplay.Trace>(File.ReadAllText(Path.Combine(cappedDir, "games.jsonl")), EconomyLog.Json)!;
                Assert.False(cappedTrace.Terminal);
                Assert.Equal("NotOver", Assert.Single(cappedTrace.Moves).Expect.EngineResult);
            } finally {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void LongestReplay_UsesFiniteNaturalWallTimeAndBreaksTiesByGameIndex() {
            var trace = new EconomyReplay.Trace(0, 1, "default", "classic", "classic", 40, true, "", null!, []);
            var expected = trace with { GameIndex = 1, DurationMs = 50 };
            Assert.Same(expected, EconomyReplay.SelectLongest([
                trace with { GameIndex = 3, DurationMs = 50 }, trace,
                trace with { DurationMs = 100, Terminal = false }, trace with { DurationMs = double.PositiveInfinity }, expected
            ]));
            Assert.Null(EconomyReplay.SelectLongest([trace with { Terminal = false }]));
        }
    }
}
