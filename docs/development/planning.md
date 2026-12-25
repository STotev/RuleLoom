# Planning a RuleLoom release

Use this procedure for `write-a-prd` and `prd-to-issues` in this repository. A single maintainer can
delegate the whole release. Check existing issues and PRs before creating anything. Draft locally when
publication is outside the assignment. Never publish sensitive reports.

## Write the PRD

Start from the user problem, roadmap, relevant decisions and actual code. Reuse settled answers.
Ask only about consequential gaps that affect the outcome. Where design can wait, name the checkpoint
on the affected issue and continue planning. Avoid exhaustive stories and premature API design.

Create one enhancement issue. Include the problem, users, a representative end-to-end scenario,
observable success criteria, constraints, verification and exclusions. Distinguish accepted decisions
from proposals. Link durable rationale. Keep implementation details in phase specs.

## Split by reviewable outcome

Start with one deliverable. Split when a result can be accepted or reverted independently, has a distinct
decision or risk, or would make review unmanageable. Keep implementation steps, tests, registration and
usage docs with the behavior they complete. If two issues would repeatedly edit the same contract and
neither works alone, combine them. Avoid splitting merely to get more AFK work.

For example, ship a working PostgreSQL store with atomic snapshots, setup and integration tests together.
Publishing can use the in-memory store, so PostgreSQL is no prerequisite. Check predicted overlap in
solution, package, API and guide files separately from dependencies.

Present outcomes, dependencies and decision points together. Proceed when planning and filing are delegated.
Otherwise return the draft. Create each issue with label `prd-phase` in dependency order.

```markdown
Parent PRD: #N

## Goal
Who can do what after this merges?

## Autonomy and design
AFK or HITL, exact open decision, settled constraints, expected affected areas and relevant links.

## Acceptance criteria
- [ ] Observable outcome, including how to verify it
- [ ] Relevant failure, compatibility or migration case

## Out of scope
Explicit exclusions.

## Blocked by
None or prerequisite issue numbers and the capability each supplies.
```

AFK means implementation decisions are settled sufficiently for autonomous work. HITL names the
maintainer decision needed before dependent work. Neither grants merge or publication permission.

## Synchronize GitHub

Keep the textual links above. Also POST to `/repos/{owner}/{repo}/issues/{parent}/sub_issues`
with `sub_issue_id` set to the child's internal numeric ID. For each dependency POST to
`/repos/{owner}/{repo}/issues/{child}/dependencies/blocked_by` with `issue_id` set to the
prerequisite's internal ID. URL placeholders use issue numbers. Read both relationships back.
On retry reuse existing issues and add only missing links. Report partial access or discrepancies.
The coordinator updates the roadmap together for the batch, including later scope or completion changes.
