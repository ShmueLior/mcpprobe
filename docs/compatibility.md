# Compatibility

McpProbe 1.0.0 is the first stable release. The public API and rule IDs on this page follow semver from here:
breaking changes only in a major version. This page covers the public library API, the CLI commands and flags,
the file formats, and the GitHub Action and Azure Pipelines inputs, split into what is stable, what is not
covered by semver at all, and what each surface's own stability rules mean.

`PublicAPI.Shipped.txt` holds the full public surface as of the latest release. A later addition goes into
`PublicAPI.Unshipped.txt` until its own release ships it.

## What "stable" means here

Per surface:

- **Library.** A stable name or signature is meant to stay source-compatible. New optional parameters,
  overloads, properties, or enum members can still be added.
- **CLI.** A stable command or flag name keeps its meaning and its exit-code behavior. Machine-readable output
  (`--format json`, `--format sarif`) keeps its documented fields; new optional fields can be added.
- **Files.** `formatVersion` changes only on a breaking change to that file's shape; new optional fields are
  fine without a bump.
- **Action and Azure Pipelines.** An input, parameter, or output name keeps its meaning and its default.

Never a contract, at any version: human-readable text such as failure messages, CLI help text, and the text or
HTML reports. Anything internal (not in the README or this page) is not a contract either.

## Staying safe when you upgrade

- Pin an exact package, CLI, and Action version. Do not float `@main` or an unpinned `@v0`/`@v1`; see the
  README's [GitHub Actions](https://github.com/ShmueLior/mcpprobe/blob/main/README.md#github-actions) section.
- Read the CHANGELOG's "Changed" and "Removed" sections before bumping, not just "Added".
- Keep a committed [lint baseline](https://github.com/ShmueLior/mcpprobe/blob/main/README.md#lint-baseline), or turn a specific rule off with `--rule MCPP0xx=none`, to adopt a new rule on your own schedule instead of having it fail CI the day you upgrade.
- If a stable library member is renamed in a later 1.x release, the old name stays available through an
  `[Obsolete]` forwarder for the rest of the 1.x line, so a rename is a build warning, not a hard break. The old
  name is removed only in a major version. CLI flags and Action/Pipelines inputs are versioned differently: see
  those sections.

## Library surface

Public signatures expose types from the MCP C# SDK, currently pinned to 2.4.0. A future SDK major version
bump may force a matching signature change in McpProbe; that would be called out in the CHANGELOG, not silent.

### Stable

| Area | Members |
|---|---|
| Hosting | `McpProbeHost.StartAsync`, `.Client`, `.Server`, `.Services`, `.DisposeAsync`; `McpProbeHostOptions` (`ConfigureServer`, `ConfigureServices`, `ClientOptions`, `LoggerFactory`, `IncludeServerExceptions`) |
| Assertions entry point | `McpAssert.That(...)` for tools, tool lists, call results, prompts, prompt lists, prompt results, resources, resource lists, resource read results. New overloads are additive. |
| Fluent assertions | `ToolListAssertions`, `ToolAssertions`, `CallToolResultAssertions`, `PromptListAssertions`, `PromptAssertions`, `GetPromptResultAssertions`, `ResourceListAssertions`, `ResourceAssertions`, `ReadResourceResultAssertions`, `ToolListAssertions.PassesLint`. Method names and chaining are stable; the exact wording of a failure message is not. |
| Elicitation | `McpProbeHostOptions.EnableElicitation`, `McpProbeHost.Elicitation`, `ElicitationScript` (`Accept`, `Decline`, `Cancel`, `RespondWith`, `Reset`, `Exchanges`), `ElicitationExchange`, `McpAssert.That(ElicitationScript)`, `ElicitationAssertions`, `ElicitRequestAssertions`. New this release; the shape above is what carries forward, with room for new overloads. |
| Sampling | `McpProbeHostOptions.EnableSampling`, `McpProbeHost.Sampling`, `SamplingScript` (`Respond`, `Reject`, `Cancel`, `RespondWith`), `SamplingExchange`, `McpAssert.That(SamplingScript)`, `SamplingAssertions`. New this release; `Reject()` and `Cancel()` make the sampling call throw, since there is no "declined" value for a model response. |
| Exceptions | `McpProbeAssertionException`, `McpProbeSnapshotException` |
| Snapshot verify | `ToolSnapshot.Verify`/`VerifyAsync`/`GetReceivedPath`/`DefaultFileName`, `McpProbeHost.VerifyToolSnapshotAsync`, `SnapshotOptions` |
| Snapshot model | `ToolSurface` (including `.Prompts`, `.ResourceTemplates`, `.Resources`), `ToolContract`, `ToolContractAnnotations`, `IconContract`, `PromptContract`, `PromptArgumentContract`, `ResourceTemplateContract`, `ResourceContract`. New optional properties may be added. |
| Diff | `ToolSurfaceComparer.Compare` (including the overload that takes a `toolNameFilters` collection), `ToolSurfaceDiff` (including `.SuggestedVersionBump`), `ToolSurfaceChange`, `ChangeSeverity`, `SuggestedVersionBump`. The API shape is settled; breaking-change *classification* (and so the suggested bump) can still get more precise over time, called out under "Changed" in the CHANGELOG. `ToolSurfaceDiff.ToJson()`'s `summary.suggestedVersionBump` is a new, optional field in report format 1 (see "Files and machine-readable output" below: new fields are additive and don't bump `formatVersion`). |
| Lint core options | `LintOptions.Strict`, `FailOn`, `Severities`, `Suppressions`, `Baseline`, `CheckNestedParameters`, `LintResources`, `ToolNameFilters` |
| Lint results | `LintReport`, `LintFinding`, `LintSeverity`, `LintTargetKind` |
| Suppressions and baselines | `LintSuppression`, `LintBaseline`, `LintBaselineEntry` |
| Rule catalog | `LintRule`, `LintRules.All`, and the 28 static `LintRules.*` fields. Rule ids and field names are stable; a rule's title text may be reworded. |
| Target frameworks | net8.0, net10.0 and net11.0 |
| Linting entry points | `McpProbeHost.LintToolsAsync`, `ToolLinter` and its static `Lint(...)` overloads, `LintListedContracts`. The names are tool-biased (they also run the prompt and resource-template rules), but the names themselves are stable for the 1.x line. |
| Finding/suppression name fields | `LintFinding.ToolName`, `LintBaselineEntry.ToolName`, `LintSuppression.ToolPattern`. These also hold prompt and resource names, not just tool names, but the field names are stable for the 1.x line. |
| Description-length options | `LintOptions.MinToolDescriptionLength`, `MinToolDescriptionWords`. Despite the name, these also set the MCPP018 threshold for prompt descriptions; the names are stable for the 1.x line. |

`ToolSurfaceChangeKind` is stable as an enum, but it gets new members over time (`IconsChanged = 15` was added
in 0.6.0); code that switches on it should handle an unrecognized value rather than assume the set is closed.

### Not covered by semver

A handful of items can change in a minor or patch release even though their names are stable, because what
they cover is inherently open-ended:

| Item | Why |
|---|---|
| `DestructiveNameTokens`, `PayloadContextTokens`, `StructuredOutputCues`, `VagueParameterNames` | Property names are stable; their default contents are tuning knobs for lint heuristics and may grow in a minor release. |
| Positional record constructors and `Deconstruct` on `LintFinding`, `LintRule`, `LintSuppression`, `LintBaselineEntry`, `ToolSurfaceChange`, `ToolContractAnnotations` | A new field can become a new positional parameter, changing the constructor and `Deconstruct` shape. Use the named properties instead of positional deconstruction if you want to be insulated from this. |

## CLI (`mcpprobe`)

### Stable

| Area | Surface |
|---|---|
| Commands | `snapshot`, `diff`, `lint` |
| Connection options (shared) | `--stdio`, `--http`, `--transport` (`auto`, `streamable-http`, `sse`), `--header`, `--header-env`, `--bearer-env`, `--env`, `--cwd`, `--timeout` (default 60); `--from-file` on `diff` and `lint` |
| `snapshot` | `--out`/`-o` (default `mcp-tools.json`), `--resources` |
| `diff` | `--baseline`/`-b` (default `mcp-tools.json`), `--fail-on-non-breaking`, `--resources` |
| `lint` | `--fail-on` (default `warning`), `--rule RULE=severity` (repeatable), `--nested`, `--strict`, `--resources`, `--config`, `--no-config`, `--baseline`, `--write-baseline`, `--min-description-length` (the flag itself is stable; see the library table above for the caveat on what it actually tunes) |
| `--tool` (`diff` and `lint`) | Repeatable glob pattern (`*` and `?`, case-sensitive) that limits the run to matching tool names; prompts and resources are still checked. A pattern that matches no tool is exit `2`. |
| Output flags (`diff` and `lint`) | `--format text\|json\|sarif` (default `text`), `--sarif <file>`, `--report <file>` |
| Exit codes | `0` passed, `1` check failed, `2` usage or connection error. CI scripts can rely on these. |
| Output stream rule | With `--format json` or `--format sarif`, stdout holds exactly one document; hints and notes go to stderr instead. |
| Config precedence | Defaults, then `mcpprobe.json`, then flags typed on the command line. For a repeated header, `--header`, then `--header-env`, then `--bearer-env`; the last one wins. |
| Runtime | Packed for net8.0, net10.0 and net11.0 with `RollForward=Major`. |

### May change

- New flags can be added in a minor release; an existing flag is not removed or repurposed without a
  changelog entry.
- Human-readable text: help text, stderr notes like `Using config <path>.`, and error message wording are not
  a contract.

## Files and machine-readable output

New optional fields may be added to any of these without a version bump, unless noted otherwise.

| File or format | Stability |
|---|---|
| Snapshot file (`mcp-tools.json`, [format](https://github.com/ShmueLior/mcpprobe/blob/main/README.md#snapshot-file-format)) | Stable. `formatVersion: 1`; `ToolSurface.Parse` rejects any other value, so a future format 2 needs a newer McpProbe to read it. The optional `prompts`, `resourceTemplates` and `resources` top-level arrays are additive and were added without a version bump; a snapshot missing one of them is read as "not captured," not as "declares none." `*.received.json` naming is also stable. |
| `mcpprobe.json` config file ([format](https://github.com/ShmueLior/mcpprobe/blob/main/README.md#config-file-and-ignore-rules), [schema](https://github.com/ShmueLior/mcpprobe/blob/main/docs/mcpprobe.schema.json)) | Stable keys as documented. The reader is strict: an unknown key, wrong type, or unknown rule id is exit 2. That means a CLI older than a key is rejected rather than silently ignoring it; that is intentional, not a compatibility bug, but it means a newer config file is not safe to use with an older pinned CLI. |
| Lint baseline file ([format](https://github.com/ShmueLior/mcpprobe/blob/main/README.md#lint-baseline)) | Stable. `CurrentFormatVersion = 1`; entries are a rule id, a tool/prompt/resource name, and an optional parameter. |
| JSON report (format 1, [schema](https://github.com/ShmueLior/mcpprobe/blob/main/docs/mcpprobe-report.schema.json)) | Stable for the documented fields. The schema itself says fields may be added in later versions and `formatVersion` only changes on a breaking shape change; this page follows that same rule. |
| SARIF output (2.1.0) | Stable rule ids (`MCPP0xx`, and kebab-case diff ids like `tool-removed`), and the fingerprint shape `ruleId\|tool\|path` (or `ruleId\|kind\|tool\|path` for a prompt, resource, or resource template finding). Changing these would reset consumers' GitHub code scanning alert history, so they are treated as stable even though SARIF itself is a machine format. |
| Environment variables | `MCPPROBE_UPDATE_SNAPSHOTS`, and the CI-detection variables `CI` and `TF_BUILD`, are stable. |
| Text and HTML reports | Not covered by this page. They are for people, not machines, and can change at any time. |

## Lint rules (`MCPP0xx`)

- Rule ids MCPP001 through MCPP030 keep their meaning and are never reused for a different check. Severity
  names (`none`, `info`, `warning`, `error`) are stable.
- A rule's default severity, and which rules run by default, can change in a minor release, and would be called
  out under "Changed" in the CHANGELOG. The heuristics behind MCPP007, MCPP013, MCPP014, and MCPP023 (the token
  lists that decide what counts as vague, destructive, or a structured-output cue) can also be tuned.
- New rules (MCPP030 and up) can appear in a minor release and start producing findings. If you don't want that
  to surprise your CI, pin the package, CLI, and Action version, and keep a lint baseline committed so you
  adopt new rules on your own schedule rather than failing a build the day you upgrade.
- `McpProbeHost.LintToolsAsync` and `ToolLinter.Lint` have tool-biased names (see the library section above)
  because of how they grew, not because the rules they run are unstable.

## GitHub Action and Azure Pipelines

### Stable

All 25 Action inputs keep their meaning and default: `stdio`, `http`, `from-file`, `baseline`, `header`,
`bearer-env`, `header-env`, `env`, `cwd`, `timeout`, `diff`, `lint`, `fail-on-non-breaking`, `fail-on`, `nested`,
`rule`, `tool`, `min-description-length`, `strict`, `config`, `lint-baseline`, `transport`, `report`, `version`,
`source`. All 5 outputs are stable: `conclusion` (`passed`, `failed`, or `error`), `diff-exit`, `lint-exit`,
`lint-report`, `diff-report`. See the README's [Inputs](https://github.com/ShmueLior/mcpprobe/blob/main/README.md#inputs) and [Outputs](https://github.com/ShmueLior/mcpprobe/blob/main/README.md#outputs) tables for full descriptions.

The `tool` input (one glob pattern per line, limits `diff` and `lint` to matching tool names) needs a CLI
newer than 0.6.1-preview; pin your `version` input accordingly if you use it.

Also stable: passing exactly one of `stdio`, `http`, or `from-file`; `report` being a directory, not a file,
that gets `lint.html` and/or `diff.html` written into it; `version` defaulting to the same version as the
tag's own package (enforced by `action/check-version.sh`); and the tag policy, exact tags only, no floating
`@main` or an unpinned `@v0`/`@v1`.

The Azure Pipelines template (`templates/azure-pipelines/mcpprobe.yml`) mirrors the Action with camelCase
parameter names: `stdio`, `http`, `fromFile`, `baseline`, `header`, `bearerEnv`, `headerEnv`, `env`, `cwd`,
`timeout`, `diff`, `lint`, `failOnNonBreaking`, `failOn`, `nested`, `rule`, `tool`, `minDescriptionLength`, `strict`,
`config`, `lintBaseline`, `transport`, `report`, `version`, `source`. These user-facing parameters are stable.

The Action does not upload SARIF output itself; that is a separate step in your own workflow, as the README
says in [JSON and SARIF output](https://github.com/ShmueLior/mcpprobe/blob/main/README.md#json-and-sarif-output).

### May change

- New inputs, outputs, and template parameters can be added in a minor release. Some already need a CLI at or
  above the version that introduced the matching flag (`config` and `lint-baseline` need 0.5.0-preview or
  later; `bearer-env` and `header-env` need 0.6.0-preview or later); the README's Action and Azure Pipelines
  sections say which tag you need for which input. This version coupling is expected to continue.
- The Azure template's internal plumbing parameters (such as the ones that pick the McpProbe repository to
  check out) are not documented in the README and are considered internal wiring, not a stable contract.
- An input is never removed or repurposed to mean something else without a changelog entry and a version bump
  that a pinned tag protects you from.

## Known limitations

The README's [Limitations](https://github.com/ShmueLior/mcpprobe/blob/main/README.md#limitations) section is the source of truth; in short:

- Only local `$ref`s are followed in schema comparison; remote and dynamic refs are compared as plain keywords.
- Snapshot diff walks and classifies `allOf`, `anyOf`, and `oneOf`, but some shapes (a merge conflict with a
  differing branch count, an ambiguous branch match, a non-disjoint `oneOf` addition, `anyOf` and `oneOf` on the
  same schema, and a few other cases listed in the README) still fall back to an unclassified, non-breaking
  change to review by hand. (Lint's MCPP008 is different: it unions `allOf` branches when checking `required`
  against `properties`.)
- Two different `pattern`s or `format`s can't be compared, so any change to one counts as breaking.
- Snapshots cover the tool surface (including icons and `_meta`), prompts and resource templates, and (with
  `--resources`/`SnapshotOptions.IncludeResources`) listed resources. The Tasks `execution` field is not covered.
- `--from-file` lints the tools in that snapshot only: no prompts, no resources, no MCPP028 icon checks, no MCPP030 instructions check.
- There is no WebSocket transport.
- CI runs the test suite with xUnit v3; the packed library is smoke-tested against NUnit, MSTest, and TUnit
  separately.

These are not expected to change just because of a version bump; each would need its own feature work,
tracked separately from this page.

## Keeping this page current

When a PR changes public API, a CLI flag, a file format, or an Action or Azure Pipelines input, update this
page in the same PR: move the item between "stable" and "may change", add a new row, or update "not covered
yet". Treat a mismatch between this page and the actual surface as a bug worth a quick fix, the same as a
stale README line.
