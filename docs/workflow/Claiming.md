# Claiming and publishing work

How to choose, claim, publish and clean up an issue, how roadmaps work, and the
labels.

## Choosing and claiming work

Several sessions share this machine and repository. `tools/agent/issue.py`,
configured by `tools/agent/flow.json`, claims, publishes and cleans up an
issue's work (`issue.py <command> --help` says what a command does). The main
checkout can be behind, so run origin's copy. `claim` makes the issue's
directory `/tmp/dotnetpackaging-<issue>-<name>` (`$TMP`) afresh with origin's
`issue.py` and `flow.json` and prints it. Before a claim, copy both files into
a directory of your own (in Claude Code, a `mktemp -d -p` directory in the
scratchpad):

```bash
git fetch -q origin
git show origin/master:tools/agent/issue.py > <dir>/issue.py
git show origin/master:tools/agent/flow.json > <dir>/flow.json
python3 <dir>/issue.py claim <issue> <name>
```

When GitHub cannot be reached, claim by hand:

1. Skip any issue labelled `agent:claimed`, or with a worktree or branch of
   its number (`git fetch --prune`, `git worktree list`, `git branch -a`).
2. Label the issue `agent:claimed` and comment with the branch and worktree.
   Abandoned work loses its label, worktree, branches and `$TMP` via
   `issue.py cleanup <issue> --release` (add `--met <file>` when
   `master` already meets the issue).
3. Work in `.claude/worktrees/<issue>-<name>` on `agent/<issue>-<name>`, from
   a freshly fetched `origin/master`. Never edit, move or remove another
   session's worktree or branch.

Priority decides: `priority:high`, then `medium`, then `low`; within one
priority, bugs before features. Within a `roadmap`, follow its order, which
wins over bugs before features. An issue labelled `later` is parked by the
owner: do not start it unless asked. Every new issue gets a `priority:*`
label, or `later` when parked. Record dependencies with `python3
$TMP/issue.py block <n> --by <blocker>` (adding `--note-file <file>` when the
issue needs something specific from the blocker).

## Publication

Run `issue.py publish --title <title> --body-file <file>` inside the worktree
on committed work (pass `--meets <n> <note file>` for any open blocked issue
whose acceptance the change's tests satisfy). It merges `origin/master`,
runs the merge gate (`flow.json`'s `gate`, one at a time on the machine; none
when a gate already passed on the same code), pushes, adds the net production
lines to the PR body, squash-merges, and closes the issue. Never merge by hand.

Once no subagent works in the worktree, run `issue.py cleanup <issue>` from
outside the worktree to remove the worktree, branches and `$TMP`, and
fast-forward the main checkout.

- An issue with tests (documentation alone has none), a passing gate and a
  clean independent review is merged without asking again. The review is
  defect-first, by a `dotnetpackaging-reviewer` without the author's context.
- Never run `git config` in a worktree: it writes the configuration every
  checkout shares. Pass one-off settings with `git -c`.
- Update the parent roadmap before `cleanup`, which removes `$TMP` and its
  `issue.py`.

## Batch

`python3 tools/agent/batch.py` runs `/issue` over the backlog (`--max <n>`,
6 by default), a roadmap (`--roadmap <n>`) or named issues (`--issues
<n>...`), in up to two lanes (`--lanes 1|2`), each issue in a fresh headless
session (`claude -p`, without auto-memory) on Opus, or on Fable when it is
labelled `model:fable`. A `dotnetpackaging-scout` picks each issue among those
`issue.py pick` prints. In a roadmap run, a lane that finds no free
sub-issue carries a backlog issue meanwhile, unless the run has
`--no-backlog`. Backlog runs skip non-bug `layer:workflow` issues, which run
through `--roadmap` or `--issues`.

Start it from the main checkout on `master`, in a terminal: it blocks for
the whole run, logs to stderr and prints the result as JSON, with
`resumable`, the sessions to resume by hand. It supervises each session (2
hours at most, ended when its transcripts stay unchanged for 20 minutes the
machine is awake, resumed once when it ends without its result) and checks
GitHub for a merge the session did not report. Every 8 merges (counting
those earlier runs left unread, which `issue.py carry` hands over), at the
end of the run when 4 or more are unread, and at once after an alarm on the
run's trajectory (a chain of issues opened by issues, more than 0.7 new
issues per merge, a roadmap that does not shrink), a design review on the
other model reads the merged pull requests and may file root-cause issues,
block symptom issues on them, or stop the run for an owner's decision; an
alarm holds the lanes until its review returns. It needs the allow rule
`Bash(claude -p:*)` in the main checkout's `.claude/settings.local.json`,
which stays out of the versioned settings, so sessions in worktrees cannot
start sessions unasked.

## Roadmaps

A roadmap is an issue labelled `roadmap` whose body holds its goal and its
done condition: each line of the done condition is a command with its bound
(a test filter with a minimum count of passing tests, a benchmark with a
threshold, a search that finds nothing); "every sub-issue is closed" is not a
line of it. The owner decides the done condition.

- Its sub-issues are its GitHub sub-issues, and their native order is the
  roadmap's order. An issue belongs to one roadmap; what it waits for in
  another is a `blocked_by` link. Read the roadmap's body, its sub-issues,
  and its state comment with the comments updated since, which `python3
  $TMP/issue.py roadmap-state <roadmap>` prints.
- The next sub-issue is the first open one, by priority and then the
  roadmap's order, that has no open blocker. Skip a sub-issue another
  session holds and what it blocks. At most `roadmap_claims` (`flow.json`)
  sub-issues of a roadmap are claimed at once: `claim` refuses more (exit 3).
- An issue joins the roadmap when the done condition does not hold without
  it (a part of a split sub-issue, or a follow-up that "Reporting" files),
  when it is a regression the roadmap's work introduced, or when the owner
  asks; its comment names the line of the done condition it serves. Add it
  with `python3 $TMP/issue.py roadmap-add <roadmap> <issue> --after <m>`,
  never by hand; a part of a split goes right after the sub-issue it came
  from, with that sub-issue's priority. Other follow-ups stay outside.
- After each merge or split of a sub-issue, update the state comment with
  `roadmap-state <roadmap> --body-file <file>` (writing the full updated body
  to a new file first; over 3000 bytes is refused). Keep only what neither
  the code nor GitHub holds: owner decisions not yet in the body, measured
  pitfalls, what a later sub-issue now owns, and whether the closing check
  ran.
- When every sub-issue is closed and the state comment does not say the
  closing check ran, brief a `dotnetpackaging-scout` with the merged pull requests
  to list internal paths they added that duplicate another, that nothing
  uses any more, or that "Mechanisms" calls a defect. Add a sub-issue for
  each; otherwise run the done condition's commands and close the roadmap if
  they hold.

## Labels

`agent:claimed`, `roadmap`, `later`, `bug`, `enhancement`, `documentation`,
`model:fable`, `layer:workflow` and `priority:high|medium|low`; `python3
tools/agent/issue.py labels` creates the missing ones.

`model:fable` makes `batch.py` run the issue's `/issue` session and its
reviewer on Fable instead of Opus. The owner, a coordinating session, or an
agent filing or splitting an issue applies it when the issue's own work is a
mechanism's redesign, a public API or semantics decision, or the next issue
of a chain a `batch.py` alarm names. `layer:workflow` marks work on the
agents' environment.
