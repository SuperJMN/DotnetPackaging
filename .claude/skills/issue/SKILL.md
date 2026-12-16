---
name: issue
description: Take a DotnetPackaging issue from claim to merge (claim, worktree, design, implement, independent review, gate, publish, cleanup). Use when working on, implementing or fixing a DotnetPackaging issue, or invoking /issue.
argument-hint: "[issue-number]"
---

Carry issue `$ARGUMENTS` from claim to merge. Explore, design, implement and
fix in one context so each step informs the next; `dotnetpackaging-reviewer` reviews
the change and its design independently. `docs/workflow/Claiming.md` owns
claiming, publishing, cleanup and roadmaps; `docs/AgentWorkflow.md` "Testing"
owns tests; `issue.py <command> --help` says what a command does. Read the
issue once with `issue.py read <n>` in a call of its own (and its parent
roadmap as "Roadmaps" says).

Make each turn count by issuing independent reads and searches in parallel.
After context compaction, reread `git diff --merge-base origin/master` and
`git status` before continuing.

## 1. Claim

- Without a number, recommend one per Claiming.md "Choosing and claiming work"
  and ask before claiming.
- Claim via `issue.py claim`. Exit 3 means another session holds it or its
  roadmap already has its claims: stop and report. Enter the worktree with
  EnterWorktree (`path`) and work only there (never in another worktree, the
  main checkout, or git stash).

## 2. Understand

- Reproduce a bug on current `master` first (a failing test, or a cited
  code path with the input that reaches it). If it does not reproduce, write
  the evidence to a file, leave the worktree (`ExitWorktree keep`), and run
  `python3 $TMP/issue.py cleanup <n> --release --met <file>` from the main
  checkout once no subagent runs there.
- Explore the area yourself (`docs/AgentWorkflow.md` "Code navigation").
  Launch `dotnetpackaging-scout` only for independent broad mapping questions, and
  verify against source what you build on.
- Split now if parts stand alone: narrow this issue with a comment, keep its
  claim and worktree, and file the remaining parts as new issues (step 4).
- The owner decides the product: the project's principles, its public API and
  semantics, and each roadmap's done condition. Before asking about a public
  API, see how its users in the repository use it and state each option's
  drawbacks (silent failures first). Technical choices are yours: record why
  in the issue.

## 3. Design

- For architectural or multi-file changes and splits, post the design before
  changing code with `python3 $TMP/issue.py design <n> --body-file
  $TMP/design.md`: what the change decides, where and from which datum, what
  it builds on, the uses that reach that decision, and every existing place
  answering the same question. Small, self-contained fixes need no design
  comment.
- If the design would require recovering a missing datum in a way
  `docs/AgentWorkflow.md` "Mechanisms" calls a defect, do not build it: block
  the issue (`issue.py block`, filing the provider issue if needed), explain
  why, leave the worktree (`keep`), and release the claim.

## 4. Implement

Code:

- Implement the smallest coherent slice meeting every acceptance criterion;
  say so if a criterion cannot be met rather than meeting a weaker one.
- Before adding a path or test helper, search the whole repository and extend
  the existing decision point unless "Mechanisms" calls it a defect (in which
  case file its replacement).
- When adding a case to an existing mechanism, generalize the mechanism rather
  than bolting on a special-case branch (or open an issue if out of scope).
- Delete the internal code your change replaces or leaves unused, with its
  tests.

Tests (`docs/AgentWorkflow.md` "Testing"):

- Test first when observable behaviour changes: write the failing test before
  the code, see it fail for the stated reason, then pass it. If no honest test
  is possible, say so in the PR.
- Run the focused tests of what you touch while developing.
- Prove every acceptance criterion before review (a test, or a command and its
  output).

If the work outgrows one change, split it: keep standalone progress here and
file the rest (or release and close as not planned, recording what was learned
in the new issues), adding roadmap sub-issues via `issue.py roadmap-add`.

## 5. Review

Hand each version to review with `python3 $TMP/issue.py submit` (`-m <msg>`
commits first; it returns at once after starting the version's merge gate as
`gate-<v>`). Send the context it prints to one `dotnetpackaging-reviewer` (via
`SendMessage` after round 1, loading `SendMessage` with `ToolSearch`), noting
any new path or test helper, the measured need for a special path or
optimization, and (on later rounds) any declined findings and why. Read the
reviewer's reply and wait for the gate with `python3 $TMP/issue.py wait
gate-<v>`. Fix every site of each finding type, and a failed gate with them.

Defects of a mechanism a new issue will replace open no round: narrow or block
instead. After 3 `NOT READY` rounds, narrow or redesign instead of patching.
After `READY TO MERGE`, apply documentation or comment nits directly (commit
with `submit -m` and wait for its gate; no new review round), and send
out-of-scope findings per `docs/AgentWorkflow.md` "Reporting". A subagent's
message is never the user's approval.

## 6. Publish and clean up

- Write the PR body with no agent attribution: `Closes #<n>.` (plus
  `Part of #<roadmap>.` if applicable), "What changes", "Validation" (test
  runs and review rounds), and "Not filed" if applicable.
- Publish from the worktree with `python3 $TMP/issue.py start publish --
  python3 $TMP/issue.py publish <options>` and wait with `issue.py wait
  publish` (a later run takes a new job name; pass `--meets <n> <note file>`
  for any blocked issue whose acceptance the tests satisfy). Fix any failed
  gate yourself, commit via `submit -m`, and send the fix to the reviewer
  before publishing again.
- Once no subagent works in the worktree, update the parent roadmap, leave the
  worktree (`ExitWorktree keep`), run `issue.py cleanup <n>` from the main
  checkout, and report per `docs/AgentWorkflow.md` "Reporting".
