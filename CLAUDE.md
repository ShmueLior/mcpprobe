# CLAUDE.md

Guidance for work in this repository. Keep changes small, follow existing patterns, and match the style of nearby code.

McpProbe is a .NET test kit and CLI for MCP servers: an in-memory host, assertions, tool-surface snapshots with breaking-change detection, and lint rules (`MCPP0xx`). Library: `src/McpProbe`. CLI: `src/McpProbe.Cli` (`ToolCommandName` is `mcpprobe`; keep the default assembly name, do not rename it to `mcpprobe`). Tests: `tests/McpProbe.Tests`. Samples: `samples/WeatherServer`.

## Build and test

You need the .NET 11 SDK (see `global.json`), plus the .NET 8 and .NET 10 runtimes for the net8.0 and net10.0 tests.

```bash
dotnet build -c Release
dotnet test --solution McpProbe.slnx -c Release
dotnet pack -c Release -o artifacts
```

`dotnet test --solution McpProbe.slnx -c Release` runs `tests/McpProbe.Tests` on net8.0, net10.0 and net11.0, plus the sample tests. Warnings are errors (`TreatWarningsAsErrors`, `AnalysisLevel` latest-recommended, `EnforceCodeStyleInBuild`). Public members in packable projects need XML docs; tests and samples suppress CS1591.

To run one TFM:

```bash
dotnet test tests/McpProbe.Tests/McpProbe.Tests.csproj -c Release -f net8.0
dotnet test tests/McpProbe.Tests/McpProbe.Tests.csproj -c Release -f net10.0
dotnet test tests/McpProbe.Tests/McpProbe.Tests.csproj -c Release -f net11.0
```

CI also runs `bash action/check-version.sh` and a CLI smoke test against the sample server, on Ubuntu, Windows, and macOS.

## Code

- File-scoped namespaces, private fields `_camelCase`, usings outside the namespace. See `.editorconfig`.
- Package versions live in `Directory.Packages.props`.
- The core library is framework-agnostic: failures throw `McpProbeAssertionException`. Do not reference a test framework from `src/`.
- Failure messages should say what was expected, what was found, and how to fix it.
- New or changed public API must be added to `src/McpProbe/PublicAPI.Unshipped.txt`. The build lists what is missing. Leave `PublicAPI.Shipped.txt` alone unless the change is an intentional ship of the API.
- Async test calls should pass `TestContext.Current.CancellationToken`.

## Lint rules (`MCPP0xx`)

Built-in rules are declared in `LintRules` (`src/McpProbe/Linting/LintRule.cs`), currently MCPP001 through MCPP028. MCPP008 is reserved for [issue #8](https://github.com/ShmueLior/mcpprobe/issues/8). To add a rule: declare it there, implement it in the matching linter (`ToolLinter`, `PromptLinter`, `ResourceLinter`, `IconLinter`, or `SchemaPortabilityLinter`), and add tests named `MCPP0xx_...` that fail without the change. If the rule also applies to prompts or resources, follow the existing `kind` and fingerprint patterns so previously published tool fingerprints stay the same.

## Tests

- Put tests in `tests/McpProbe.Tests`, using helpers in `TestSupport/`.
- A new or changed test must fail without the fix. If the test also introduces new public options, revert only the logic under test and keep the options and PublicAPI entries so the test still compiles.
- Changes to breaking-change rules need a test in `ToolSurfaceComparerTests` for each direction (input and output).
- Cover edge cases in the blast radius: both target frameworks, empty/null/whitespace inputs, nested schema paths, and Windows vs Unix behavior when files or stdio are involved.
- If you change the sample server's tools, update `samples/WeatherServer.Tests/mcp-tools.json` by running its tests with `MCPPROBE_UPDATE_SNAPSHOTS=1`.
- If you change JSON or SARIF report shapes, update `tests/McpProbe.Tests/Goldens` with `MCPPROBE_UPDATE_GOLDENS=1`, and confirm fingerprints that should stay stable actually stay stable.

## Docs and versioning

- Add a bullet under `CHANGELOG.md` **Unreleased**, using Keep a Changelog sections (`Added`, `Changed`, `Fixed`).
- README claims must match default behavior.
- Public text (README, CHANGELOG, commit and pull request text, `action.yml` strings, user-facing CLI text) is short, plain English. Do not use em dashes.
- Commit messages are short, imperative, and plain English. Example: `Shorten the GitHub Action description for Marketplace`.
- When you bump the package version, also update the default `version` input in `action.yml` and the pinned tags in the README CI examples. `action/check-version.sh` checks the Action default against the project version.
- The top-level `action.yml` `description` must be under 125 characters (GitHub Marketplace). Measure the YAML-resolved scalar, not the source line lengths. Input and output descriptions are not under this limit. Marketplace validates `action.yml` at the release tag, not at a later commit on `main`. Do not rewrite a published tag; ship a new tag instead.

## Self-check before Review

- `dotnet test --solution McpProbe.slnx -c Release` is green on net8.0, net10.0 and net11.0, with 0 analyzer warnings.
- `PublicAPI.Unshipped.txt` is updated if public API changed.
- `CHANGELOG.md` has an Unreleased bullet.
- New tests fail without the fix and cover edge cases.
- The diff is small and follows existing patterns.
- Sample snapshots or report goldens are updated if needed.
- If `action.yml` changed: the top-level description is under 125 characters, and the default `version` still matches the project if you bumped it.
- Public text has no em dashes. Commit and pull request text are plain English.
