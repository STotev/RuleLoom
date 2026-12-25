# Executing a PRD

Example delegation for the main session acting as coordinator

> Execute PRD #190 from main through review-ready PRs. Use isolated implementers and independent
> reviewers. Keep at most two implementations active and two PRs awaiting me. I'll merge.

For one issue use the same procedure with a queue of one. Use GitHub issues, comments, branches,
PRs and CI as durable state. On resume also read the review handoff below. No background service is installed.

## Coordinator

1. Establish the base, scope, decision authority and delivery mode. Review is read-only. Plan produces a
   proposal. Implement allows local edits and checks. Commit adds local commits. PR adds push and PR
   creation or updates. Issue filing and edits require their own delegation. Never infer permission
   to merge, release or change repository settings.
2. Check active branches, PRs and owners to avoid duplicate work. Compare native and textual blockers
   with actual behavior on the intended base. A closed issue alone proves little. Investigate discrepancies.
   Default to current origin/main. Avoid stacked branches unless explicitly requested.
3. Pick ready outcomes that touch different contracts and files. Include shared tests, package files and
   docs in the overlap check. Serialize likely conflicts. Default to two simultaneous implementations
   and reserve a review slot for each so at most two PRs await the maintainer. Prepare decisions or
   review existing work while blocked.
4. The coordinator prepares or reuses one isolated worktree per deliverable. Pass its path, branch,
   base SHA, issue, delivery limit, criteria, exclusions
   and open decisions. Assign one owner per worktree. Inspect existing work before resuming. Keep publishing
   with the coordinator unless delegated. A prepared separate checkout works when worktrees are unavailable.
5. Apply the review loop below. Check CI against the published head. Investigate failures, verify fixes
   and repeat review on changed behavior. Refresh the queue after each completion or merge. Start the
   next ready item without a new prompt while the session is running. Recheck the base before publication.
   Integrate upstream changes only within the assigned branch and repeat affected checks.
6. When no work can advance, give a short handoff with PRs, head revisions, pending checks, blocked
   decisions and next eligible issues. Resume from GitHub after a session ends. Never promise monitoring
   after exit. Batch roadmap updates to avoid competing edits.

## Implementer

- Verify checkout path, branch, status and base against the assignment before editing. Report mismatches.
  Read AGENTS.md once, the issue and relevant comments, decisions, code and tests. Verify readiness.
  For a planned phase find or write `docs/specs/YYYY-MM-DD-<topic>-design.md` before implementation.
  Link the issue, state behavior, boundaries, compatibility and verification. A settled AFK design can proceed.
  For HITL resolve the named decision with the maintainer before dependent changes. Continue other work.
- Resolve ordinary details locally. If requirements conflict, present evidence, impact, options and a
  recommendation. Never weaken criteria or silently change an ADR. Record material agreed changes and
  rationale under Deviations before merge (or None). Update the issue when authorized, otherwise hand
  the proposed update to the coordinator. Keep unrelated defects separate.
- Reproduce defects first where practical. Implement and test in small increments. Check relevant consumers,
  negative cases and migration. Update affected docs. Inspect the complete diff including untracked files
  for accidental API changes, dependencies, weakened tests, suppressions, scope creep and unnecessary code.
- Confirm focused filters executed the intended tests. For code, verify the final state with CI-equivalent
  commands. Use the last command for package or API impact.

```sh
dotnet restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build
dotnet pack --configuration Release --no-build --output ./artifacts
```

Run affected samples for changed scenarios. For prose check examples, links and claims against the implementation.
Distinguish baseline failures from regressions. Return criteria evidence, diff location, checks run, gaps,
risks and deviations. Never claim success on unexecuted checks.

## Independent review and delivery

1. Use a fresh read-only reviewer for substantive changes. Provide the original requirements, decisions,
   base and complete candidate including untracked files. Withhold the author's rationale initially.
   If a second agent is unavailable, report independent review pending and seek a separate review.
2. Reviewer independently reconstructs expectations. Check each criterion, failure paths, tests,
   compatibility, architecture and unnecessary complexity. For relevant changes compare validation with
   execution, CLR with JSON, initial with scheduled execution and same-name events across scopes.
   Report severity, file and line, concrete trigger, impact and a proposed check. Separate blockers
   from optional improvements. State residual risks even when there are no findings.
3. Implementer evaluates evidence and fixes confirmed defects. Reverify and have the reviewer inspect
   revisions. Limit automatic remediation to two rounds. Escalate unresolved material disagreements.
   Keep unresolved work marked pending. After each round record reviewed SHA (or local diff identifier),
   cumulative attempt count and outstanding findings in the authorized PR or a local handoff under the
   worktree git directory (`git rev-parse --absolute-git-dir`, file `phase-review.md`). If unavailable, use a private writable
   file outside the tracked tree and include its path in the handoff. If local persistence is unavailable,
   return the record to the coordinator. Resume from that count. Transfer local notes into the review brief before retiring the checkout.
4. In PR mode use the repository template. Give the maintainer a short review brief with the riskiest
   files and why, contract changes, criterion evidence, review findings and resolution, remaining risks
   and local vs CI status. Update an existing PR when resuming. Leave merging to the maintainer.
