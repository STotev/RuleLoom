# Public API tracking and package validation

**Issue:** [#176](https://github.com/STotev/RuleLoom/issues/176) (PRD [#170](https://github.com/STotev/RuleLoom/issues/170)).
**From:** [road to 1.0](../proposals/road-to-1.0.md), decision 14.
**Breaking:** no.

1.0 promises no breaking changes in minor releases. Two guards enforce it, switched on now that the
[public-API review](2026-11-30-public-api-review-design.md) has settled the surface. How to work with them is in
[`AGENTS.md`](../../AGENTS.md#public-api).

## Decisions

| # | Decision | Why |
|---|---|---|
| 1 | `Microsoft.CodeAnalysis.PublicApiAnalyzers` in every `src/` project (from `src/Directory.Build.props`), its declaration rules as errors | Every public API change shows up in the PR's diff; a warning could be missed |
| 2 | 0.9's whole surface starts in `PublicAPI.Shipped.txt`; `PublicAPI.Unshipped.txt` starts empty | 0.9.0 is the first release with the files, and the surface is final. The breaks since 0.8.1 are recorded by the other guard |
| 3 | Package validation against the last release (0.8.1), run by `dotnet pack`, so by CI's existing pack step and the release workflow | It compares with what users actually have, including binary breaks the files don't explain (a new optional parameter, a sealed class) |
| 4 | Intended breaks are in one `CompatibilitySuppressions.xml` per project, grouped under comments naming the issue and the reason | Suppressions without a reason can't be reviewed |
| 5 | The baseline moves by hand, in a `chore:` PR after each release | The new version must be on NuGet before it can be a baseline, so the release PR itself can't move it |

## Verification

- A public type added without declaring it fails the build (RS0016).
- Packing without the suppressions fails with the 42 breaks since 0.8.1; with them it passes.

## Deviations

None.
