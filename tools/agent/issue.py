#!/usr/bin/env python3
"""Read an issue; claim, submit, gate, publish and clean up the work on it; add issues to a roadmap, read and write a
roadmap's state comment, write an issue's design comment, record what blocks an issue and leave a finding on another
open issue, as docs/workflow/Claiming.md says. tools/agent/flow.json, beside this file, configures it for the
repository: its name, the default branch and the merge gate.

Run the copy on origin's default branch, because the main checkout can be behind: only cleanup moves it, and only when
it is clean on that branch. claim copies it, with flow.json, into the issue's directory /tmp/<slug>-<issue>-<name>
($TMP below) and prints that directory; run the copy from the checkout or worktree you work in. Its GitHub commands
(read, design, roadmap-add, roadmap-state, block, note) also run from the issue's directory. Before a claim, copy both
files into a directory of your own:

  git fetch -q origin
  git show origin/<branch>:tools/agent/issue.py > $TMP/issue.py
  git show origin/<branch>:tools/agent/flow.json > $TMP/flow.json
  python3 $TMP/issue.py claim 1298 bank-crossing
  python3 $TMP/issue.py submit -m "Fix ..."
  python3 $TMP/issue.py submit
  python3 $TMP/issue.py wait gate-1
  python3 $TMP/issue.py start publish -- python3 $TMP/issue.py publish --title "..." --body-file pr.md
  python3 $TMP/issue.py wait publish
  python3 $TMP/issue.py cleanup 1298
  python3 $TMP/issue.py cleanup 1298 --release [--met $TMP/met.md]
  python3 $TMP/issue.py roadmap-add 1354 1570 --after 1562
  python3 $TMP/issue.py roadmap-state 1354 [--body-file state.md]
  python3 $TMP/issue.py block 1570 --by 1562 [--note-file needs.md]
  python3 $TMP/issue.py read 1570 [--comments 3 4]
  python3 $TMP/issue.py design 1570 --body-file $TMP/design.md
  python3 $TMP/issue.py note 1629 --from 1570 --body-file finding.md
  python3 tools/agent/issue.py pick --roadmap 1354 --exclude 1562 --running 1570
  python3 tools/agent/issue.py carry
  python3 tools/agent/issue.py labels

Each command's --help says what it does, where it runs and what it refuses.

Exit codes: 0 done, 1 the gate or a git or gh step failed or is owed, 2 bad usage or a precondition does not hold (the
message says which), 3 the work is taken (another session holds the issue, or its roadmap already has its claims), 4
merging the default branch conflicts, 124 a wait ran out: run the command again.
"""

from __future__ import annotations

import sys

# Run as a script, issue.py sits in $TMP among the session's own scripts: drop its directory from the import path, as
# `python3 -P` does, so a file there named like a module cannot load in that module's place.
if __name__ == "__main__" and not sys.flags.safe_path:
    del sys.path[0]

import argparse
import contextlib
import fcntl
import json
import os
import re
import shutil
import signal
import subprocess
import tempfile
import textwrap
import time
import uuid
from collections.abc import Sequence
from dataclasses import dataclass
from datetime import datetime
from pathlib import Path

ACCOUNTS = {
    "claim": """\
claim, from any checkout, checks that the work is free and starts it:
- the issue must be open, without agent:claimed, and with no worktree or branch of its number on this machine or on
  origin, except work a released claim kept (below) (exit 3 otherwise);
- when its parent is a roadmap, fewer than roadmap_claims (flow.json, 2 by default) of the roadmap's open sub-issues
  may be labelled agent:claimed (exit 3 otherwise);
- it makes the issue's directory /tmp/<slug>-<issue>-<name> afresh with origin's copies of issue.py and flow.json and,
  in the file repository, the GitHub repository, so that the copy's gh calls need no checkout, and prints it;
- it labels the issue agent:claimed, comments with the branch (first line <!-- claim -->), and creates the worktree
  .claude/worktrees/<issue>-<name> on agent/<issue>-<name> from a freshly fetched origin default branch;
- work a released claim kept (cleanup --release) is the issue's one agent branch, with no session in its worktree,
  when the last of the issue's claim and release comments is a release: claim takes it up, keeps its branch and name,
  and merges the default branch into it when that merges cleanly.
A machine-wide lock keeps two sessions from claiming at the same time.
""",
    "pick": """\
pick, from any checkout, prints what a batch pick chooses from, as one JSON object on one line, read from GitHub's
labels, dependencies and sub-issue lists and git's worktrees and branches, never from an issue's text:
- at: the epoch seconds;
- room: whether the machine has more than room_memory_gb (flow.json, 4 by default) of memory available;
- scope: its name and, with --roadmap, the roadmap's open sub-issues, how many of them a running Claude Code session
  works on outside --running (held), and whether it is done (none open);
- candidates: the first five free issues of the scope, in order, with number, title, labels and roadmap (0 for none),
  and more, how many follow. An issue is left out when it is labelled later, is claimed (agent:claimed, or work that
  is not kept by a release), has an open blocker, or is named in --exclude or --running; a roadmap is never a
  candidate. left_out counts them by reason. The default scope is the backlog: the issues outside every open roadmap
  and, of each open roadmap, the sub-issue it would give next, ordered by priority (high, medium, low, none), then
  bugs first, then the older first, without flow work (layer:workflow and not bug); --outside drops one roadmap's
  sub-issues. With --roadmap, that roadmap's free sub-issues by priority, then its order. With --issues, the free
  ones among those, flow work included. A roadmap that already has its claims gives none;
- busy: each open issue's worktree outside --running, whether a session works in it, and the files it changes.
""",
    "submit": """\
submit, in an issue's worktree, hands the version at HEAD to review: with -m it first commits the whole tree (git add
--all). HEAD must have commits on top of the default branch and merge with it (exit 4 otherwise, naming the paths:
merge it and commit the merge with submit -m). It starts the version's merge gate as the job gate-<v>, stopping an
earlier gate of the issue that still runs, and prints, without waiting, the context to send to the reviewer and the
reviewer's session id. With HEAD unchanged since the last version, it prints that version's gate status instead
(exit 1 when the gate failed), unless the gate died without an exit code, which it starts again. Its record is
submit.json in the issue's directory.
""",
    "gate": """\
gate <commit>, run inside the issue's worktree as submit's job gate-<v>, runs the merge gate on the commit merged
with the origin default branch, as publish would test it. It exits 4 when that merge conflicts.
""",
    "publish": """\
publish, run inside the issue's worktree on committed work, refuses while HEAD holds commits since submit's last
version (merges of the default branch aside) or that version's gate job runs or failed. It merges the origin default
branch into the branch when it moved (a conflict exits 4), runs the merge gate on that final code (flow.json's gate, in a
detached checkout of its own, under a machine-wide lock; none when a gate already passed on the same tree and default
branch), pushes, opens or reuses the pull request (its body gets the production lines), squash-merges exactly the
tested commit, closes the issue and removes agent:claimed. While GitHub has not merged yet and the pull request can
merge, it tries again for about 15 minutes; then run it again later, never merge by hand.
With --meets <issue> <note file>, once per issue, it also closes an open issue that the branch's issue blocks and
whose acceptance the change's tests hold, leaving the note on it.
""",
    "lines": """\
lines prints the production lines (flow.json's production paths and extensions, outside test directories) that this
worktree adds and removes against its merge base with the default branch; publish adds that line to the pull request.
""",
    "cleanup": """\
cleanup, run from outside the worktree, removes the worktree, the local and remote branch, agent:claimed and the
issue's directory once a merged pull request contains both branch tips and the worktree has no uncommitted change.
With --release, the session that holds the issue lets it go unmerged (blocked, not reproduced, split): it also accepts
tips the default branch already contains, and when the worktree or a tip holds work it keeps them, removes
agent:claimed and comments on the issue (first line <!-- release -->) with what it kept, so that a later claim takes
it up. With --met <file> too, it first closes the issue as completed with that file, the evidence, as its comment.
After a removal it fast-forwards the main checkout's default branch when it is checked out and clean.
""",
    "roadmap-add": """\
roadmap-add makes an issue a sub-issue of a roadmap and moves it right after another of its sub-issues in GitHub's
native order, which is the roadmap's order. It refuses before writing when --after is not a sub-issue of the
roadmap or the issue has another parent.
""",
    "roadmap-state": """\
roadmap-state prints a roadmap's state comment (first line <!-- roadmap-state -->) and the comments updated since.
With --body-file it writes the file as that comment, creating it or replacing the oldest and deleting the others; a
body over 3000 bytes is refused.
""",
    "design": """\
design writes the body file as the issue's design comment (first line <!-- design -->): it creates it, or replaces
its body.
""",
    "read": """\
read prints an issue in one call: a header (title, state, labels, parent), its body and its comments, numbered K/N
oldest first. Over 25000 bytes the older comments go by their first line, with the command that prints them whole
(--comments K ...).
""",
    "block": """\
block records the GitHub dependency "issue is blocked by blocker". With --note-file it also leaves the file on the
blocker, as note does.
""",
    "note": """\
note leaves a finding that belongs to another open issue on it, as one comment that starts "From #<source>:".
""",
    "start": """\
start, in an issue's worktree, runs a command detached from the call that starts it, as a job of the issue: its
output goes to jobs/<name>/log in the issue's directory and its exit code to jobs/<name>/exit. The command follows
`--`. A name is used once per issue.
""",
    "wait": """\
wait returns when the named job ends, printing the log's last lines and `<name> exited with <code>`, and returns the
job's code. After --seconds with the job still running it exits 124: run it again. Run it as a Bash call with a
timeout of 600000.
""",
    "carry": """\
carry, from any checkout, prints as one JSON object (token, merges) the merges of earlier batch runs that no design
review read and that no take of the last 72 hours holds, and records this take. batch.py runs it at its start; the
run records it writes in .git/<slug>-batch-results/ settle the take.
""",
    "labels": """\
labels creates the labels the flow uses that the repository lacks.
""",
    "enter-check": """\
enter-check is EnterWorktree's PreToolUse hook (.claude/settings.json): it stops a call to enter the directory the
shell is already in, which EnterWorktree would refuse, and says to cd to the main checkout first.
""",
}

CONFIG_FILE = "flow.json"
CONFIG_PATH = "tools/agent/flow.json"
SCRIPT_PATH = "tools/agent/issue.py"
DEFAULTS = {
    "branch": "master",
    "gate_env": {},
    "production": {"paths": ["src"], "extensions": []},
    "test_pattern": r"(^|/)[^/]*Test(s|ing|Support|Fixture)[^/]*(/|$)|(^|/)tests?(/|$)",
    "roadmap_claims": 2,
    "room_memory_gb": 4,
}
CLAIM_LABEL = "agent:claimed"
ROADMAP_LABEL = "roadmap"
LATER_LABEL = "later"
BUG_LABEL = "bug"
FLOW_LABEL = "layer:workflow"
FABLE_LABEL = "model:fable"
PRIORITY_LABELS = ("priority:high", "priority:medium", "priority:low")
LABELS = {
    CLAIM_LABEL: ("5319e7", "A session works on this issue"),
    ROADMAP_LABEL: ("0e8a16", "Goal with a done condition; its sub-issues are its order"),
    LATER_LABEL: ("cfd3d7", "Parked by the owner"),
    FLOW_LABEL: ("fbca04", "Work on the agents' environment"),
    FABLE_LABEL: ("d93f0b", "Run its session on Fable"),
    "priority:high": ("b60205", "Do first"),
    "priority:medium": ("e99695", "Do after high"),
    "priority:low": ("f9d0c4", "Do last"),
    BUG_LABEL: ("d73a4a", "Something is not working"),
    "enhancement": ("a2eeef", "New feature or request"),
    "documentation": ("0075ca", "Documentation"),
}
WORKTREES = Path(".claude/worktrees")
BRANCH_PREFIX = "agent/"
NAME = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")
ISSUE_BRANCH = re.compile(r"agent/(\d+)-")
ISSUE_DIRECTORIES = Path("/tmp")
REPOSITORY_FILE = "repository"
JOB_NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*")
WAIT_SECONDS = 540
POLL_SECONDS = 1
STOP_GRACE = 30
LOG_TAIL_LINES = 40
PROC = Path("/proc")
SESSION_COMMAND = "claude"
STATE_MARKER = "<!-- roadmap-state -->"
DESIGN_MARKER = "<!-- design -->"
CLAIM_MARKER = "<!-- claim -->"
RELEASE_MARKER = "<!-- release -->"
STATE_CAP = 3000
READ_CAP = 25_000
PICK_SHOWN = 5
GITHUB_ATTEMPTS = 5
GITHUB_PAUSE_SECONDS = 20
GATE_ROUNDS = 3
SUBMIT_RECORD = "submit.json"
GATE_RECORD = "gate-passed.json"
GATE_FAILED = "gate-failed.json"
GATE_LOG = "gate.log"
GATE_FAILED_LOG = "gate-failed.log"
MERGE_CONFLICTS = 4
MERGE_TRIES = 30
MERGE_PAUSE_SECONDS = 30
MERGE_BLOCKED = ("BEHIND", "BLOCKED", "DIRTY", "DRAFT")
BATCH_RESULTS = "batch-results"
CARRY_LEDGER = "carry.jsonl"
TAKE_HOURS = 72
OPERATION_MARKERS = ("MERGE_HEAD", "rebase-merge", "rebase-apply", "CHERRY_PICK_HEAD", "REVERT_HEAD", "sequencer")


class Refused(Exception):
    """A precondition does not hold; the message tells the agent what to do."""

    def __init__(self, message: str, code: int = 2) -> None:
        super().__init__(message)
        self.code = code


class Stopped(Exception):
    """A SIGTERM reached a job that cleans up after itself."""


# flow.json


_config: dict | None = None


def config() -> dict:
    """The repository's flow.json: the copy beside this file, else origin's, read from the checkout the command runs in."""
    global _config
    if _config is None:
        beside = Path(__file__).resolve().parent / CONFIG_FILE
        try:
            text = beside.read_text(encoding="utf-8") if beside.is_file() else \
                subprocess.run(["git", "show", f"origin/HEAD:{CONFIG_PATH}"], capture_output=True, text=True, check=True).stdout
        except subprocess.CalledProcessError:
            raise Refused(f"No {CONFIG_FILE} beside {Path(__file__).resolve()} nor on origin: copy {CONFIG_PATH} from origin's default "
                          "branch beside issue.py.") from None
        loaded = json.loads(text)
        missing = [key for key in ("project", "slug", "gate") if not loaded.get(key)]
        if missing:
            raise Refused(f"{CONFIG_FILE} lacks {', '.join(missing)}.")
        _config = {**DEFAULTS, **loaded}
    return _config


def default_branch() -> str:
    return config()["branch"]


def upstream() -> str:
    return f"origin/{default_branch()}"


def lock_path(name: str) -> Path:
    return ISSUE_DIRECTORIES / f"{config()['slug']}-{name}.lock"


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(prog="issue.py", description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)

    def command(name: str, **options) -> argparse.ArgumentParser:
        return commands.add_parser(name, description=ACCOUNTS[name], formatter_class=argparse.RawDescriptionHelpFormatter, **options)

    claim_parser = command("claim", help="claim an issue and create its worktree")
    claim_parser.add_argument("issue", type=int)
    claim_parser.add_argument("name", help="a few lowercase words joined by hyphens, e.g. bank-crossing")
    gate_parser = command("gate", help="submit's job gate-<n>: the merge gate on a commit")
    gate_parser.add_argument("commit")
    publish_parser = command("publish", help="gate, push, open and squash-merge the current branch")
    publish_parser.add_argument("--title", required=True, help="pull request title, in the language of flow.json")
    publish_parser.add_argument("--body-file", required=True, type=Path, help="pull request body")
    publish_parser.add_argument("--meets", nargs=2, action="append", default=[], metavar=("ISSUE", "NOTE"),
                                help="also close this open issue the branch's issue blocks, whose acceptance the change's tests hold")
    cleanup_parser = command("cleanup", help="remove a merged issue's worktree and branches")
    cleanup_parser.add_argument("target", help="issue number or agent/ branch name")
    cleanup_parser.add_argument("--release", action="store_true", help="let the issue go unmerged, keeping work that is not merged")
    cleanup_parser.add_argument("--met", type=Path, metavar="COMMENT", help="with --release: close the issue as met, with this evidence")
    command("lines", help="print the production lines this worktree adds and removes")
    roadmap_parser = command("roadmap-add", help="make an issue a sub-issue of a roadmap, right after another")
    roadmap_parser.add_argument("roadmap", type=int)
    roadmap_parser.add_argument("issue", type=int)
    roadmap_parser.add_argument("--after", required=True, type=int)
    state_parser = command("roadmap-state", help="print or write a roadmap's state comment")
    state_parser.add_argument("roadmap", type=int)
    state_parser.add_argument("--body-file", type=Path)
    read_parser = command("read", help="print an issue's header, body and comments")
    read_parser.add_argument("issue", type=int)
    read_parser.add_argument("--comments", type=int, nargs="+", metavar="K")
    design_parser = command("design", help="write the issue's design comment")
    design_parser.add_argument("issue", type=int)
    design_parser.add_argument("--body-file", required=True, type=Path)
    block_parser = command("block", help="record that an issue is blocked by another")
    block_parser.add_argument("issue", type=int)
    block_parser.add_argument("--by", required=True, type=int, dest="blocker")
    block_parser.add_argument("--note-file", type=Path)
    note_parser = command("note", help="leave a finding on another open issue")
    note_parser.add_argument("issue", type=int)
    note_parser.add_argument("--from", required=True, type=int, dest="source")
    note_parser.add_argument("--body-file", required=True, type=Path)
    pick_parser = command("pick", help="print what a batch pick chooses from")
    pick_scope = pick_parser.add_mutually_exclusive_group()
    pick_scope.add_argument("--roadmap", type=int)
    pick_scope.add_argument("--outside", type=int, metavar="ROADMAP")
    pick_scope.add_argument("--issues", type=int, nargs="+", metavar="N")
    pick_parser.add_argument("--exclude", type=int, nargs="*", default=[], metavar="N")
    pick_parser.add_argument("--running", type=int, nargs="*", default=[], metavar="N")
    command("carry", help="print the merges of earlier batch runs that no design review read, and take them")
    start_parser = command("start", usage="%(prog)s name -- command ...", help="run a command detached, as a job of this issue")
    start_parser.add_argument("name")
    start_parser.add_argument("misplaced", nargs=argparse.REMAINDER, help=argparse.SUPPRESS)
    submit_parser = command("submit", help="commit (with -m), start the version's gate job and print the reviewer context")
    submit_parser.add_argument("-m", "--message", help="commit the whole tree with this message first")
    wait_parser = command("wait", help="wait for a job of this issue to end")
    wait_parser.add_argument("name")
    wait_parser.add_argument("--seconds", type=float, default=WAIT_SECONDS)
    command("labels", help="create the labels the flow uses")
    command("enter-check", help="EnterWorktree's PreToolUse hook")
    # start's job wrapper: run-job <exit file> -- <command>.
    if argv[:1] == ["run-job"] and argv[2:3] == ["--"]:
        return run_job(Path(argv[1]), argv[3:])
    separator = argv.index("--") if argv[:1] == ["start"] and "--" in argv else len(argv)
    args = parser.parse_args(argv[:separator])

    try:
        if args.command == "start":
            return start(Path.cwd(), args.name, [] if args.misplaced else argv[separator + 1:])
        if args.command == "wait":
            return wait(Path.cwd(), args.name, args.seconds)
        if args.command == "submit":
            return submit(Path.cwd(), args.message)
        if args.command == "enter-check":
            return enter_check(hook_input())
        if args.command == "carry":
            return carry(main_checkout(Path.cwd()))
        if args.command == "pick":
            return pick(main_checkout(Path.cwd()), args.roadmap, args.outside, args.issues, args.exclude, args.running)
        if args.command == "claim":
            return claim(main_checkout(Path.cwd()), args.issue, args.name)
        if args.command == "gate":
            return gate(Path.cwd(), args.commit)
        if args.command == "publish":
            if not all(number.isdigit() for number, _ in args.meets):
                publish_parser.error("--meets takes an issue's number and the file with its note")
            return publish(Path.cwd(), args.title, args.body_file, [(int(number), Path(note)) for number, note in args.meets])
        if args.command == "lines":
            print(production_lines(worktree_root(Path.cwd())))
            return 0
        if args.command == "roadmap-add":
            return roadmap_add(Path.cwd(), args.roadmap, args.issue, args.after)
        if args.command == "roadmap-state":
            return roadmap_state(Path.cwd(), args.roadmap, args.body_file)
        if args.command == "read":
            return read(Path.cwd(), args.issue, args.comments)
        if args.command == "design":
            return design(Path.cwd(), args.issue, args.body_file)
        if args.command == "block":
            return block(Path.cwd(), args.issue, args.blocker, args.note_file)
        if args.command == "note":
            return note(Path.cwd(), args.issue, args.source, args.body_file)
        if args.command == "labels":
            return labels(Path.cwd())
        return cleanup(main_checkout(Path.cwd()), args.target, args.release, args.met)
    except Refused as refusal:
        print(refusal, file=sys.stderr)
        return refusal.code
    except subprocess.CalledProcessError as error:
        print(f"`{' '.join(map(str, error.cmd))}` failed: {(error.stderr or '').strip()}", file=sys.stderr)
        return 1


def hook_input() -> dict:
    with contextlib.suppress(ValueError):
        value = json.loads(sys.stdin.read() or "{}")
        return value if isinstance(value, dict) else {}
    return {}


@contextlib.contextmanager
def locked(path: Path, waiting: str):
    """Holds the lock at path, printing `waiting` when it has to wait for the process that holds it."""
    with open(path, "a+") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            print(waiting, flush=True)
            fcntl.flock(lock, fcntl.LOCK_EX)
        yield


def recorded(path: Path) -> dict | None:
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (FileNotFoundError, ValueError):
        return None


def record(path: Path, value: dict) -> None:
    """Writes the record atomically, so a reader never sees half of it."""
    temporary = path.with_name(path.name + ".tmp")
    temporary.write_text(json.dumps(value, indent=1), encoding="utf-8")
    os.replace(temporary, path)


# claim


def claim(root: Path, issue: int, name: str) -> int:
    if not NAME.fullmatch(name):
        raise Refused(f"The name {name!r} must be lowercase words joined by hyphens, e.g. bank-crossing.")
    with locked(lock_path("claim"), "Another claim runs on this machine; waiting for it to end."):
        claim_locked(root, issue, name)
    return 0


def claim_locked(root: Path, issue: int, name: str) -> None:
    branch = f"{BRANCH_PREFIX}{issue}-{name}"
    worktree = root / WORKTREES / f"{issue}-{name}"
    with_retries(lambda: git(root, "fetch", "--quiet", "--prune", "origin"))
    details = json.loads(gh(root, "api", f"repos/{{owner}}/{{repo}}/issues/{issue}"))
    if details["state"] != "open":
        raise Refused(f"#{issue} is {details['state']}.")
    if CLAIM_LABEL in label_names(details):
        raise Refused(f"#{issue} is labelled {CLAIM_LABEL}: another session is on it.", 3)
    machine = list(machine_work(root).values())
    work = [entry for entry in machine if entry.issue == issue]
    kept = released_work(root, issue, work)
    if work and kept is None:
        taken = [item for entry in work for item in (*([str(entry.worktree)] if entry.worktree else []), *entry.refs)]
        raise Refused(f"#{issue} already has work on this machine or on origin: {', '.join(taken)}.", 3)
    if kept is not None:
        branch = kept.branch
        worktree = kept.worktree or root / WORKTREES / branch.removeprefix(BRANCH_PREFIX)
    parent = parent_issue(root, details)
    siblings = [entry for entry in roadmap_claims(listed(root, f"{parent['url']}/sub_issues")) if entry["number"] != issue] \
        if ROADMAP_LABEL in label_names(parent) else []
    if len(siblings) >= config()["roadmap_claims"]:
        names = ", ".join(f"#{entry['number']}" for entry in siblings)
        raise Refused(f"Roadmap #{parent['number']} already has {len(siblings)} claimed sub-issues ({names}); pick another issue "
                      "or wait for one to end.", 3)

    directory = make_issue_directory(root, branch)
    gh(root, "issue", "edit", str(issue), "--add-label", CLAIM_LABEL)
    try:
        if kept is None:
            git(root, "worktree", "add", "--quiet", "--no-track", "-b", branch, str(worktree), upstream())
        elif kept.worktree is None:
            git(root, "worktree", "add", "--quiet", *((str(worktree), branch) if branch in kept.refs
                                                     else ("--no-track", "-b", branch, str(worktree), f"origin/{branch}")))
    except subprocess.CalledProcessError:
        gh(root, "issue", "edit", str(issue), "--remove-label", CLAIM_LABEL)
        raise
    if kept is None or kept.worktree is None:
        try:
            init_submodules(root, worktree)
        except subprocess.CalledProcessError as error:
            print(f"The submodules could not be checked out ({error.stderr.strip()}); run `git submodule update --init --recursive` "
                  "in the worktree.", file=sys.stderr)
    taking_up = ", taking up the work kept at its release" if kept is not None else ""
    gh(root, "issue", "comment", str(issue), "--body",
       f"{CLAIM_MARKER}\nClaimed: branch `{branch}`, worktree `{in_checkout(root, worktree)}`{taking_up}.")
    print(f"Claimed #{issue}: {details['title']}")
    print(f"Worktree: {worktree}")
    print(f"Branch:   {branch}")
    print(f"Directory: {directory} (holds origin's issue.py and flow.json; cleanup removes it)")
    if kept is not None:
        print(take_up(worktree, branch))


def released_work(root: Path, issue: int, work: Sequence[Work]) -> Work | None:
    """The work a released claim kept: the issue's one agent branch, with no session in its worktree, when the last of its
    claim and release comments is a release."""
    if len(work) != 1 or work[0].session:
        return None
    history = [comment["body"] for comment in listed(root, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments")
               if is_marked(comment["body"], CLAIM_MARKER) or is_marked(comment["body"], RELEASE_MARKER)]
    return work[0] if history and is_marked(history[-1], RELEASE_MARKER) else None


def take_up(worktree: Path, branch: str) -> str:
    commits = git(worktree, "log", "--oneline", f"{upstream()}..HEAD")
    said = [f"Took up the work kept on {branch}: " + (f"its commits since {upstream()} are\n{textwrap.indent(commits, '  ')}"
                                                     if commits else f"it has no commit since {upstream()}.")]
    if git(worktree, "status", "--porcelain"):
        said.append(f"Its worktree has uncommitted changes, so {upstream()} was not merged: commit them first, then merge it.")
        return "\n".join(said)
    try:
        tree, _ = merge_with_master(worktree, git(worktree, "rev-parse", "HEAD"), "submit")
    except Refused as refusal:
        if refusal.code != MERGE_CONFLICTS:
            raise
        said.append(str(refusal))
        return "\n".join(said)
    if tree is None:
        said.append(f"It already contains {upstream()}.")
    else:
        git(worktree, "merge", "--quiet", "--no-edit", upstream())
        said.append(f"Merged {upstream()} into it.")
    return "\n".join(said)


def make_issue_directory(root: Path, branch: str) -> Path:
    """Makes the issue's directory afresh with origin's issue.py and flow.json and the repository gh resolves."""
    directory = issue_directory(branch)
    if directory.exists():
        stop_jobs(directory)
        shutil.rmtree(directory)
    directory.mkdir(parents=True)
    (directory / "issue.py").write_text(git(root, "show", f"{upstream()}:{SCRIPT_PATH}") + "\n")
    try:
        flow = git(root, "show", f"{upstream()}:{CONFIG_PATH}")
    except subprocess.CalledProcessError:
        flow = json.dumps(config(), indent=2)
    (directory / CONFIG_FILE).write_text(flow + "\n")
    (directory / REPOSITORY_FILE).write_text(gh(root, "repo", "view", "--json", "nameWithOwner", "--jq", ".nameWithOwner") + "\n")
    return directory


def roadmap_claims(sub_issues: list[dict]) -> list[dict]:
    return [entry for entry in sub_issues if entry["state"] == "open" and CLAIM_LABEL in label_names(entry)]


@dataclass
class Work:
    """One agent branch on this machine or on origin: its issue, its refs, its worktree and whether a session works there."""
    branch: str
    issue: int | None
    refs: list[str]
    worktree: Path | None = None
    session: bool = False


def machine_work(root: Path) -> dict[str, Work]:
    work: dict[str, Work] = {}
    for ref in git(root, "branch", "--all", "--format=%(refname:short)").splitlines():
        branch = ref.removeprefix("origin/")
        if branch.startswith(BRANCH_PREFIX):
            work.setdefault(branch, Work(branch, issue_of(branch), [])).refs.append(ref)
    directories = session_directories()
    path = None
    for line in git(root, "worktree", "list", "--porcelain").splitlines():
        if line.startswith("worktree "):
            path = Path(line.removeprefix("worktree "))
        elif (entry := work.get(line.removeprefix("branch refs/heads/"))) is not None:
            entry.worktree = path
            entry.session = any(path == directory or path in directory.parents for directory in directories)
    return work


def session_pids() -> list[int]:
    """The processes of the Claude Code sessions running on this machine."""
    found = []
    for entry in PROC.iterdir():
        with contextlib.suppress(OSError):
            if entry.name.isdigit() and (entry / "comm").read_text().strip() == SESSION_COMMAND:
                found.append(int(entry.name))
    return found


def session_directories() -> list[Path]:
    directories = []
    for pid in session_pids():
        with contextlib.suppress(OSError):
            directories.append(Path(os.readlink(PROC / str(pid) / "cwd")))
    return directories


# publish and the gate


def publish(worktree: Path, title: str, body_file: Path, meets: Sequence[tuple[int, Path]] = ()) -> int:
    with locked(lock_path("publish"), "Another publish runs on this machine; waiting for it to end."):
        return publish_locked(worktree, title, body_file, meets)


def publish_locked(worktree: Path, title: str, body_file: Path, meets: Sequence[tuple[int, Path]]) -> int:
    root, branch = committed_branch(worktree, "Publish")
    issue = issue_of(branch)
    body = body_file.read_text(encoding="utf-8")
    merged = merged_pull_request(root, branch, git(root, "rev-parse", "HEAD"))
    notes = met_notes(root, issue, meets, merged is not None)
    if merged is not None:
        print(f"#{merged} already merged this branch; finishing the issue.")
        return finish(root, issue, branch, merged, notes)
    if refusal := unsettled_version(root, branch):
        raise Refused(refusal)
    for closed in (*reversed(notes), issue):
        body = with_closing_reference(body, closed)
    tested = gate_until_current(root, branch)
    if tested is None:
        return 1
    with_retries(lambda: git(root, "push", "--quiet", "-u", "origin", "HEAD"))
    body = f"{body.rstrip()}\n\n{production_lines(root)}"
    number = open_pull_request(root, branch, title, body)
    merge_pull_request(root, number, tested)
    return finish(root, issue, branch, number, notes)


def met_notes(root: Path, issue: int | None, meets: Sequence[tuple[int, Path]], merged: bool) -> dict[int, str]:
    if not meets:
        return {}
    if issue is None:
        raise Refused("--meets names issues that the branch's issue blocks, and this branch names no issue.")
    blocked = {entry["number"]: entry for entry in listed(root, f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocking")}
    notes = {}
    for number, note_file in meets:
        entry = blocked.get(number)
        if entry is None:
            raise Refused(f"#{issue} does not block #{number}: --meets closes only an issue GitHub lists as blocked by #{issue}.")
        if CLAIM_LABEL in label_names(entry):
            raise Refused(f"Another session holds #{number}: leave it out of --meets and tell it with `issue.py note {number} --from {issue}`.")
        if entry["state"] != "open" and not merged:
            raise Refused(f"#{number} is closed already: leave it out of --meets.")
        notes[number] = note_from(issue, number, note_file)
    return notes


def committed_branch(worktree: Path, action: str) -> tuple[Path, str]:
    root = worktree_root(worktree)
    branch = git(root, "branch", "--show-current")
    if not branch.startswith(BRANCH_PREFIX):
        raise Refused(f"{action} from an agent branch (agent/<issue>-<name>); this is {branch or 'a detached HEAD'}.")
    if changes := git(root, "status", "--porcelain"):
        paths = "".join(f"\n  {line[3:]}" for line in changes.splitlines())
        raise Refused(f"The worktree has uncommitted changes, which {action.lower()} would not see:{paths}\nCommit them with submit -m first.")
    return root, branch


def commit_to_test(root: Path, head: str, command: str) -> tuple[str, str]:
    """The commit the gate tests and publish merges, with the default branch's commit it contains: head when it already
    contains it, otherwise their merge, made without touching the worktree."""
    tree, master = merge_with_master(root, head, command)
    if git(root, "rev-list", "--count", f"{upstream()}..{head}") == "0":
        raise Refused(f"The branch has no commits on top of {upstream()}.")
    if tree is None:
        return head, master
    return git(root, "commit-tree", tree, "-p", head, "-p", master, "-m", f"Merge {upstream()}"), master


def merge_with_master(root: Path, head: str, command: str) -> tuple[str | None, str]:
    """Fetches the default branch and returns the tree of its merge with head (None when head contains it) and its commit;
    a conflict is refused with MERGE_CONFLICTS and the paths."""
    with_retries(lambda: git(root, "fetch", "--quiet", "origin", default_branch()))
    master = git(root, "rev-parse", upstream())
    if is_ancestor(root, master, head):
        return None, master
    merge = subprocess.run(["git", "-c", "core.quotePath=false", "merge-tree", "--write-tree", "--name-only", "--no-messages",
                            master, head], cwd=root, capture_output=True, text=True)
    if merge.returncode == 1:
        paths = "".join(f"\n  {path}" for path in merge.stdout.splitlines()[1:])
        then = f"merge {upstream()}, commit the merge with submit -m (its review reads the resolution), and run {command} again" \
            if command != "submit" else f"merge {upstream()} and commit the merge with submit -m"
        raise Refused(f"Merging {upstream()} conflicts in:{paths}\nBefore anything else, {then}.", MERGE_CONFLICTS)
    if merge.returncode != 0:
        raise Refused(f"Merging {upstream()} failed (exit {merge.returncode}).\n{merge.stdout}{merge.stderr}".rstrip())
    return merge.stdout.split()[0], master


def gate(worktree: Path, commit: str) -> int:
    """submit's gate job: the merge gate on the commit merged with the default branch, as publish would test it."""
    root = worktree_root(worktree)
    branch = git(root, "branch", "--show-current")
    worktree_issue_directory(root, "Run the gate")
    tested, master = commit_to_test(root, commit, "submit")
    return run_gate(root, branch, tested, master)


def run_gate(root: Path, branch: str, tested: str, master: str) -> int:
    """The merge gate's exit code on `tested`: flow.json's gate command, in a detached checkout of its own, under the
    machine's gate lock; 0 at once when a gate already passed on its tree with the same default branch. A failure keeps
    its log as gate-failed.log in the issue's directory."""
    directory = issue_directory(branch)
    directory.mkdir(parents=True, exist_ok=True)
    key = {"tree": git(root, "rev-parse", f"{tested}^{{tree}}"), "master": master}
    signal.signal(signal.SIGTERM, stop_signal)
    with locked(lock_path("gate"), "Another merge gate runs on this machine; waiting for it to end."):
        if recorded(directory / GATE_RECORD) == key:
            print("The merge gate already passed on this code with this default branch; it does not run again.", flush=True)
            return 0
        print(f"Running the merge gate in a checkout of its own: {config()['gate']}", flush=True)
        log = directory / GATE_LOG
        with tempfile.TemporaryDirectory(prefix=f"{config()['slug']}-gate-") as temporary:
            checkout = Path(temporary) / "checkout"
            try:
                git(root, "worktree", "add", "--quiet", "--detach", str(checkout), tested)
                init_submodules(root, checkout)
                with open(log, "wb") as output:
                    process = subprocess.Popen(["bash", "-c", config()["gate"]], cwd=checkout, stdout=output, stderr=subprocess.STDOUT,
                                               stdin=subprocess.DEVNULL, env={**os.environ, **config()["gate_env"]}, start_new_session=True)
                    try:
                        code = process.wait()
                    except BaseException:
                        with contextlib.suppress(ProcessLookupError):
                            os.killpg(process.pid, signal.SIGTERM)
                        process.wait()
                        raise
            finally:
                subprocess.run(["git", "worktree", "remove", "--force", str(checkout)], cwd=root, capture_output=True)
    if code != 0:
        shutil.copyfile(log, directory / GATE_FAILED_LOG)
        record(directory / GATE_FAILED, {**key, "commit": tested})
        print_tail(log)
        print(f"The merge gate failed (exit {code}); its log is {directory / GATE_FAILED_LOG}.", file=sys.stderr)
        return code
    record(directory / GATE_RECORD, key)
    with contextlib.suppress(FileNotFoundError):
        (directory / GATE_FAILED).unlink()
    print("The merge gate passed.", flush=True)
    return 0


def stop_signal(*_) -> None:
    raise Stopped()


def gate_until_current(root: Path, branch: str) -> str | None:
    """Runs the gate until it passed on the branch with the latest default branch merged in; returns the tested commit."""
    for _ in range(GATE_ROUNDS):
        tested, master = commit_to_test(root, git(root, "rev-parse", "HEAD"), "publish")
        if tested != git(root, "rev-parse", "HEAD"):
            print(f"{upstream()} moved: merging it into the branch.", flush=True)
            git(root, "merge", "--ff-only", "--quiet", tested)
        if run_gate(root, branch, tested, master) != 0:
            print("Nothing was pushed.", file=sys.stderr)
            return None
        if git(root, "rev-parse", "HEAD") != tested or git(root, "status", "--porcelain"):
            raise Refused("The branch changed while the gate ran. Commit what belongs to it and publish again.")
        with_retries(lambda: git(root, "fetch", "--quiet", "origin", default_branch()))
        if is_ancestor(root, upstream(), "HEAD"):
            return tested
        print(f"{upstream()} moved during the gate: merging it and running the gate again.", flush=True)
    raise Refused(f"{upstream()} kept moving during {GATE_ROUNDS} gates; publish again later.", 1)


def merged_pull_request(root: Path, branch: str, *tips: str) -> int | None:
    for pull in json.loads(gh(root, "pr", "list", "--head", branch, "--state", "merged", "--json", "number,headRefOid")):
        if all(tip == pull["headRefOid"] or is_ancestor(root, tip, pull["headRefOid"]) for tip in tips):
            return pull["number"]
    return None


def issue_of(branch: str) -> int | None:
    match = ISSUE_BRANCH.match(branch)
    return int(match.group(1)) if match else None


def with_closing_reference(body: str, issue: int | None) -> str:
    if issue is None or re.search(rf"\b(?:close[sd]?|fix(?:e[sd])?|resolve[sd]?) #{issue}\b", body, re.IGNORECASE):
        return body
    return f"Closes #{issue}.\n\n{body}"


def production_lines(root: Path) -> str:
    """Production lines this worktree adds and removes against its merge base, uncommitted and untracked files included."""
    paths = config()["production"]["paths"]
    base = git(root, "merge-base", upstream(), "HEAD")
    rows = [line.split("\t", 2) for line in git(root, "diff", "--numstat", "--no-renames", base, "--", *paths).splitlines()]
    rows += [[None, "0", path] for path in git(root, "ls-files", "--others", "--exclude-standard", "--", *paths).splitlines()]
    added = removed = 0
    for plus, minus, path in rows:
        if is_production(path) and plus != "-":
            plus = plus or len((root / path).read_text(encoding="utf-8", errors="replace").splitlines())
            added, removed = added + int(plus), removed + int(minus)
    where = ", ".join(f"{path}/" for path in paths)
    return f"Production lines: +{added} −{removed} (net {added - removed:+}), {where} without tests."


def is_production(path: str) -> bool:
    production = config()["production"]
    extensions = tuple(production["extensions"])
    return (path.startswith(tuple(f"{entry.rstrip('/')}/" for entry in production["paths"]))
            and (not extensions or path.endswith(extensions)) and not is_test(path))


def is_test(path: str) -> bool:
    return re.search(config()["test_pattern"], path.rpartition("/")[0] + "/") is not None


def open_pull_request(root: Path, branch: str, title: str, body: str) -> int:
    existing = json.loads(gh(root, "pr", "list", "--head", branch, "--state", "open", "--json", "number"))
    if existing:
        number = existing[0]["number"]
        gh(root, "pr", "edit", str(number), "--title", title, "--body", body)
        return number
    url = with_retries(lambda: gh(root, "pr", "create", "--base", default_branch(), "--head", branch, "--title", title, "--body", body))
    print(url)
    return int(url.rstrip("/").rsplit("/", 1)[1])


def merge_pull_request(root: Path, number: int, tested: str) -> None:
    """Squash-merges the pull request at the tested commit; the pull request's state decides, never the call's error."""
    for attempt in range(1, MERGE_TRIES + 1):
        if attempt > 1:
            time.sleep(MERGE_PAUSE_SECONDS)
        failure = ""
        try:
            gh(root, "pr", "merge", str(number), "--squash", "--match-head-commit", tested)
        except subprocess.CalledProcessError as error:
            failure = last_line(error)
        try:
            pull = json.loads(gh(root, "pr", "view", str(number), "--json", "state,mergeStateStatus,headRefOid"))
        except subprocess.CalledProcessError as error:
            if not is_server_error(error.stderr or ""):
                raise
            print(f"#{number}, try {attempt}/{MERGE_TRIES}: reading its state failed ({last_line(error)}).", flush=True)
            continue
        if pull["state"] == "MERGED":
            print(f"Merged #{number}.")
            return
        if blocker := merge_blocker(pull, tested):
            raise Refused(f"#{number} cannot merge: {blocker}." + (f" The merge said: {failure}" if failure else ""), 1)
        waiting = f"the merge failed ({failure})" if failure else "GitHub accepted the merge"
        print(f"#{number} is not merged yet, try {attempt}/{MERGE_TRIES}: {waiting}; it is {pull['mergeStateStatus']}.", flush=True)
    raise Refused(f"#{number} is still open after {MERGE_TRIES} tries. Run publish again later; do not merge by hand.", 1)


def last_line(error: subprocess.CalledProcessError) -> str:
    return ((error.stderr or "").strip().splitlines() or ["no message"])[-1]


def merge_blocker(pull: dict, tested: str) -> str | None:
    if pull["state"] != "OPEN":
        return f"it is {pull['state']}"
    if pull["headRefOid"] != tested:
        return f"its head is {pull['headRefOid']}, not the tested {tested}"
    if pull["mergeStateStatus"] in MERGE_BLOCKED:
        return f"GitHub reports it {pull['mergeStateStatus']}"
    return None


def finish(root: Path, issue: int | None, branch: str, number: int, notes: dict[int, str]) -> int:
    if issue is not None:
        time.sleep(3)
        if CLAIM_LABEL in finish_issue(root, issue, number):
            gh(root, "issue", "edit", str(issue), "--remove-label", CLAIM_LABEL)
        for met, text in notes.items():
            if text not in (comment["body"].strip() for comment in listed(root, f"repos/{{owner}}/{{repo}}/issues/{met}/comments")):
                post_comment(root, met, text)
                print(f"Left the note on #{met}.")
            finish_issue(root, met, number)
        blocking = listed(root, f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocking")
        waiting = [entry for entry in blocking if entry["state"] == "open" and entry["number"] not in notes]
        if waiting:
            print(f"#{issue} was blocking {len(waiting)} open issue(s):")
            for entry in waiting:
                print(f"  #{entry['number']} {entry['title']}")
            print("For each whose acceptance this change's tests hold, run publish again with `--meets <n> <note file>`; on each "
                  f"other, say what remains with `issue.py note <n> --from {issue} --body-file <file>`.")
    print(f"Next: leave this worktree, then run `issue.py cleanup {issue or branch}` from outside it.")
    return 0


def finish_issue(root: Path, issue: int, number: int) -> list[str]:
    details = json.loads(gh(root, "issue", "view", str(issue), "--json", "state,labels"))
    if details["state"] == "OPEN":
        gh(root, "issue", "close", str(issue), "--reason", "completed", "--comment", f"Closed by #{number}.")
    print(f"Closed #{issue}.")
    return label_names(details)


# cleanup


def cleanup(root: Path, target: str, release: bool = False, met: Path | None = None) -> int:
    if met is not None and not release:
        raise Refused("--met closes an issue that its holder releases: pass --release with it.")
    if not target.isdigit() and not target.startswith(BRANCH_PREFIX):
        raise Refused(f"Cleanup only removes agent branches; {target} is not one.")
    branches = machine_work(root)
    found = sorted(name for name, entry in branches.items() if entry.issue == int(target)) if target.isdigit() else [target]
    if len(found) != 1:
        raise Refused(f"Expected one agent/{target}-* branch, found {found or 'none'}. Pass the branch name.")
    branch = found[0]
    worktree = branches[branch].worktree if branch in branches else None
    if worktree is not None and Path.cwd().resolve().is_relative_to(worktree.resolve()):
        raise Refused(f"Run cleanup from outside {worktree}: it removes that directory.")
    issue = issue_of(branch)
    labels_of = label_names(json.loads(gh(root, "issue", "view", str(issue), "--json", "labels"))) if issue is not None else []
    work = None
    if worktree is not None and git(worktree, "status", "--porcelain"):
        work = f"{worktree} has uncommitted changes; look at them before removing it."
    if work is not None and not release:
        raise Refused(work)
    if met is not None:
        close_met(root, issue, met)
    with_retries(lambda: git(root, "fetch", "--quiet", "--prune", "origin"))
    local = git(root, "branch", "--list", "--format=%(objectname)", branch)
    remote = remote_tip(root, branch)
    tips = [tip for tip in (local, remote) if tip]
    in_master = release and all(is_ancestor(root, tip, upstream()) for tip in tips)
    if work is None and not in_master and merged_pull_request(root, branch, *tips) is None:
        if not release:
            raise Refused(f"No merged pull request contains every tip of {branch}; it may hold unmerged work. Cleanup only removes merged work.")
        work = f"{branch} has commits that neither {upstream()} nor a merged pull request holds."
    if work is not None:
        print(f"Kept {worktree or branch} and its branches: {work}")
    else:
        if worktree is not None:
            git(root, "worktree", "remove", "--force", str(worktree))  # clean, as checked above; git refuses submodules without it
            print(f"Removed {worktree}")
        if local:
            git(root, "branch", "-D", branch)
            print(f"Deleted {branch}")
        if remote:
            with_retries(lambda: git(root, "push", "--quiet", "origin", "--delete", branch))
            print(f"Deleted origin/{branch}")
    if CLAIM_LABEL in labels_of:
        gh(root, "issue", "edit", str(issue), "--remove-label", CLAIM_LABEL)
        print(f"Removed {CLAIM_LABEL} from #{issue}")
    if work is not None:
        if issue is not None and met is None:
            kept = f"branch `{branch}`" + (f" and worktree `{in_checkout(root, worktree)}`" if worktree is not None else "")
            gh(root, "issue", "comment", str(issue), "--body", f"{RELEASE_MARKER}\nReleased with its work kept: {work} `claim` takes "
               f"up {kept} again once nothing blocks #{issue}.")
            print(f"Commented on #{issue} that its release kept {kept}")
        return 0
    directory = issue_directory(branch)
    if issue is not None and directory.exists():
        stop_jobs(directory)
        shutil.rmtree(directory)
        print(f"Removed {directory}")
    fast_forward_main(root)
    return 0


def close_met(root: Path, issue: int | None, comment_file: Path) -> None:
    if issue is None:
        raise Refused("--met closes the branch's issue, and this branch names none.")
    comment = comment_file.read_text(encoding="utf-8").strip()
    if not comment:
        raise Refused(f"{comment_file} is blank; write in it the evidence that the default branch already meets #{issue}.")
    if json.loads(gh(root, "issue", "view", str(issue), "--json", "state"))["state"] != "OPEN":
        print(f"#{issue} is already closed; left it as it is.")
        return
    gh(root, "issue", "close", str(issue), "--reason", "completed", "--comment", comment)
    print(f"Closed #{issue} as completed, with {comment_file} as its comment.")


def fast_forward_main(root: Path) -> None:
    """Brings the main checkout's default branch up to origin's, so new sessions load the merged rules; it only moves a
    clean checkout of that branch with no operation in progress."""
    try:
        branch = git(root, "branch", "--show-current")
        if branch != default_branch():
            reason = f"it is on {branch or 'a detached HEAD'}, not {default_branch()}"
        elif is_ancestor(root, upstream(), "HEAD"):
            print(f"The main checkout's {branch} is already up to date.")
            return
        elif git(root, "--no-optional-locks", "status", "--porcelain", "--untracked-files=no"):
            reason = "it has uncommitted changes to tracked files"
        elif operation := operation_in_progress(root):
            reason = f"an operation is in progress ({operation})"
        else:
            git(root, "merge", "--ff-only", "--quiet", upstream())
            print(f"Fast-forwarded the main checkout's {branch} to {upstream()}.")
            return
    except subprocess.CalledProcessError as error:
        reason = f"`{' '.join(error.cmd)}` failed ({last_line(error)})"
    print(f"Warning: left the main checkout {root} as it was, because {reason}. Update it by hand to load the merged rules.", file=sys.stderr)


def operation_in_progress(root: Path) -> str | None:
    git_dir = Path(git(root, "rev-parse", "--absolute-git-dir"))
    return next((marker for marker in OPERATION_MARKERS if (git_dir / marker).exists()), None)


def remote_tip(root: Path, branch: str) -> str:
    try:
        return git(root, "rev-parse", "--verify", "--quiet", f"refs/remotes/origin/{branch}")
    except subprocess.CalledProcessError:
        return ""


# jobs


def issue_directory(branch: str) -> Path:
    return ISSUE_DIRECTORIES / f"{config()['slug']}-{branch.removeprefix(BRANCH_PREFIX)}"


def worktree_issue_directory(directory: Path, action: str) -> Path:
    branch = git(directory, "branch", "--show-current")
    if issue_of(branch) is None:
        raise Refused(f"{action} in an issue's worktree, on its agent/<issue>-<name> branch; {branch or 'a detached HEAD'} is not one.")
    return issue_directory(branch)


def jobs_directory(directory: Path) -> Path:
    return worktree_issue_directory(directory, "Run start and wait for a job") / "jobs"


def start(directory: Path, name: str, command: list[str]) -> int:
    log = start_job(directory, name, command)
    print(f"Started {name}; its output goes to {log}.")
    print(f"Wait for it with `python3 {Path(__file__).resolve()} wait {name}`, as a Bash call with a timeout of 600000.")
    return 0


def start_job(directory: Path, name: str, command: list[str]) -> Path:
    """Starts the command detached, as the job <name> of the worktree's issue, and returns its log. The wrapper holds the
    job's lock while it runs and leads the job's process group, which stop_job ends."""
    if not JOB_NAME.fullmatch(name):
        raise Refused(f"A job's name is letters, digits, dots, underscores and hyphens; {name!r} is not one.")
    if not command:
        raise Refused("Give the command after --: issue.py start <name> -- <command>.")
    jobs = jobs_directory(directory)
    jobs.mkdir(parents=True, exist_ok=True)
    job = jobs / name
    try:
        job.mkdir()
    except FileExistsError:
        raise Refused(f"A job named {name} was already started for this issue; choose another name.") from None
    wrapper = [sys.executable, "-I", str(Path(__file__).resolve()), "run-job", str(job / "exit"), "--", *command]
    lock = os.open(job / "lock", os.O_WRONLY | os.O_CREAT, 0o644)
    try:
        fcntl.flock(lock, fcntl.LOCK_EX)
        with open(job / "log", "wb") as log:
            process = subprocess.Popen(wrapper, cwd=directory, stdin=subprocess.DEVNULL, stdout=log, stderr=subprocess.STDOUT,
                                       start_new_session=True, pass_fds=(lock,))
    finally:
        os.close(lock)
    (job / "pid").write_text(f"{process.pid}\n")
    return job / "log"


def run_job(exit_file: Path, command: list[str]) -> int:
    """Runs a job's command and writes its exit code atomically; a SIGTERM to the job's group ends both."""
    signal.signal(signal.SIGTERM, signal.SIG_DFL)
    try:
        code = subprocess.run(command, stdin=subprocess.DEVNULL).returncode
    except OSError as error:
        print(error, file=sys.stderr, flush=True)
        code = 127
    temporary = exit_file.with_name(exit_file.name + ".tmp")
    temporary.write_text(f"{code if code >= 0 else 128 - code}\n")
    os.replace(temporary, exit_file)
    return 0


def stop_job(job: Path) -> bool:
    """Ends a job that still runs, with SIGTERM to its process group; whether it ran."""
    if not (job / "lock").exists() or not holds_lock(job):
        return False
    with contextlib.suppress(OSError, ValueError):
        os.killpg(int((job / "pid").read_text()), signal.SIGTERM)
    end = time.monotonic() + STOP_GRACE
    while holds_lock(job) and time.monotonic() < end:
        time.sleep(POLL_SECONDS)
    return True


def stop_jobs(directory: Path) -> None:
    """Ends every job of the issue's directory that still runs, before the directory goes."""
    for job in sorted((directory / "jobs").glob("*")):
        if stop_job(job):
            print(f"Stopped the job {job.name}, which still ran.")


def wait(directory: Path, name: str, seconds: float) -> int:
    deadline = time.monotonic() + seconds
    check = job_check(directory, name)
    while True:
        code = check()
        if code is not None:
            return code
        if time.monotonic() >= deadline:
            print(f"{name} did not end within {seconds:g} s; run wait again.", file=sys.stderr)
            return 124
        time.sleep(POLL_SECONDS)


def job_check(directory: Path, name: str):
    """A check of the job: None while it runs; once it ended, prints its log's tail and how it ended, and returns its code."""
    job = jobs_directory(directory) / name
    if not (job / "lock").exists():
        started = sorted(entry.name for entry in job.parent.iterdir()) if job.parent.is_dir() else []
        raise Refused(f"No job named {name} was started for this issue; the jobs started are: {', '.join(started) or 'none'}.")

    def check() -> int | None:
        code = job_exit(job)
        if code is None:
            return None
        print_tail(job / "log")
        print(f"{name} exited with {code}; output in {job / 'log'}")
        return code

    return check


def job_exit(job: Path) -> int | None:
    """The job's exit code, None while it runs, 1 when it died without one."""
    code = exit_code(job)
    if code is None and not holds_lock(job):
        code = exit_code(job)
        if code is None:
            return 1
    return code


def exit_code(job: Path) -> int | None:
    try:
        return int((job / "exit").read_text())
    except (FileNotFoundError, ValueError):
        return None


def holds_lock(job: Path) -> bool:
    lock = os.open(job / "lock", os.O_RDONLY)
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return False
    except BlockingIOError:
        return True
    finally:
        os.close(lock)


def print_tail(log: Path) -> None:
    with contextlib.suppress(FileNotFoundError):
        for line in log.read_text(errors="replace").splitlines()[-LOG_TAIL_LINES:]:
            print(line)


# submit


def submit(directory: Path, message: str | None) -> int:
    """Commits the tree with `message` when given, checks that HEAD merges with the default branch, starts the version's
    gate job and prints the reviewer context and session id without waiting; with HEAD unchanged since the last
    version, prints that version's gate status."""
    root = worktree_root(directory)
    base = worktree_issue_directory(root, "Submit")
    base.mkdir(parents=True, exist_ok=True)
    state = recorded(base / SUBMIT_RECORD) or {"versions": [], "reviewer": str(uuid.uuid4())}
    if message is not None:
        if not git(root, "status", "--porcelain"):
            raise Refused("There is nothing to commit; run submit without -m to submit HEAD.")
        git(root, "add", "--all")
        git(root, "commit", "--quiet", "-m", message)
        print(git(root, "show", "--stat", "--format=Committed %h: %s", "HEAD"))
    committed_branch(root, "Submit")
    head = git(root, "rev-parse", "HEAD")
    commit_to_test(root, head, "submit")
    last = state["versions"][-1] if state["versions"] else None
    if last is not None and last["commit"] == head and not job_died(base / "jobs" / last["gate"]):
        return version_status(base, state)
    for earlier in state["versions"]:
        stop_job(base / "jobs" / earlier["gate"])
    number = len(state["versions"]) + 1
    gate_job = next(f"gate-{n}" for n in range(number, number + 1000) if not (base / "jobs" / f"gate-{n}").exists())
    state["versions"].append({"commit": head, "gate": gate_job})
    record(base / SUBMIT_RECORD, state)
    start_job(root, gate_job, [sys.executable, "-I", str(Path(__file__).resolve()), "gate", head])
    print(f"Version {number} submitted ({head[:12]}); its merge gate runs as {gate_job}. Reviewer session id: {state['reviewer']}.\n\n"
          f"{handoff(root, base, state)}")
    return 0


def job_died(job: Path) -> bool:
    """Whether the job ended without writing its exit code, killed with its wrapper: submit starts it again."""
    return exit_code(job) is None and not holds_lock(job)


def version_status(base: Path, state: dict) -> int:
    """Prints the last version's gate status without waiting; 1 when it failed."""
    gate_job = state["versions"][-1]["gate"]
    code = job_exit(base / "jobs" / gate_job)
    print(f"Version {len(state['versions'])} (HEAD unchanged). Reviewer session id: {state['reviewer']}.")
    if code is None:
        print(f"  {gate_job} still runs: wait for it with `issue.py wait {gate_job}`.")
    elif code == 0:
        print(f"  {gate_job} passed. Publish once the reviewer says READY TO MERGE.")
    else:
        print(f"  {gate_job} exited with {code} (log: {base / 'jobs' / gate_job / 'log'}): fix it and commit the fix with submit -m.")
    return 1 if code not in (None, 0) else 0


def unsettled_version(root: Path, branch: str) -> str | None:
    """Why HEAD cannot be published yet: it holds commits of the branch that submit's last version does not (merges of
    the default branch aside), or that version's gate runs or failed. None when it can, or when submit opened none."""
    base = issue_directory(branch)
    state = recorded(base / SUBMIT_RECORD)
    if not state or not state["versions"]:
        return None
    version = state["versions"][-1]
    if git(root, "rev-list", "--no-merges", f"{version['commit']}..HEAD", f"^{upstream()}"):
        return "HEAD has commits since the last submit: run submit, and send the reviewer the new version, before you publish."
    code = job_exit(base / "jobs" / version["gate"])
    if code is None:
        return f"{version['gate']} still runs: wait for it with `issue.py wait {version['gate']}` before you publish."
    if code != 0:
        return f"{version['gate']} exited with {code}: fix it and commit the fix with submit -m before you publish."
    return None


def handoff(root: Path, base: Path, state: dict) -> str:
    """The reviewer context for the last version: worktree, issue directory and the files changed since the previous one."""
    number = len(state["versions"])
    version = state["versions"][-1]
    lines = [f"Version {number} of #{issue_of(git(root, 'branch', '--show-current'))}.", f"Worktree: {root}",
             f"Issue directory ($TMP): {base}",
             f"Merge gate job (the author waits for it, not the reviewer): {version['gate']}"]
    if number > 1:
        previous = state["versions"][-2]
        changed = git(root, "diff", "--name-only", previous["commit"], version["commit"]).splitlines()
        lines += [f"Files changed since version {number - 1} ({previous['commit'][:12]}):", *(f"- {name}" for name in changed)]
    return "\n".join(lines)


# roadmaps, issues and comments


def roadmap_add(directory: Path, roadmap: int, issue: int, after: int) -> int:
    details, follows = (json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{number}")) for number in (issue, after))
    if parent_issue(directory, follows).get("number") != roadmap:
        raise Refused(f"#{after} is not a sub-issue of #{roadmap}; pass --after with one of its sub-issues.")
    if issue == after:
        raise Refused(f"#{issue} cannot follow itself.")
    parent = parent_issue(directory, details).get("number")
    if parent not in (None, roadmap):
        raise Refused(f"#{issue} is a sub-issue of #{parent}, and GitHub gives an issue one parent; record what it waits for with `issue.py block`.")
    if parent is None:
        gh(directory, "api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{roadmap}/sub_issues", "-F", f"sub_issue_id={details['id']}")
        print(f"#{issue} is now a sub-issue of #{roadmap}.")
    gh(directory, "api", "-X", "PATCH", f"repos/{{owner}}/{{repo}}/issues/{roadmap}/sub_issues/priority",
       "-F", f"sub_issue_id={details['id']}", "-F", f"after_id={follows['id']}")
    print(f"#{issue} follows #{after} in #{roadmap}.")
    return 0


def roadmap_state(directory: Path, roadmap: int, body_file: Path | None) -> int:
    body = None if body_file is None else marked_body(body_file.read_text(encoding="utf-8"), STATE_MARKER)
    if body is not None and len(body.encode()) > STATE_CAP:
        raise Refused(f"The state comment would be {len(body.encode()):,} bytes, over the cap of {STATE_CAP:,}. Keep only what neither "
                      "the code nor GitHub holds.")
    if ROADMAP_LABEL not in label_names(json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{roadmap}"))):
        raise Refused(f"#{roadmap} has no {ROADMAP_LABEL} label; pass the roadmap's number.")
    if body is None:
        comments = listed(directory, f"repos/{{owner}}/{{repo}}/issues/{roadmap}/comments")
        print_state(roadmap, [comment for comment in comments if is_marked(comment["body"], STATE_MARKER)], comments)
    else:
        action, url = write_marked_comment(directory, roadmap, STATE_MARKER, body)
        print(f"{action} the state comment of #{roadmap} ({len(body.encode()):,} bytes of {STATE_CAP:,}): {url}")
    return 0


def is_marked(body: str, marker: str) -> bool:
    return body.partition("\n")[0].strip() == marker


def marked_body(text: str, marker: str) -> str:
    content = text.partition("\n")[2] if is_marked(text, marker) else text
    return f"{marker}\n{content}"


def write_marked_comment(directory: Path, issue: int, marker: str, body: str) -> tuple[str, str]:
    marked = [comment for comment in listed(directory, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments") if is_marked(comment["body"], marker)]
    if not marked:
        return "Created", post_comment(directory, issue, body)["html_url"]
    gh(directory, "api", "-X", "PATCH", f"repos/{{owner}}/{{repo}}/issues/comments/{marked[0]['id']}", "-f", f"body={body}")
    for extra in marked[1:]:
        gh(directory, "api", "-X", "DELETE", f"repos/{{owner}}/{{repo}}/issues/comments/{extra['id']}")
        print(f"Deleted the extra comment {extra['html_url']}")
    return "Updated", marked[0]["html_url"]


def print_state(roadmap: int, states: list[dict], comments: list[dict]) -> None:
    for state in states:
        size = len(state["body"].encode())
        over = f"; over the cap: the next write must trim it to {STATE_CAP:,} bytes" if size > STATE_CAP else ""
        print(f"State comment of #{roadmap}: {state['html_url']}\nupdated {state['updated_at']}, {size:,} bytes of {STATE_CAP:,}{over}\n")
        print(f"{state['body']}\n")
    since = max((state["updated_at"] for state in states), default="")
    newer = [comment for comment in comments if comment not in states and comment["updated_at"] >= since]
    print(f"{len(newer)} comment(s) updated since it:" if states else f"#{roadmap} has no state comment; its {len(newer)} comment(s):")
    for comment in newer:
        print(f"\n{comment_text(comment)}")


def comment_text(comment: dict, label: str = "") -> str:
    return f"{comment_header(comment, label)}\n{comment['body']}"


def comment_header(comment: dict, label: str = "") -> str:
    return f"--- {label}{comment['user']['login']}, updated {comment['updated_at']}: {comment['html_url']}"


def read(directory: Path, issue: int, only: list[int] | None) -> int:
    details = json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{issue}"))
    parent = parent_issue(directory, details)
    comments = listed(directory, f"repos/{{owner}}/{{repo}}/issues/{issue}/comments")
    if only and not all(1 <= number <= len(comments) for number in only):
        raise Refused(f"#{issue} has {len(comments)} comment(s); number them from 1 as read prints them.")
    shown = ", ".join(label_names(details)) or "none"
    parent_line = f"; parent #{parent['number']} {parent['title']}" if parent else ""
    head = f"#{issue} {details['title']} ({details['state']}; labels: {shown}{parent_line})\n{details['html_url']}"
    if not only:
        head = f"{head}\n\n{details.get('body') or ''}"
    if not comments:
        print(f"{head}\n\n#{issue} has no comments.")
        return 0
    numbers = sorted(set(only or range(1, len(comments) + 1)))
    label = {number: f"{number}/{len(comments)}, " for number in numbers}
    whole = {number: comment_text(comments[number - 1], label[number]) for number in numbers}
    short = {number: f"{comment_header(comments[number - 1], label[number])}\n{first_line(comments[number - 1]['body'])} "
                     f"[... {len(comments[number - 1]['body'].encode()):,} bytes]" for number in numbers}

    def printout(shortened: int) -> str:
        older = " ".join(map(str, numbers[:shortened]))
        hint = (f"Comments shown by their first line: {older}. `python3 {Path(__file__).resolve()} read {issue} --comments {older}` "
                "prints them, under the same cap.")
        return "\n\n".join([head, *(short[number] for number in numbers[:shortened]), *(whole[number] for number in numbers[shortened:]),
                            *([hint] if shortened else [])])

    shortened = len(numbers) - 1
    while shortened and len(printout(shortened - 1).encode()) <= READ_CAP:
        shortened -= 1
    print(printout(shortened))
    return 0


def first_line(text: str) -> str:
    return next((line.strip() for line in text.splitlines() if line.strip()), "")


def design(directory: Path, issue: int, body_file: Path) -> int:
    body = marked_body(body_file.read_text(encoding="utf-8"), DESIGN_MARKER)
    if not body.partition("\n")[2].strip():
        raise Refused(f"{body_file} is blank; write the design of #{issue} in it.")
    action, url = write_marked_comment(directory, issue, DESIGN_MARKER, body)
    print(f"{action} the design comment of #{issue}: {url}")
    return 0


def block(directory: Path, issue: int, blocker: int, note_file: Path | None) -> int:
    details = json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{blocker}"))
    note_body = None if note_file is None else checked_note(details, issue, note_file)
    if blocker in (entry["number"] for entry in listed(directory, f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocked_by")):
        print(f"#{issue} is already blocked by #{blocker}.")
    else:
        gh(directory, "api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{issue}/dependencies/blocked_by", "-F", f"issue_id={details['id']}")
        print(f"#{issue} is now blocked by #{blocker}.")
    if note_body is not None:
        print(f"Left the note on #{blocker}: {post_comment(directory, blocker, note_body)['html_url']}")
    return 0


def note(directory: Path, issue: int, source: int, body_file: Path) -> int:
    body = checked_note(json.loads(gh(directory, "api", f"repos/{{owner}}/{{repo}}/issues/{issue}")), source, body_file)
    print(f"Left the note on #{issue}: {post_comment(directory, issue, body)['html_url']}")
    return 0


def checked_note(target: dict, source: int, body_file: Path) -> str:
    number = target["number"]
    if number == source:
        raise Refused(f"A note goes to another issue; put what #{source} learned in its own comments.")
    if "pull_request" in target or target["state"] != "open":
        raise Refused(f"#{number} is not an open issue; file a follow-up issue instead, as docs/AgentWorkflow.md \"Reporting\" says.")
    return note_from(source, number, body_file)


def note_from(source: int, number: int, body_file: Path) -> str:
    text = body_file.read_text(encoding="utf-8").strip()
    if not text:
        raise Refused(f"{body_file} is blank; write the finding for #{number} in it.")
    return f"From #{source}:\n\n{text}"


def post_comment(directory: Path, issue: int, body: str) -> dict:
    return json.loads(gh(directory, "api", "-X", "POST", f"repos/{{owner}}/{{repo}}/issues/{issue}/comments", "-f", f"body={body}"))


def labels(directory: Path) -> int:
    existing = {entry["name"] for entry in json.loads(gh(directory, "label", "list", "--limit", "500", "--json", "name"))}
    for name, (color, description) in LABELS.items():
        if name not in existing:
            gh(directory, "label", "create", name, "--color", color, "--description", description)
            print(f"Created {name}")
    print("Every label of the flow exists.")
    return 0


# pick


def pick(root: Path, roadmap: int | None, outside: int | None, only: list[int] | None, exclude: list[int], running: list[int]) -> int:
    with_retries(lambda: git(root, "fetch", "--quiet", "--prune", "origin"))
    issues = {entry["number"]: entry for entry in listed(root, "repos/{owner}/{repo}/issues?state=open&per_page=100")
              if "pull_request" not in entry}
    if roadmap is not None and not is_roadmap(issues.get(roadmap, {})):
        raise Refused(f"#{roadmap} is not an open roadmap.")
    roadmaps = {number: listed(root, f"repos/{{owner}}/{{repo}}/issues/{number}/sub_issues?per_page=100")
                for number, entry in issues.items() if is_roadmap(entry) and has_open_sub_issues(entry)}
    parents = {entry["number"]: number for number, sub_issues in roadmaps.items() for entry in sub_issues}
    full = {number for number, sub_issues in roadmaps.items() if len(roadmap_claims(sub_issues)) >= config()["roadmap_claims"]}
    work = [entry for entry in machine_work(root).values() if entry.issue is not None]
    worked: dict[int, list[Work]] = {}
    for entry in work:
        worked.setdefault(entry.issue, []).append(entry)
    worktrees = {entry.issue: entry for entry in work if entry.worktree is not None}
    left: dict[str, int] = {}

    def leave(reason: str, entries: list[dict]) -> None:
        if entries:
            left[reason] = left.get(reason, 0) + len(entries)

    def claimed(entry: dict) -> bool:
        return CLAIM_LABEL in label_names(entry) or (entry["number"] in worked and released_work(root, entry["number"], worked[entry["number"]]) is None)

    def free(entries: list[dict]) -> list[dict]:
        reasons = {
            "later": lambda entry: LATER_LABEL in label_names(entry),
            "claimed": claimed,
            "blocked": lambda entry: (entry.get("issue_dependencies_summary") or {}).get("blocked_by", 0) > 0,
            "excluded": lambda entry: entry["number"] in exclude or entry["number"] in running,
            "in a roadmap with its claims": lambda entry: parents.get(entry["number"]) in full,
        }
        kept = []
        for entry in entries:
            reason = next((name for name, applies in reasons.items() if applies(entry)), None)
            if reason is None:
                kept.append(entry)
            else:
                leave(reason, [entry])
        return kept

    def open_sub_issues(number: int) -> list[dict]:
        return [entry for entry in roadmaps.get(number, []) if entry["state"] == "open" and not is_roadmap(entry)]

    def roadmap_free(number: int) -> list[dict]:
        return sorted(free(open_sub_issues(number)), key=priority)

    if roadmap is not None:
        sub_issues = open_sub_issues(roadmap)
        held = [entry["number"] for entry in sub_issues if entry["number"] not in running
                and entry["number"] in worktrees and worktrees[entry["number"]].session]
        scope = {"name": f"roadmap #{roadmap}", "open": len(sub_issues), "held": len(held), "done": not sub_issues}
        candidates = roadmap_free(roadmap)
    elif only is not None:
        scope = {"name": "the issues " + ", ".join(f"#{number}" for number in only)}
        candidates = sorted(free([issues[n] for n in only if n in issues and not is_roadmap(issues[n])]), key=backlog_rank)
    else:
        scope = {"name": "the backlog" + (f" outside roadmap #{outside}" if outside is not None else "")}
        alone = free([entry for number, entry in issues.items() if number not in parents and not is_roadmap(entry)])
        nexts = []
        for number in roadmaps:
            if number != outside:
                ranked = roadmap_free(number)
                nexts.extend(ranked[:1])
                leave("after its roadmap's next sub-issue", ranked[1:])
        flow = [entry for entry in alone + nexts if FLOW_LABEL in label_names(entry) and BUG_LABEL not in label_names(entry)]
        leave("flow work", flow)
        candidates = sorted([entry for entry in alone + nexts if entry not in flow], key=backlog_rank)

    available = available_memory()
    print(json.dumps({
        "at": int(time.time()),
        "room": {"free": available > config()["room_memory_gb"], "available_gb": round(available, 1), "needed_gb": config()["room_memory_gb"]},
        "scope": scope,
        "candidates": [{"number": entry["number"], "title": entry["title"], "labels": label_names(entry),
                        "roadmap": parents.get(entry["number"], 0)} for entry in candidates[:PICK_SHOWN]],
        "more": max(0, len(candidates) - PICK_SHOWN),
        "left_out": left,
        "busy": [{"issue": number, "worktree": str(entry.worktree), "session": entry.session, "files": busy_files(entry.worktree)}
                 for number, entry in sorted(worktrees.items()) if number in issues and number not in running],
    }))
    return 0


def is_roadmap(entry: dict) -> bool:
    return ROADMAP_LABEL in label_names(entry)


def has_open_sub_issues(entry: dict) -> bool:
    summary = entry.get("sub_issues_summary") or {}
    return summary.get("completed", 0) < summary.get("total", 0)


def priority(entry: dict) -> int:
    names = label_names(entry)
    return next((place for place, label in enumerate(PRIORITY_LABELS) if label in names), len(PRIORITY_LABELS))


def backlog_rank(entry: dict) -> tuple[int, bool, int]:
    return priority(entry), BUG_LABEL not in label_names(entry), entry["number"]


def busy_files(worktree: Path) -> list[str] | None:
    try:
        changed = git(worktree, "-c", "core.quotePath=false", "diff", "--name-only", "--no-renames", "--merge-base", upstream())
        untracked = git(worktree, "-c", "core.quotePath=false", "ls-files", "--others", "--exclude-standard")
    except (FileNotFoundError, NotADirectoryError):
        return None
    return sorted({*changed.splitlines(), *untracked.splitlines()})


def available_memory() -> float:
    available = re.search(r"^MemAvailable:\s+(\d+) kB$", Path("/proc/meminfo").read_text(), re.MULTILINE)
    return int(available.group(1)) / 1024 ** 2


# carry


def carry(root: Path) -> int:
    """Prints the merges of earlier batch runs that no design review read and no open take holds, and records the take."""
    ledger = root / ".git" / f"{config()['slug']}-{CARRY_LEDGER}"
    with open(ledger, "a+", encoding="utf-8") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        now = time.time()
        takes = [json.loads(line) for line in ledger.read_text(encoding="utf-8").splitlines() if line.strip()]
        since = takes[0]["at"] if takes else now
        unread: dict[int, dict] = {}
        settled: set[str] = set()
        for result in batch_results(batch_results_directory(root), since):
            for entry in result.get("results", []):
                if entry.get("status") == "merged":
                    unread[entry["issue"]] = {"issue": entry["issue"], "pr": entry["pr"], "fable": bool(entry.get("fable"))}
            for review in result.get("designs", []):
                if review.get("verdict") != "failed":
                    for number in review.get("issues", []):
                        unread.pop(number, None)
            settled.add((result.get("carry") or {}).get("token"))
        for take in takes:
            if take["token"] not in settled and now - take["at"] < TAKE_HOURS * 3600:
                for number in take["issues"]:
                    unread.pop(number, None)
        token = uuid.uuid4().hex
        lock.write(json.dumps({"token": token, "at": now, "issues": list(unread)}) + "\n")
    print(json.dumps({"token": token, "merges": list(unread.values())}))
    return 0


def batch_results_directory(root: Path) -> Path:
    return root / ".git" / f"{config()['slug']}-{BATCH_RESULTS}"


def batch_results(records: Path, since: float) -> list[dict]:
    """The results of the batch runs recorded in `records` that ended at or after since, in the order of their ends."""
    ended = []
    for path in records.glob("*.json"):
        with contextlib.suppress(ValueError, OSError, KeyError):
            entry = json.loads(path.read_text(encoding="utf-8"))
            end = datetime.fromisoformat(entry["timestamp"].replace("Z", "+00:00")).timestamp()
            if isinstance(entry.get("result"), dict) and end >= since:
                ended.append((end, entry["result"]))
    return [result for _, result in sorted(ended, key=lambda item: item[0])]


# hooks


def enter_check(hook: dict) -> int:
    cwd = Path(str(hook.get("cwd") or "."))
    requested = (hook.get("tool_input") or {}).get("path")
    if not requested or (cwd / requested).resolve() != cwd.resolve():
        return 0
    try:
        root = main_checkout(cwd)
    except subprocess.CalledProcessError:
        return 0
    print(f"The shell is already in {cwd}, so EnterWorktree would refuse it: run `cd {root}` as a Bash call of its own, then call "
          "EnterWorktree again.", file=sys.stderr)
    return 2


# git and gh


def in_checkout(root: Path, path: Path) -> Path:
    return path.relative_to(root) if path.is_relative_to(root) else path


def main_checkout(directory: Path) -> Path:
    return Path(git(directory, "rev-parse", "--path-format=absolute", "--git-common-dir")).parent


def worktree_root(directory: Path) -> Path:
    return Path(git(directory, "rev-parse", "--show-toplevel"))


def is_ancestor(directory: Path, ancestor: str, descendant: str) -> bool:
    return subprocess.run(["git", "merge-base", "--is-ancestor", ancestor, descendant], cwd=directory, capture_output=True).returncode == 0


def parent_issue(directory: Path, details: dict) -> dict:
    url = details.get("parent_issue_url")
    return json.loads(gh(directory, "api", url)) if url else {}


def listed(directory: Path, endpoint: str) -> list[dict]:
    return [json.loads(line) for line in gh(directory, "api", "--paginate", "--jq", ".[]", endpoint).splitlines()]


def label_names(entry: dict) -> list[str]:
    return [label["name"] for label in entry.get("labels", [])]


def init_submodules(root: Path, checkout: Path) -> None:
    """Checks out the submodules of a new checkout, so that it builds, borrowing the objects of the main checkout's copies."""
    if not (checkout / ".gitmodules").is_file():
        return
    modules = Path(git(root, "rev-parse", "--path-format=absolute", "--git-common-dir")) / "modules"
    paths = git(checkout, "config", "--file", ".gitmodules", "--get-regexp", r"^submodule\..*\.path$")
    for line in paths.splitlines():
        key, path = line.split(" ", 1)
        reference = modules / key.removeprefix("submodule.").removesuffix(".path")
        git(checkout, "submodule", "update", "--init", *(("--reference", str(reference)) if reference.is_dir() else ()), "--", path)
    git(checkout, "submodule", "update", "--init", "--recursive")


def git(directory: Path, *arguments: str) -> str:
    return subprocess.run(["git", *arguments], cwd=directory, check=True, capture_output=True, text=True).stdout.strip()


def gh(directory: Path, *arguments: str) -> str:
    """Runs gh; the copy in an issue's directory names the repository the claim recorded beside it."""
    environment = {**os.environ, "GH_PROMPT_DISABLED": "1"}
    repository = Path(__file__).resolve().parent / REPOSITORY_FILE
    if repository.is_file():
        environment["GH_REPO"] = repository.read_text(encoding="utf-8").strip()
    return subprocess.run(["gh", *arguments], cwd=directory, check=True, capture_output=True, text=True, env=environment).stdout.strip()


def with_retries(action):
    for attempt in range(GITHUB_ATTEMPTS):
        try:
            return action()
        except subprocess.CalledProcessError as error:
            if attempt == GITHUB_ATTEMPTS - 1 or not is_server_error(error.stderr or ""):
                raise
            print(f"GitHub failed ({last_line(error)}); retrying.", file=sys.stderr, flush=True)
            time.sleep(GITHUB_PAUSE_SECONDS)


def is_server_error(stderr: str) -> bool:
    pattern = r"(?:HTTP|error:?)\s*5\d\d\b|Internal Server Error|Bad Gateway|Service Unavailable|Gateway Time-?out|timed out"
    return re.search(pattern, stderr, re.IGNORECASE) is not None


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
