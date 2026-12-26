# Changelog

All notable changes to this project are documented here. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project uses [Semantic Versioning](https://semver.org/).

## [1.2.0] - 2026-12-26

### Added

- .NET 11 support. The library, the CLI, the tests and the samples now also target net11.0, next to net8.0 and net10.0. The build uses the .NET 11 SDK, and CI runs the net11.0 build and tests. ModelContextProtocol stays at 2.4.0.

## [1.1.0] - 2026-12-12

### Added

- `mcpprobe conform --http <url>`: a thin wrapper around the official MCP protocol conformance suite (`@modelcontextprotocol/conformance@0.1.16`, pinned). Maps the runner's result onto exit 0/1/2 and merges every scenario's result into one `checks.json` artifact in `--output <dir>`. Missing Node/`npx` is exit 2 and names the pin. A run that exits 0 but produces no `checks.json` is also exit 2, not a silent pass. `--stdio` is a usage error (the official suite is HTTP-only).
- A GitLab CI template (`templates/gitlab-ci/mcpprobe.gitlab-ci.yml`) that installs `McpProbe.Cli` and runs `diff` and `lint`, matching the GitHub Action and the Azure Pipelines template. Include it and extend `.mcpprobe-check` from your own job.
- Tool snapshots can also record and compare prompts and resource templates declared by the server (names, descriptions, prompt arguments, and template URIs). `formatVersion` stays 1: the sections are omitted when not captured, so existing tool-only snapshot files keep loading and comparing tools unchanged. Once a baseline has captured prompts or resource templates, a server that later drops the capability is reported as removing all of them, not silently skipped. A removed prompt, resource template or resource, a removed or newly-required prompt argument, or a removed or changed `mimeType`, is breaking; everything else (added prompts, added optional arguments, an added `mimeType`, title/description changes) is non-breaking. Listed resources (`resources/list`) are opt-in only, via `SnapshotOptions.IncludeResources` or the CLI's `--resources` flag on `snapshot` and `diff`, since a file-style server can list hundreds or thousands of them, and stay skipped (not "all removed") when either side opted out.
- MCPP030: flags the server's initialize `instructions` when they are longer than `LintOptions.MaxServerInstructionsLength` (4000 characters by default) or contain the same tool-poisoning patterns MCPP029 looks for in descriptions (model-directed phrases, invisible or bidi control characters, long encoded blobs). Missing `instructions` is not a finding, since the field is optional in the spec. Runs when a live server's instructions are listed; a `--from-file` snapshot has tools only, so it does not run there.

### Fixed

- Pinned `System.Text.Json` to 10.0.16, since the version NuGet was otherwise resolving had two known high-severity denial-of-service advisories ([GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg), [GHSA-mr7c-36pq-2g89](https://github.com/advisories/GHSA-mr7c-36pq-2g89)), which failed restore (`NU1903`). `Directory.Packages.props` now also enables `CentralPackageTransitivePinningEnabled`, so this pin reaches the transitive reference instead of only direct ones.

## [1.0.0] - 2026-12-06

1.0.0 is the first stable release. The public API and rule IDs listed in `docs/compatibility.md` are now covered by semver: breaking changes only in a major version.

### Fixed

- HTTP connection-level failures against `--http` (connection refused, a DNS lookup failure, a redirect to an unreachable target) now print a wrapped `error:` message naming the URL and suggesting a next step, instead of a bare .NET exception. HTTP status errors (401/403/404/500) are unchanged. Exit code stays 2.

## [1.0.0-rc.1] - 2026-12-06

This is the first 1.0 release candidate. A stable 0.7.0 was skipped. Install still needs `--prerelease`, or an exact version.

### Added

- Elicitation assertions: `McpProbeHostOptions.EnableElicitation` (default `false`) installs an `ElicitationScript` as the in-memory client's elicitation handler. Script an accept, decline or cancel answer (or a callback with `RespondWith`) with `probe.Elicitation`, then assert on the request or that a call did not elicit with `McpAssert.That(probe.Elicitation)`. A call that elicits with no queued answer throws instead of auto-cancelling.
- Sampling assertions: `McpProbeHostOptions.EnableSampling` (default `false`) installs a `SamplingScript` as the in-memory client's sampling handler. Script a model response, a rejection or a cancel with `probe.Sampling`, then assert on the request (messages, system prompt, max tokens, temperature, model hints, stop sequences) with `McpAssert.That(probe.Sampling)`, or that a call did not sample with `DidNotSample()`. `Reject()` and `Cancel()` make the triggering call throw, since sampling has no equivalent to elicitation's decline/cancel result values. A call that samples with no queued answer throws.
- A `CLAUDE.md` documents the build, test and docs rules for this repo.
- MCPP008: flags a `required` entry with no matching property (for example after a parameter rename that forgot to update `required`). Runs by default, like MCPP001-MCPP007, on `inputSchema` only; with `--nested`, also checks nested objects and array items. `allOf` branches are unioned into the check (following local `$ref`s); `anyOf`/`oneOf` are skipped, since only one branch has to apply. A `required` written alongside a `$ref` is checked against the ref's resolved properties, not dropped.
- CI now packs the library and runs a quickstart smoke test against that package with NUnit, MSTest and TUnit, so a change that breaks those frameworks fails the build instead of only showing up when someone tries it by hand.
- A repeatable `--tool <pattern>` flag on `mcpprobe lint` and `mcpprobe diff` limits the run to matching tools (glob, case-sensitive), with a matching `tool` input in the GitHub Action and `tool` parameter in the Azure Pipelines template. A pattern that matches no tool is an error (exit 2).
- A compatibility page (`docs/compatibility.md`) lists the public library API, CLI commands and flags, file formats, and GitHub Action and Azure Pipelines inputs, and says what is meant to stay stable going into 1.0 and what may still change.
- Tool snapshots store a tool's `_meta` field when the server declares it. The field is omitted when there is none, and `formatVersion` stays 1, so existing snapshot files stay the same. A change to `_meta` is `MetaChanged` and non-breaking, since it's opaque, server-defined extension data. This covers `_meta` only; the Tasks `execution` field is not yet captured because the pinned MCP C# SDK doesn't expose it.
- MCPP029: flags tool, parameter and prompt descriptions that contain likely tool-poisoning patterns: instructions aimed at the model (`LintOptions.ModelInstructionCues`), invisible or bidi control characters, or long encoded blobs. Runs by default as a warning. No network or model calls.
- `mcpprobe diff` suggests a semver bump (`SuggestedVersionBump`: `None`, `Patch`, `Minor`, `Major`), based on whether changes are breaking, include an unclassified schema keyword change (treated as major, since it could hide a breaking change), add a tool or optional property, or are otherwise non-breaking. It's in the text report, in `summary.suggestedVersionBump` in the JSON (format 1, additive and optional), and in the HTML summary; SARIF is unchanged.

### Changed

- Diff now classifies `allOf`, `anyOf` and `oneOf` instead of always reporting them as an unclassified `KeywordChanged`. `allOf` is flattened into the parent schema when its branches merge without conflict, so a change wrapped in `allOf` is classified exactly like an inline one; a branch added or removed is a tighter or looser constraint. `anyOf`/`oneOf` alternatives are matched between baseline and current (by content, a shared `$ref`, a discriminator, or a unique type), so a widened `anyOf` (for example adding a nullable alternative) is non-breaking for inputs and a narrowed one is breaking, with `oneOf` additions also checked for overlap with existing branches. A merge conflict, an ambiguous match, or anything past the new branch/depth caps still falls back to the previous `KeywordChanged` "review by hand" report. **Upgrade note:** a combinator change that previously passed silently as "review by hand" can now fail a snapshot check as breaking. If that happens on an intentional change, accept it the usual way: rerun with `MCPPROBE_UPDATE_SNAPSHOTS=1` (or `SnapshotOptions.Update`) and commit the updated baseline.
- The README now includes a GitHub Marketplace badge that links to the Action listing.
- HTML reports from lint and diff now show counts by severity and rule (lint) or by impact and kind (diff), group rows with the most severe first, use readable change kind names, keep the table header visible while scrolling, and use the full page width.
- The README status line and Limitations section link to the compatibility page. The "API may change before 1.0" note stays until 1.0.0.

### Fixed

- `docs/compatibility.md` listed sampling as "not covered yet" in both the library and page-level sections, even though sampling assertions shipped earlier in this release. Sampling now has a stable-surface row alongside elicitation, and both stale paragraphs are gone.
- MCPP029 no longer flags the benign bidi marks U+200E (LEFT-TO-RIGHT MARK), U+200F (RIGHT-TO-LEFT MARK) and U+061C (ARABIC LETTER MARK), which occur in ordinary Hebrew and Arabic text. Bidi overrides, embeddings and isolates (U+202A-U+202E, U+2066-U+2069) are still flagged.
- `mcpprobe diff --baseline`, `mcpprobe lint --baseline` and `--from-file` now name the file path when the snapshot or lint baseline is invalid JSON, has no `formatVersion`, or is the wrong kind of file, so a customer with several snapshot or baseline files can tell which one is wrong. The exit code stays 2.
- The README Quickstart snippet no longer fails to compile under NUnit or MSTest with `CS0104: 'Description' is an ambiguous reference`. `dotnet new nunit`/`dotnet new mstest` add a global using for their own `DescriptionAttribute`, which collided with the snippet's `using System.ComponentModel;` plus its two `[Description(...)]` uses; xUnit and TUnit don't add that using, so they were unaffected. The snippet now fully qualifies `System.ComponentModel.Description`. The NUnit, MSTest and TUnit smoke tests in CI now extract and compile this exact snippet text from the README (`tests/SmokeTests/generate-quickstart-snippet.sh`), with only the test attribute swapped, instead of a hand-copied one that could drift and miss this.
- A stdio server that exits unexpectedly now always shows its exit code in the CLI error, even with empty stderr. It used to appear only when the server had also written to stderr. On Unix, an exit code in the range a killed process uses also names the signal.

## [0.6.1-preview] - 2026-12-04

### Changed

- The GitHub Action description is now under 125 characters so it can be published to the Marketplace.

## [0.6.0-preview] - 2026-12-04

### Added

- Lint checks resource templates when the server declares the resources capability: MCPP025 (no description), MCPP026 (missing, invalid or duplicate uri, uriTemplate or prompt name, error) and MCPP027 (no name). Listed resources are checked only with `--resources` (config `lint.resources`). MCPP028 checks icons on tools, prompts and resource templates from a live server, without fetching them. `--from-file` lints tools only, so MCPP028 does not run on a snapshot file.
- Lint checks prompts when the server declares the prompts capability: MCPP017 (no description, warning), MCPP018 (short description), MCPP019 (argument has no description), MCPP020 (prompt name guidance), MCPP021 and MCPP022 (naming style), MCPP023 (vague argument name, info) and MCPP024 (description only restates the name). `LintFinding.Kind` says whether a finding is about a tool or a prompt. Lint baselines and `ignore` entries accept an optional `kind`; omitted means any kind. `--from-file` still lints tools only. JSON findings include an optional `kind` (`prompt`, `resource` or `resourceTemplate`); it is omitted for tools. Lint SARIF fingerprints for those kinds are `ruleId|kind|tool|path`; tool findings stay `ruleId|tool|path`, the same as format 1 on main. To keep the previous tool-only result, set `--rule MCPP017=none` through `--rule MCPP024=none`.
- Tool snapshots store each tool's `icons` (`src`, and optional `mimeType`, `sizes` and `theme`) when the server declares them. The field is omitted when there are no icons, and `formatVersion` stays 1, so existing snapshot files stay the same. A change to icons is `IconsChanged` and non-breaking. `data:` icon URIs are stored as declared.
- `--format text|json|sarif` on `lint` and `diff` picks the stdout format. `json` is the McpProbe report format (format 1, see `docs/mcpprobe-report.schema.json`), `sarif` is SARIF 2.1.0. The default is still `text`.
- `--sarif <file>` on `lint` and `diff` also writes a SARIF 2.1.0 file, like `--report`. In SARIF, each result points at the baseline or `--from-file` snapshot (default `mcp-tools.json`) and has a stable fingerprint for GitHub code scanning.
- `LintReport.ToJson()` and `ToSarif()`, and `ToolSurfaceDiff.ToJson()` and `ToSarif()` in the library.
- `--bearer-env <VAR>` and `--header-env 'Name: VAR'` on the CLI: HTTP authentication read from environment variables, so tokens are not on the command line. Later sources win for the same header name (`--header`, then `--header-env`, then `--bearer-env`). A missing or empty variable is exit 2 and names the variable, not the value. GitHub Action inputs `bearer-env` and `header-env`, and Azure Pipelines parameters `bearerEnv` and `headerEnv`, pass the variable names through. They need a CLI that has these flags.
- `McpProbeHostOptions.IncludeServerExceptions` (default `true`): in the in-memory host, when a tool throws an exception that is not an `McpException`, the tool error result shows the exception type and message (for example `An error occurred invoking 'update_todo_item': FormatException: ...`) instead of the SDK's generic message, `An error occurred invoking 'update_todo_item'.` Prompts and resources that throw are reported the same way. Set it to `false` for the generic text a remote client would see.

- `ToolSurfaceChange.Before` and `After` hold the previous and current title or description when that is what changed. Other change kinds leave them unset.

### Changed

- A 401 now says `The credentials were rejected.` (it used to say `The credentials in --header were rejected.`), and the hint for a missing token also mentions `--bearer-env`.
- Title and description changes in a tool-surface diff now include a short before and after (truncated and escaped), in the CLI, the HTML report, and snapshot check messages.
- Package tags now include `mcp-server`, `dotnet` and `csharp`. The README opening line describes McpProbe as a .NET test kit for C# MCP server testing.
- The README GitHub Action section now has an inputs and outputs table, a warning not to log `header` or `env`, and pinning guidance (exact tags only; no `@main` or floating major tag until 1.0).

## [0.5.0-preview] - 2026-11-29

### Added

- `mcpprobe.json`: a committed config file for `mcpprobe lint` (`failOn`, `strict`, `nested`, `minDescriptionLength`, `minDescriptionWords`, `rules`, and `ignore`). `lint` uses the nearest file, starting in the current directory and going up to the repository root (the first folder with a `.git`), and says `Using config <path>.` on stderr. New flags: `--config <file>` and `--no-config`. Order of precedence: defaults, then the file, then flags typed on the command line (`--nested false` and `--strict false` can turn a file setting off; `--rule` merges per rule id). Without a file nothing changes. The file is read strictly (unknown keys, wrong types and unknown rule ids exit 2), allows comments and trailing commas, and holds lint settings only, not a server to start. A repository that already has an unrelated `mcpprobe.json` will now have it read by `lint`. JSON schema: `docs/mcpprobe.schema.json`.
- `ignore` entries hide findings by rule, tool pattern and parameter pattern (`*` and `?`, case-sensitive), with an optional `reason`. Hidden findings never fail the run. The report ends with `Hidden: N ignored.` and lists entries that matched nothing (it never fails for them).
- `LintSuppression`, `LintOptions.Suppressions`, `LintReport.SuppressedFindings` and `LintReport.UnusedSuppressions`, the same thing for library users. The library does not read `mcpprobe.json`.
- Lint baseline: `mcpprobe lint --write-baseline <file>` writes the current findings (sorted, no timestamps) and exits 0; `lint --baseline <file>`, or `"baseline"` in `mcpprobe.json`, hides them so only new findings fail. The report says `Hidden: N baselined.` and lists entries that no longer match (they never fail the run). Entries are rule, tool and optional parameter, not the message. Library: `LintBaseline`, `LintBaselineEntry`, `LintOptions.Baseline`, `LintReport.BaselinedFindings` and `LintReport.StaleBaselineEntries`. Action input `lint-baseline` and template parameter `lintBaseline` (passed as `--baseline`).
- GitHub Action and Azure Pipelines template input `config` (passed as `--config`). Empty by default: lint finds a committed `mcpprobe.json` on its own. It needs a CLI that has `--config`; the wrapper fails fast if the installed tool does not.

### Changed

- The Action's `fail-on` input and the template's `failOn` parameter now default to empty instead of `warning`, so `failOn` from `mcpprobe.json` is not overridden. With no config the CLI default is still `warning`, so the result is the same; the wrapper just no longer passes `--fail-on warning` when the input is empty.

## [0.4.0-preview] - 2026-11-28

### Added

- `LintReport.ToHtml()` and `ToolSurfaceDiff.ToHtml()`: a self-contained HTML page (inline CSS, no scripts) with a banner, a summary and, when there are findings or changes, a table. Server text is sanitized and HTML-encoded.
- `mcpprobe lint --report <file>` and `mcpprobe diff --report <file>` also write that page. Stdout and exit codes are unchanged. The file is written on exit 0 and 1, not on a usage or connection error (exit 2).
- GitHub Action and Azure Pipelines template inputs `strict`, `transport`, and `report`. All three are off by default, so existing workflows keep the same CLI invocation. `report` is a directory (`lint.html` and `diff.html`); the job summary is unchanged, and artifact upload is left to the workflow (`actions/upload-artifact` / `PublishPipelineArtifact@1`). `report` requires a CLI that has `--report`; the wrapper fails fast if the installed tool does not.
- Options-first overloads for `McpProbeHost.VerifyToolSnapshotAsync`, `ToolSnapshot.Verify` and `ToolSnapshot.VerifyAsync`, so `VerifyToolSnapshotAsync(new SnapshotOptions { ... })` compiles. The existing path-first signatures are unchanged. The new overloads name their options parameter `snapshotOptions`, so a call that names only `options:` still binds to the path-first overload.

### Changed

- `lint --strict`: MCPP010 no longer reports the nullable spelling `[T, "null"]` (for example `["integer","null"]`), which the C# and Go SDKs emit for every nullable parameter. Unions of two or more non-null types, and longer unions that include `null`, are still reported, with a shorter message. This differs from Inspector's type-union check.
- MCPP002 also needs fewer than `MinToolDescriptionWords` (default 4) words, so a clear description like "Delete a file share" is not flagged for being one character short. Set `LintOptions.MinToolDescriptionWords = 0` for the old character-only check.
- MCPP007 skips a top-level `value`, `data`, `payload` and similar parameter on tools whose name has a segment like `create`, `set` or `publish`. Configure it with `LintOptions.PayloadContextTokens`.
- MCPP005 and MCPP006 say what is mixed in a name, for example "mixed ('_' and '-')", instead of just "mixed".

### Fixed

- The README Quickstart now includes a short `WeatherTools` type (with `UseStructuredContent`) and the missing usings, so it compiles and runs as written. The snapshot example shows a real `VerifyToolSnapshotAsync` call with `Log`. Notes were added for `*.received.json` in `.gitignore` and for the CLI's net8.0/net10.0 runtime and `DOTNET_ROOT`.
- MCPP005 and MCPP006 no longer report "most names are X" when two styles tie. With no majority they report nothing.
- `--timeout N` now stops after about N seconds for a stdio server that does not exit (the SDK waited 5 more seconds before killing it; the grace period is now 500 ms), and the error no longer ends with the runtime's "A task was canceled.". A stdio server that needs more than 500 ms to exit after its stdin closes is now killed instead of waited for.
- HTTP connection errors are short and say what to try. A pinned `--transport sse` or `streamable-http` that gets a 400, 404 or 405 says the URL did not answer as that transport and points at the other one. A 401 shows the server's `WWW-Authenticate` challenge and says to pass `--header 'Authorization: Bearer <token>'`, or that the credentials in `--header` were rejected. Other response bodies are shown as one line of at most 200 characters with HTML tags removed, instead of a whole page. Exit codes are unchanged.

## [0.3.0-preview] - 2026-11-28

### Added

- GitHub Action (`uses: ShmueLior/mcpprobe@v0.3.0-preview`) and an Azure Pipelines step template that install a pinned `McpProbe.Cli` and run `diff` and `lint`. Reports go to the job summary.
- `mcpprobe --transport auto|streamable-http|sse` pins the HTTP transport when using `--http`. The default (`auto`) is unchanged: try Streamable HTTP, then fall back to legacy SSE.
- `LintOptions.Strict` and `mcpprobe lint --strict`: schema-portability rules MCPP009-MCPP012 (bare boolean schemas, type unions, untyped schemas and remote `$ref`s), ported from MCP Inspector. Off by default. These findings fail the report only when their effective severity is Error. MCPP008 is reserved for a community issue and is not included.
- Snapshot diffs classify `format`, `uniqueItems`, `const`, `additionalProperties`, `unevaluatedProperties`, `additionalItems` and `unevaluatedItems` as `ConstraintChanged`, with the same rule as other constraints. When both sides give `additionalProperties` (or a sibling) as a schema, the two schemas are compared like nested ones.
- Quality lint rules, on by default as warnings: MCPP013 (destructive hint contradicts `readOnlyHint` or a `delete_*`-style name), MCPP014 (description promises structured results but there is no `outputSchema`), MCPP015 (description only restates the name or title) and MCPP016 (empty `enum`, or `enum` without `type`). New `LintOptions.DestructiveNameTokens` and `LintOptions.StructuredOutputCues`.

### Changed

- Default `lint` can now fail on MCPP013-MCPP016 findings, in the CLI and in the GitHub Action and Azure Pipelines template (which run `lint` with `fail-on: warning` by default). To get exactly the 0.2 behavior back, turn the four rules off with `--rule MCPP013=none --rule MCPP014=none --rule MCPP015=none --rule MCPP016=none`. `--fail-on error` (Action: `fail-on: error`, Azure Pipelines: `failOn: error`) is a looser option: MCPP001-MCPP007 warnings stop failing too. A description that only restates the tool name reports MCPP015 instead of MCPP002.
- Changes to `format`, `uniqueItems`, `const` or `additionalProperties` that make an input tighter or an output looser (for example a new input `additionalProperties: false`, or an output that drops it) now fail the snapshot check. A changed `format` or `const` value fails on both sides. The `additionalProperties` rule also covers `unevaluatedProperties`, `additionalItems` and `unevaluatedItems`. In 0.2 these passed as unclassified "review by hand" changes. Snapshot files don't change.

## [0.2.0-preview] - 2026-11-27

### Added

- Snapshot diffs follow local `$ref`s (`#/$defs/...`, `#/definitions/...`, `#/properties/...`), so changes inside referenced schemas are classified like inline ones. Recursive schemas are handled.
- Constraint keywords are classified: `minimum`, `maximum`, `exclusiveMinimum`, `exclusiveMaximum`, `minLength`, `maxLength`, `minItems`, `maxItems`, `minProperties`, `maxProperties`, `multipleOf` and `pattern`. Tighter input constraints are breaking, looser ones aren't; outputs are the other way round. New change kind `ToolSurfaceChangeKind.ConstraintChanged`.
- `LintOptions.CheckNestedParameters` and `mcpprobe lint --nested`: MCPP003, MCPP006 and MCPP007 can also check nested object properties and array items, following local `$ref`s. Off by default.
- Release workflow that publishes packages to nuget.org with Trusted Publishing.

### Changed

- A tighter input constraint (for example a lower `maximum` from `[Range]`) now fails the snapshot check. In 0.1 it passed as an unclassified "review by hand" change.

### Fixed

- `mcpprobe` could print only "Broken pipe" without the server's stderr when a stdio server exited right away. It now waits briefly for the stderr lines before reporting the error.

## [0.1.0-preview] - 2026-11-27

### Added

- `McpProbeHost`: runs an MCP server in memory and returns a connected `McpClient`.
- `McpAssert.That(...)` assertions for tool lists, tools, tool results (text, image, content blocks, structured output, errors), prompts, prompt results, resources and resource contents.
- Tool surface snapshots (`mcp-tools.json`) with breaking-change detection: removed tools, removed or renamed parameters, newly required parameters, type and enum changes, and output schema changes.
- `MCPPROBE_UPDATE_SNAPSHOTS` and `SnapshotOptions` to accept changes; missing snapshots fail on CI.
- Lint rules MCPP001-MCPP007 with configurable severities.
- `mcpprobe` .NET tool with `snapshot`, `diff` and `lint` commands over stdio or HTTP.
- Sample weather server and a sample test project.
