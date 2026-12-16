using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Attax.Core.Abilities;

namespace Attax.Console.Economy {
    internal sealed class TraceLog : IDisposable {
        private const int SchemaVersion = 1;
        private static readonly JsonSerializerOptions Json = new(EconomyLog.Json) {
            IncludeFields = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly string path, temporaryPath;
        private readonly StreamWriter writer;
        private readonly object flushLock = new();
        private bool completed;

        public TraceLog(string path) {
            this.path = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
            temporaryPath = Path.Combine(Path.GetDirectoryName(this.path)!, $".attax-trace-{Guid.NewGuid():N}.tmp");
            writer = new StreamWriter(temporaryPath, false, new UTF8Encoding(false));
        }

        public static void ValidatePaths(string path, params string?[] otherPaths) {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("--trace-out expects a file path.");
            string fullPath = Path.GetFullPath(path);
            if (otherPaths.Any(other => other != null && string.Equals(fullPath, Path.GetFullPath(other), StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("--trace-out must be separate from --out and config inputs.");
        }

        public void Flush(GameBuffer game) {
            lock (flushLock) writer.Write(game.Text);
        }

        public void Complete() {
            writer.Dispose();
            File.Move(temporaryPath, path, overwrite: true);
            completed = true;
        }

        public void Dispose() {
            if (completed) return;
            writer.Dispose();
            File.Delete(temporaryPath);
        }

        internal sealed class GameBuffer(int game, int seed, int gameSeed, string boardId, string rulesHash, string aiConfigHash) : IAbilityTraceSink {
            private readonly StringBuilder text = new();
            public StringBuilder Text => text;

            public void OnDecision(AbilityDecisionTrace decision) => text.AppendLine(JsonSerializer.Serialize(new {
                SchemaVersion, Game = game, Seed = seed, GameSeed = gameSeed, BoardId = boardId, RulesHash = rulesHash, AiConfigHash = aiConfigHash, Decision = decision
            }, Json));
        }
    }
}
