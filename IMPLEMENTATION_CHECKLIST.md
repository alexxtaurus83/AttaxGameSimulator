# Implementation Checklist: .NET 9 -> .NET 11.0 Migration & C# 14/15 Simplifications (AttaxSimulator)

Plan: `F:\Unity_projects\AttaxUnity\.kilo\plans\1797257619268-dotnet10-migration-plan.md`

- [x] 1. Context
  - [x] 1.1 Memory recall (`attax-simulator`, `attax-engine`)
  - [x] 1.2 Docs consulted (`AGENTS.md`, `docs/TESTING.md`, `docs/productStructure.md`, `baseAgents.md`, `basePLANNING.md`, `baseTesting.md`, `stacks/dotnet.md`)
  - [x] 1.3 Impact analysis: confirmed `Attax.Data`, `Attax.Model`, `Attax.Play` have zero external `netstandard2.1` consumers (`AttaxUnity` and `UserSimulator` only consume `AttaxShared`); `CentralPackageManagementTests` enforces zero unused/inline versions.
- [x] 2. Phase 1: Retarget all 6 `.csproj` files & update scripts/docs
  - [x] 2.1 Modify `Attax.Console/Attax.Console.csproj`: `net9.0` -> `net11.0`
  - [x] 2.2 Modify `Attax.Data/Attax.Data.csproj`: `netstandard2.1` -> `net11.0`
  - [x] 2.3 Modify `Attax.Eval.OnnxRuntime/Attax.Eval.OnnxRuntime.csproj`: `net9.0` -> `net11.0`
  - [x] 2.4 Modify `Attax.Model/Attax.Model.csproj`: `netstandard2.1` -> `net11.0`
  - [x] 2.5 Modify `Attax.Play/Attax.Play.csproj`: `netstandard2.1` -> `net11.0`
  - [x] 2.6 Modify `Attax.Core.Tests/Attax.Core.Tests.csproj`: `net9.0` -> `net11.0`
  - [x] 2.7 Modify `evaluate-model.cmd` and `overnight-pipeline.cmd`: `bin\Release\net9.0\publish\` -> `bin\Release\net11.0\publish\`
  - [x] 2.8 Modify `Readme.md`: update `net9.0` target mention -> `net11.0`
  - [x] 2.9 (User-approved fix for pre-existing `AttaxShared` `4d39285` 3-level Unblock drift) Update `Attax.Core.Tests/AttaxAgentsTests.cs` (`unblock = { 50, 65, 80 }`) & `RulesGameRunnerTests.cs` (`17 -> 18` ability levels)
- [x] 3. Phase 1 Verification
  - [x] 3.1 `dotnet build F:\github\repo\AttaxSimulator\Attax.sln -c Release` via `small-model` -> exit 0, 0 errors, 1 pre-existing warning (`CS8632` at `RulesGameRunnerTests.cs:88`)
  - [x] 3.2 `dotnet test F:\github\repo\AttaxSimulator\Attax.sln -c Release --no-build` via `small-model` -> exit 0, 144/144 passed (36s)
  - [x] 3.3 `dotnet publish Attax.Console\Attax.Console.csproj -c Release` via `small-model` -> exit 0, published to `Attax.Console\bin\Release\net11.0\publish\`
- [x] 4. Phase 2: .NET 11 / C# 14/15 Simplifications
  - [x] 4.1 Convert dedicated lock objects (`Attax.Data/LogV3.cs`, `Attax.Console/Program.Arena.cs`, `Attax.Console/Program.SelfPlay.cs`) to `System.Threading.Lock`
  - [x] 4.2 Audited for C# 15 `[with(...)]`, labeled `break`/`continue`, `field`/`?.=` cleanups (`Process.RunAndCaptureTextAsync` not present in .NET 11.0.0 GA)
  - [x] 4.3 Re-ran `dotnet build` + `dotnet test` (144/144 passed) + `dotnet publish` via `small-model`
- [x] 5. Close-out
  - [x] 5.1 Code graph refreshed (`attax_simulator`: 59 files, 446 functions, 96 classes)
  - [x] 5.2 Zengram memory updated (`attax-simulator`: `attax-simulator-dotnet11-migration`)
  - [x] 5.3 Final review done
