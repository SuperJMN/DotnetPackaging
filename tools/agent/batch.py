#!/usr/bin/env python3
"""Carry the repository's issues from the backlog, a roadmap or a list through /issue in up to two lanes, one headless
Claude Code session per issue, with design reviews of what the run merged. Run it from the main checkout, on the default
branch, in a terminal: it blocks for the whole run, logs to stderr and prints the result as JSON on stdout.

  python3 tools/agent/batch.py                      # the backlog, up to 6 merges
  python3 tools/agent/batch.py --roadmap 1354       # a roadmap until it is done
  python3 tools/agent/batch.py --issues 1570 1571   # these issues only
"""

from __future__ import annotations

import argparse
import asyncio
import contextlib
import json
import math
import os
import re
import signal
import sys
import tempfile
import time
import uuid
from collections.abc import Awaitable, Callable
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path

if __package__:
    from . import issue
else:
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    import issue  # type: ignore[no-redef]

IDLE_SECONDS = 540
DESIGN_EVERY = 8
SESSION_TIMEOUT = 7200
SCOUT_TIMEOUT = 900
STALL_SECONDS = 20 * 60
POLL_SECONDS = 5.0
STOP_GRACE = 30.0
PICK_PAGES = 10
PROJECTS = Path.home() / ".claude" / "projects"
ROADMAPS_DOC = 'docs/workflow/Claiming.md "Roadmaps"'
NEEDED = "the repository's code, tests, samples or users"


def project() -> str:
    return issue.config()["project"]


def agent(role: str) -> str:
    return f"{issue.config()['slug']}-{role}"


def _obj(properties: dict, required: list[str] | None = None) -> dict:
    return {"type": "object", "properties": properties, "required": list(properties) if required is None else required, "additionalProperties": False}


_INT, _STR, _BOOL, _INTS = {"type": "integer"}, {"type": "string"}, {"type": "boolean"}, {"type": "array", "items": {"type": "integer"}}
JUDGE_SCHEMA = _obj({"issue": _INT, "reason": _STR, "skipped": {"type": "array", "items": _obj({"issue": _INT, "why": _STR, "owner": _BOOL})}}, ["issue", "skipped"])
CYCLE_SCHEMA = _obj({"status": {"type": "string", "enum": ["merged", "split", "closed", "owner", "failed", "stopped"]}, "pr": _INT, "summary": _STR, "question": _STR, "newIssues": _INTS}, ["status", "pr", "summary", "newIssues"])
DESIGN_SCHEMA = _obj({"verdict": {"type": "string", "enum": ["continue", "stop"]}, "filed": _INTS, "blocked": _INTS, "closed": _INTS, "notice": _STR})
CLOSE_SCHEMA = _obj({"summary": _STR, "newIssues": _INTS})

FOREGROUND = "This session ends when you end your turn, and whatever still runs then is lost: never end it while a subagent or a command you started still runs. Launch subagents in the foreground."
CYCLE_WAITS = "Run a command that can outlast a Bash call, such as `publish` (`issue.py submit` starts the merge gate of each version itself), with `issue.py start <name> -- <command>` and wait on it with `issue.py wait <name>`, as `issue.py start --help` and `issue.py wait --help` say."
RESUME_PROMPT = "Continue the work of the previous run of this session. When that run did not claim the issue, claim it as /issue step 1 says before working on it. Wait for subagents and commands the way your rules say. Return the structured output."
CLOSE_RULES = (
    f"You run headless, at the end of a batch run, and there is no user to ask.\n- {FOREGROUND} Keep each command within one foreground Bash call.\n"
    "- When the work needs an owner's decision, ask it in a comment on the roadmap, and say so in the summary.\n"
    "- If you add a sub-issue, stop there and say so: a new batch run carries it."
)


def issue_list(numbers: list[int]) -> str:
    return ", ".join(f"#{n}" for n in numbers) or "none"


def scout_prompt(candidates: list[dict], busy: list[dict]) -> str:
    cand_lines = "\n".join(f"- #{c['number']}: {c['title']}" for c in candidates)
    busy_text = "\n".join(f"- #{b['issue']}: {', '.join(b['files'] or []) or '(no changed files)'}" for b in busy) if busy else "none"
    return (
        f"Judge the candidate {project()} issues below in order, in the repository's main checkout. Change nothing: no claim, comment or label.\n\n"
        f"Candidates (in priority order):\n{cand_lines}\n\nBusy worktrees outside this run's lanes:\n{busy_text}\n\n"
        "Read each candidate in order with `python3 tools/agent/issue.py read <n>` (a call of its own). "
        "Skip it with owner=true and the question as why when it leaves an owner's choice (.claude/skills/issue/SKILL.md step 2) that no comment settles. "
        "When busy is non-empty, skip it with the shared files as why when its change will likely touch a file of a busy worktree of another issue "
        "(a candidate's own worktree is kept work from a released claim, which its claim takes up). "
        "Return the first candidate you do not skip, or issue 0 with the reason when all are skipped."
    )


def cycle_rules(roadmap: int | None, fable: bool) -> str:
    lines = [
        "You run headless, as one lane of a batch run that may hold another, and there is no user to ask.",
        f"- {FOREGROUND}", f"- {CYCLE_WAITS}",
        *([f"- The issue is labelled model:fable: launch {agent('reviewer')} with the Agent tool's model set to fable."] if fable else []),
        "- When the work needs an owner's decision, ask it in a comment on the issue, stop, keeping the claim and the worktree, and return it.",
        "- Where /issue says to claim or choose another issue, return instead: the batch run picks the next one.",
        *([f"- The issue is a sub-issue of roadmap #{roadmap}: carry it and update its state comment as {ROADMAPS_DOC} says."] if roadmap else []),
        "\nStatus: merged (a pull request merged and cleaned up, even after narrowing the issue), split (closed into new issues without a merge), "
        "closed (closed without a merge, such as a bug that does not reproduce), owner (with the question), failed (the publish gate failed twice after fixes, "
        "or another stop; the summary says where the work is), stopped (`claim` exited 3, or /issue step 3 blocked the issue on another; list a blocker you opened in newIssues).",
    ]
    return "\n".join(lines)


def design_prompt(roadmap: int | None, window: dict, earlier: list[dict]) -> str:
    merged_text = ", ".join(f"#{m['issue']} (PR #{m['pr']}{', an earlier run' if m.get('carried') else ''})" for m in window["merged"]) or "none"
    opened_text = ", ".join(f"#{o['issue']} (by #{o['by']})" for o in window["opened"]) or "none"
    alarms_block = ("The run's trajectory raised an alarm, and its lanes pick nothing until you return:\n" + "\n".join(f"- {a}" for a in window["alarms"]) + "\n\n") if window["alarms"] else ""
    earlier_block = ("Earlier design reviews of this run, in order:\n" + "\n".join(
        f"- of {issue_list(d['issues'])}: {d['verdict']}; filed {issue_list(d['filed'])}, blocked {issue_list(d['blocked'])}, closed {issue_list(d['closed'])}: {d['notice']}"
        for d in earlier) + "\n\n") if earlier else ""
    scope_line = f"The run carries roadmap #{roadmap}: read its body, with its done condition, and its state comment ({ROADMAPS_DOC})." if roadmap else "The run carries the backlog, outside any one roadmap."
    q5 = "Does the roadmap converge: does its done condition need each issue the run opened?" if roadmap else f"Did the run open issues that nothing in {NEEDED} needs?"
    unneeded = "the roadmap's done condition does not need and " if roadmap else ""
    rm_power = f"- Add a root-cause issue to the roadmap when its done condition cannot hold without it (`issue.py roadmap-add`, as {ROADMAPS_DOC} says).\n" if roadmap else ""
    return (
        f'Review the design of what a {project()} batch run merged, as the lead engineer of a team would between sprints: the reviewer of each change saw that change alone, and nobody has looked at them together. '
        'AGENTS.md holds the project\'s principles and docs/AgentWorkflow.md "Mechanisms" what counts as a defective mechanism. Other sessions keep working meanwhile: change no repository file, worktree or claim, and change issues only as "Powers" says.\n\n'
        f"{scope_line}\nMerged since the last design review (issue, pull request), first those of earlier batch runs that no design review read: {merged_text}.\n"
        f"Issues the run opened meanwhile, with the issue whose cycle opened each: {opened_text}.\n{alarms_block}{earlier_block}"
        "Read each merged pull request (`gh pr view <n> --json title,body,files,additions,deletions`, and `gh pr diff <n>` for the files that matter) and each opened issue (`gh issue view <n>`), "
        f"through short scripts in a directory of your own (`mktemp -d -p <scratchpad>`) run with `python3 -I`, bounding output. Read current code on origin/{issue.default_branch()} when needed. Do not read session transcripts.\n\n"
        'Answer each question with evidence (issues, pull requests, files); "no" is an answer:\n'
        "1. Do three or more bugs or follow-ups, among those merged, opened and the open issues they name, hit the same mechanism? Then the fault is the mechanism's design, not each case.\n"
        '2. Did a change add or extend something a well-established reference in the same domain would not do, a mechanism "Mechanisms" calls a defect, or a second path for one case where a general one should cover it?\n'
        "3. Which production area grew most, and does what a user or a developer gained justify it?\n"
        "4. Which tests did correct changes have to adapt or delete, and did the tests a change added cost more lines than the code they guard?\n"
        f"5. {q5}\n"
        '6. Did a change place a responsibility in a layer that does not own it (by AGENTS.md), even when its issue asked for it?\n\n'
        f"Powers, used only on the evidence of a question, never on an issue labelled agent:claimed or later, with origin/{issue.default_branch()}'s tools/agent/issue.py:\n"
        f"- File at most two root-cause issues (priority:high, bug or enhancement; acceptance names only cases {NEEDED} show, per {ROADMAPS_DOC}). Search open issues first.\n"
        "- Block on a root-cause issue open issues that patch a symptom of it (`issue.py block <n> --by <root cause>` with `--note-file`).\n"
        f"{rm_power}- Label model:fable (docs/workflow/Claiming.md \"Labels\") each root-cause issue you file and the issues an alarm's chain opened last.\n"
        "- Ask the owner in one comment on the issue that prescribed a question-6 wrong-layer responsibility whether it should move; unrequested ones follow the root-cause power.\n"
        f"- Close as not planned, with one comment giving the reason, an issue the run opened that {unneeded}nothing in {NEEDED} needs.\n"
        "Change nothing else: no code, no other label, no other issue. Credit no AI in what you publish.\n\n"
        f"Return continue unless the run must not go on: stop is for an owner product decision (/issue step 2), asked in a comment on {'the roadmap' if roadmap else 'the issue it concerns'}, or for a roadmap that does not converge."
    )


@dataclass
class ClaudeOutcome:
    returncode: int
    stdout: str
    stderr: str
    started: bool
    stalled: bool = False
    kill_reason: str | None = None


@dataclass
class Config:
    roadmap: int | None = None
    issues: list[int] = field(default_factory=list)
    max_merges: int | None = None
    lanes: int = 2
    backlog: bool = True


def latest_transcript_mtime(projects: Path, session_id: str) -> float:
    latest = 0.0
    for transcript in projects.glob(f"*/{session_id}.jsonl"):
        for path in (transcript, *(transcript.parent / session_id).rglob("*.jsonl")):
            with contextlib.suppress(OSError):
                latest = max(latest, path.stat().st_mtime)
    return latest


async def terminate_process(proc: asyncio.subprocess.Process, grace: float) -> None:
    for sig in (signal.SIGTERM, signal.SIGKILL):
        if proc.returncode is not None:
            return
        with contextlib.suppress(ProcessLookupError):
            proc.send_signal(sig)
        with contextlib.suppress(TimeoutError):
            await asyncio.wait_for(proc.wait(), timeout=grace)
            return
    await proc.wait()


async def supervise(proc: asyncio.subprocess.Process, session_id: str | None, launch_wall: float, max_seconds: float, *,
                    projects: Path = PROJECTS, stall_seconds: float = STALL_SECONDS, poll_seconds: float = POLL_SECONDS,
                    stop_grace: float = STOP_GRACE, monotonic: Callable[[], float] = time.monotonic) -> tuple[bool, str | None]:
    """Supervise a child claude process using monotonic (awake) time for stall and timeout detection."""
    start_mono = last_active = monotonic()
    last_mtime = launch_wall
    while proc.returncode is None:
        try:
            await asyncio.wait_for(proc.wait(), timeout=poll_seconds)
            break
        except TimeoutError:
            pass
        now_mono = monotonic()
        if session_id:
            latest = latest_transcript_mtime(projects, session_id)
            if latest > last_mtime:
                last_mtime, last_active = latest, now_mono
            if (idle := now_mono - last_active) >= stall_seconds:
                await terminate_process(proc, stop_grace)
                return True, f"session {session_id} stalled: no transcript of it changed for {idle / 60:.0f} min the machine was awake"
        if now_mono - start_mono >= max_seconds:
            await terminate_process(proc, stop_grace)
            return False, f"session {session_id or 'claude'} timed out after {max_seconds / 60:.0f} min"
    return False, None


async def real_run_claude(cmd: list[str], *, cwd: Path, session_id: str | None, max_seconds: float, rules: str | None = None,
                          projects: Path = PROJECTS, stall_seconds: float = STALL_SECONDS, poll_seconds: float = POLL_SECONDS,
                          stop_grace: float = STOP_GRACE, monotonic: Callable[[], float] = time.monotonic) -> ClaudeOutcome:
    with tempfile.TemporaryDirectory(prefix=f"{issue.config()['slug']}-batch-") as tmp:
        tmp_dir = Path(tmp)
        full_cmd = list(cmd)
        if rules is not None:
            rules_file = tmp_dir / "rules.md"
            rules_file.write_text(rules, encoding="utf-8")
            full_cmd += ["--append-system-prompt-file", str(rules_file)]
        out_path, err_path, launch_wall = tmp_dir / "out.json", tmp_dir / "err.txt", time.time()
        before_mtime = latest_transcript_mtime(projects, session_id) if session_id else 0.0
        with open(out_path, "wb") as out_f, open(err_path, "wb") as err_f:
            proc = await asyncio.create_subprocess_exec(*full_cmd, cwd=cwd, stdin=asyncio.subprocess.DEVNULL, stdout=out_f, stderr=err_f)
            stalled, kill_reason = await supervise(proc, session_id, max(launch_wall, before_mtime), max_seconds, projects=projects,
                                                   stall_seconds=stall_seconds, poll_seconds=poll_seconds, stop_grace=stop_grace, monotonic=monotonic)
        stdout = out_path.read_text(encoding="utf-8", errors="replace").strip()
        stderr = err_path.read_text(encoding="utf-8", errors="replace").strip()
        started = bool(stdout) or (session_id is not None and latest_transcript_mtime(projects, session_id) > before_mtime)
        return ClaudeOutcome(proc.returncode or 0, stdout, stderr, started, stalled, kill_reason)


async def real_run_command(cmd: list[str], cwd: Path) -> tuple[int, str, str]:
    env = {**os.environ, "GH_PROMPT_DISABLED": "1"}
    proc = await asyncio.create_subprocess_exec(*cmd, cwd=cwd, stdin=asyncio.subprocess.DEVNULL, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE, env=env)
    out, err = await proc.communicate()
    return proc.returncode or 0, out.decode("utf-8", errors="replace").strip(), err.decode("utf-8", errors="replace").strip()


def issue_worktree(root: Path, number: int) -> str | None:
    """The issue's worktree from issue.machine_work, or None when none exists."""
    return next((str(e.worktree) for e in issue.machine_work(root).values() if e.issue == number and e.worktree is not None), None)


def tail_text(text: str, limit: int = 400) -> str:
    text = text.strip()
    return text[-limit:] if len(text) > limit else text


def parse_claude_output(outcome: ClaudeOutcome) -> tuple[dict | None, str, int | None]:
    try:
        payload = json.loads(outcome.stdout) if outcome.stdout else {}
    except ValueError:
        return None, "", None
    if not isinstance(payload, dict):
        return None, "", None
    structured = payload.get("structured_output")
    status = payload.get("api_error_status")
    return (structured if isinstance(structured, dict) else None), str(payload.get("result") or ""), (status if isinstance(status, int) else None)


async def check_github_merged(run_command: Callable[[list[str], Path], Awaitable[tuple[int, str, str]]], root: Path, issue_num: int, launched_at: float) -> int | None:
    rc, out, _ = await run_command(["gh", "issue", "view", str(issue_num), "--json", "state,closedByPullRequestsReferences"], root)
    if rc != 0:
        return None
    try:
        data = json.loads(out)
        if data.get("state") != "CLOSED":
            return None
        refs = data.get("closedByPullRequestsReferences") or []
    except (ValueError, AttributeError):
        return None
    since = int(launched_at)
    for ref in refs if isinstance(refs, list) else []:
        if not isinstance(ref, dict) or not isinstance(ref.get("number"), int):
            continue
        pr_num = ref["number"]
        rc, out, _ = await run_command(["gh", "pr", "view", str(pr_num), "--json", "mergedAt"], root)
        if rc != 0:
            continue
        with contextlib.suppress(ValueError, TypeError, AttributeError):
            merged_at = json.loads(out).get("mergedAt")
            if merged_at and datetime.fromisoformat(merged_at.replace("Z", "+00:00")).timestamp() >= since:
                return pr_num
    return None


def write_run_record(root: Path, result: dict, now: float) -> Path:
    directory = issue.batch_results_directory(root)
    directory.mkdir(parents=True, exist_ok=True)
    stamp = datetime.fromtimestamp(now, timezone.utc).isoformat().replace("+00:00", "Z")
    path = directory / f"{uuid.uuid4().hex}.json"
    tmp = path.with_suffix(".tmp")
    tmp.write_text(json.dumps({"timestamp": stamp, "result": result}), encoding="utf-8")
    tmp.replace(path)
    return path


def build_claude_cmd(prompt: str, schema: dict, *, model: str | None = None, agent: str | None = None,
                     session_id: str | None = None, resume: str | None = None) -> list[str]:
    cmd = ["claude", "-p", prompt]
    if agent:
        cmd += ["--agent", agent]
    if resume:
        cmd += ["--resume", resume]
    elif session_id:
        cmd += ["--session-id", session_id]
    if model:
        cmd += ["--model", model]
    return cmd + ["--settings", '{"autoMemoryEnabled":false}', "--disallowedTools", "ScheduleWakeup", "Monitor",
                  "--json-schema", json.dumps(schema), "--output-format", "json", "--permission-mode", "auto", "--permission-prompts", "none"]


@dataclass
class Deps:
    run_command: Callable[[list[str], Path], Awaitable[tuple[int, str, str]]] = real_run_command
    run_claude: Callable[..., Awaitable[ClaudeOutcome]] = real_run_claude
    worktree_of: Callable[[Path, int], str | None] = issue_worktree
    now: Callable[[], float] = time.time
    sleep: Callable[[float], Awaitable[None]] = asyncio.sleep
    new_session_id: Callable[[], str] = lambda: str(uuid.uuid4())
    log: Callable[[str], None] = lambda line: print(line, file=sys.stderr, flush=True)


class BatchRunner:
    def __init__(self, root: Path, config: Config, deps: Deps | None = None) -> None:
        self.root, self.deps = root, deps or Deps()
        self.roadmap, self.issues = config.roadmap, list(config.issues)
        self.lanes = 1 if config.lanes == 1 else 2
        self.backlog_enabled = bool(self.roadmap) and config.backlog
        self.max_merges: float = config.max_merges if config.max_merges is not None else (math.inf if (self.roadmap or self.issues) else 6)
        self.scope_args = ["--roadmap", str(self.roadmap)] if self.roadmap else ["--issues", *map(str, self.issues)] if self.issues else []
        self.running: dict[int, dict] = {}
        self.handled: set[int] = set()
        self.skipped: dict[int, dict] = {}
        self.results: list[dict] = []
        self.resumable: list[dict] = []
        self.stops: list[str] = []
        self.merged = self.backlog_merged = self.finished = self.clock = self.roadmap_merges_since = 0
        self.roadmap_done = self.exhausted = self.design_holds = False
        self.idle: list[dict] = []
        self.idle_open: dict[int, dict] = {}
        self.opened_by: dict[int, int] = {}
        self.alarms: list[str] = []
        self.unreviewed: list[dict] = []
        self.carried: list[dict] = []
        self.opened_since: list[int] = []
        self.pending_alarms: list[str] = []
        self.open_at_review = self.open_now = None
        self.design_task: asyncio.Task | None = None
        self.designs: list[dict] = []
        self.carry_info: dict | None = None
        self.pick_lock = asyncio.Lock()

    def tick(self, seconds: float | int | None = None) -> int:
        if isinstance(seconds, (int, float)):
            self.clock = max(self.clock, int(seconds))
        self.clock = max(self.clock, int(self.deps.now()))
        return self.clock

    def open_idle(self, lane_num: int, reason: str) -> None:
        if (cur := self.idle_open.get(lane_num)) is None:
            self.idle_open[lane_num] = {"lane": lane_num, "from": self.tick(), "first": reason, "last": reason, "picks": 1}
        else:
            cur["last"], cur["picks"] = reason, cur["picks"] + 1

    def close_idle(self, lane_num: int) -> None:
        if (cur := self.idle_open.pop(lane_num, None)) is not None and (to := self.tick()) > cur["from"]:
            why = f"{cur['first']}; {cur['picks']} picks found nothing, the last: {cur['last']}" if cur["picks"] > 1 else cur["first"]
            self.idle.append({"lane": lane_num, "from": cur["from"], "to": to, "why": why})

    def roadmap_running(self) -> int:
        return sum(1 for entry in self.running.values() if not entry["backlog"])

    async def take_carry(self) -> None:
        rc, out, _ = await self.deps.run_command([sys.executable, str(self.root / "tools/agent/issue.py"), "carry"], self.root)
        if rc == 0:
            with contextlib.suppress(ValueError, KeyError, TypeError):
                data = json.loads(out)
                if isinstance(data, dict) and isinstance(data.get("token"), str) and isinstance(data.get("merges"), list):
                    self.carry_info = {"token": data["token"], "issues": [m["issue"] for m in data["merges"]]}
                    self.carried = [{"issue": m["issue"], "pr": m["pr"], "fable": bool(m.get("fable")), "carried": True} for m in data["merges"]]
        self.deps.log(f"carried from earlier runs: merges {issue_list(self.carry_info['issues'])}" if self.carry_info is not None else "the take failed: carrying nothing of earlier runs")
        self.start_design_if_due(final=False)

    def note_trajectory(self, issue_num: int, r: dict, roadmap_merge: bool, fable: bool) -> None:
        fresh = [n for n in (r.get("newIssues") or []) if n != issue_num and n not in self.opened_by]
        for n in fresh:
            self.opened_by[n] = issue_num
        self.opened_since.extend(fresh)
        if r.get("status") == "merged":
            self.unreviewed.append({"issue": issue_num, "pr": r.get("pr", 0), "fable": fable})
        if roadmap_merge:
            self.roadmap_merges_since += 1
        raised: list[str] = []
        if fresh and issue_num in self.opened_by:
            chain = [issue_num]
            while chain[0] in self.opened_by and self.opened_by[chain[0]] not in chain:
                chain.insert(0, self.opened_by[chain[0]])
            raised.append(f"chain: {' → '.join(f'#{n}' for n in chain)} → {', '.join(f'#{n}' for n in fresh)}, each opened by the cycle of the one before")
        if len(self.unreviewed) >= 5 and len(self.opened_since) / len(self.unreviewed) > 0.7:
            raised.append(f"growth: {len(self.opened_since)} new issues for {len(self.unreviewed)} merges since the last design review ({', '.join(f'#{n}' for n in self.opened_since)})")
        if self.roadmap and self.roadmap_merges_since >= 6 and self.open_at_review is not None and self.open_now is not None and self.open_now >= self.open_at_review:
            raised.append(f"no progress: #{self.roadmap} had {self.open_at_review} open sub-issues at the last design review and {self.open_now} at the last pick, after {self.roadmap_merges_since} merges")
        waiting = {a.split(":", 1)[0] for a in self.pending_alarms}
        if added := [a for a in raised if a.startswith("chain:") or a.split(":", 1)[0] not in waiting]:
            self.alarms.extend(added)
            self.pending_alarms.extend(added)
            self.deps.log(f"alarm after #{issue_num}: {'; '.join(added)}")
        self.start_design_if_due(final=False)

    def start_design_if_due(self, *, final: bool) -> None:
        if self.design_task is not None or any(r.get("status") == "died" for r in self.results):
            return
        if not self.pending_alarms and len(self.carried) + len(self.unreviewed) < (DESIGN_EVERY // 2 if final else DESIGN_EVERY):
            return
        window = {"merged": [*self.carried, *self.unreviewed], "opened": [{"issue": n, "by": self.opened_by.get(n)} for n in self.opened_since], "alarms": list(self.pending_alarms)}
        self.carried, self.unreviewed, self.opened_since, self.pending_alarms = [], [], [], []
        self.roadmap_merges_since, self.open_at_review, self.design_holds = 0, self.open_now, bool(window["alarms"])
        model = "opus" if 2 * sum(1 for m in window["merged"] if m.get("fable")) > len(window["merged"]) else "fable"
        names, session_id = issue_list([m["issue"] for m in window["merged"]]), self.deps.new_session_id()
        cmd = build_claude_cmd(design_prompt(self.roadmap, window, self.designs), DESIGN_SCHEMA, model=model, session_id=session_id)

        async def _run_design() -> None:
            try:
                r, _, _ = parse_claude_output(await self.deps.run_claude(cmd, cwd=self.root, session_id=session_id, max_seconds=SESSION_TIMEOUT, rules=FOREGROUND))
            except Exception:
                r = None
            if not r:
                self.deps.log(f"design review of {names} failed")
                self.designs.append({"issues": [m["issue"] for m in window["merged"]], "alarms": window["alarms"], "verdict": "failed", "filed": [], "blocked": [], "closed": [], "notice": "the design review failed: nothing read these merges"})
                if window["alarms"]:
                    self.stops.append(f"alarm: {'; '.join(window['alarms'])} (its design review failed)")
            else:
                self.designs.append({"issues": [m["issue"] for m in window["merged"]], "alarms": window["alarms"], **r})
                self.deps.log(f"design review of {names}: {r['verdict']}; filed {issue_list(r['filed'])}, blocked {issue_list(r['blocked'])}, closed {issue_list(r['closed'])}; {r['notice']}")
                if r.get("verdict") == "stop":
                    self.stops.append(f"design review: {r['notice']}")
            self.design_task, self.design_holds = None, False
            self.start_design_if_due(final=final)

        self.design_task = asyncio.create_task(_run_design())

    async def pick(self, *, backlog_scope: bool = False) -> dict:
        own = not backlog_scope
        scope_args = ["--outside", str(self.roadmap)] if backlog_scope else self.scope_args
        page_exclude: list[int] = []
        last: dict = {"issue": 0, "reason": "nothing is free", "open": 0, "held": 0, "skipped": []}
        for _ in range(PICK_PAGES):
            others, exclude = list(self.running.keys()), sorted({*self.handled, *page_exclude})
            cmd = [sys.executable, str(self.root / "tools/agent/issue.py"), "pick", *scope_args,
                   *(["--exclude", *map(str, exclude)] if exclude else []), *(["--running", *map(str, others)] if others else [])]
            rc, out, _ = await self.deps.run_command(cmd, self.root)
            if rc != 0:
                return {"issue": 0, "halt": True, "reason": "the picker failed", "skipped": []}
            try:
                data = json.loads(out)
                at, room, candidates = data["at"], data["room"]["free"], data["candidates"]
                if not isinstance(at, (int, float)) or not isinstance(room, bool) or not isinstance(candidates, list):
                    raise ValueError
            except (ValueError, KeyError, TypeError):
                return {"issue": 0, "halt": True, "reason": "the picker failed", "skipped": []}
            self.tick(at)
            scope_info = data.get("scope") or {}
            meta = {"open": scope_info.get("open", 0), "held": scope_info.get("held", 0), "roadmapDone": bool(scope_info.get("done", False))}
            if meta["roadmapDone"] and own:
                self.roadmap_done = True
            if others and not room:
                return {"issue": 0, "reason": "no room", "skipped": [], **meta}
            if not candidates:
                left = data.get("left_out")
                default_reason = f"nothing is free ({', '.join(f'{n} {k}' for k, n in left.items())})" if isinstance(left, dict) and left else "nothing is free"
                return {"issue": 0, "reason": data.get("reason") or default_reason, "skipped": [], **meta}
            scout_cmd = build_claude_cmd(scout_prompt(candidates, data.get("busy") or []), JUDGE_SCHEMA, agent=agent("scout"))
            try:
                judged, _, _ = parse_claude_output(await self.deps.run_claude(scout_cmd, cwd=self.root, session_id=None, max_seconds=SCOUT_TIMEOUT, rules=None))
            except Exception:
                judged = None
            if not judged or not isinstance(judged.get("issue"), int) or not isinstance(judged.get("skipped"), list):
                return {"issue": 0, "halt": True, "reason": "the picker failed", "skipped": [], **meta}
            by_number, chosen = {c["number"]: c for c in candidates}, judged["issue"]
            if chosen and (chosen not in by_number or chosen in exclude or chosen in others):
                return {"issue": 0, "halt": True, "reason": "the picker failed", "skipped": [], **meta}
            for s in judged["skipped"]:
                self.skipped[s["issue"]] = s
            if self.roadmap and own and (owner := next((s for s in judged["skipped"] if s.get("owner")), None)):
                return {"issue": 0, "halt": True, "reason": f"#{owner['issue']} waits for the owner: {owner['why']}", "skipped": judged["skipped"], **meta}
            if chosen:
                cand = by_number[chosen]
                return {"issue": chosen, "title": cand.get("title", ""), "labels": cand.get("labels", []), "roadmap": cand.get("roadmap", 0), "skipped": judged["skipped"], **meta}
            last = {"issue": 0, "reason": judged.get("reason") or "nothing is free", "skipped": judged["skipped"], **meta}
            if data.get("more", 0) > 0:
                page_exclude.extend(c["number"] for c in candidates)
                continue
            return last
        return last

    async def wait_other_lane(self, *, idle_timeout: float | None = None) -> None:
        if not self.running:
            return
        tasks = [asyncio.create_task(entry["done"].wait()) for entry in self.running.values()]
        if idle_timeout is not None:
            tasks.append(asyncio.create_task(self.deps.sleep(idle_timeout)))
        try:
            await asyncio.wait(tasks, return_when=asyncio.FIRST_COMPLETED)
        finally:
            for task in tasks:
                if not task.done():
                    task.cancel()
            await asyncio.gather(*tasks, return_exceptions=True)

    async def run_issue_cycle(self, issue_num: int, roadmap_id: int | None, fable: bool, resume: str | None) -> dict:
        session_id = resume or self.deps.new_session_id()
        cmd = build_claude_cmd(RESUME_PROMPT if resume else f"/issue {issue_num}", CYCLE_SCHEMA, model="fable" if fable else "opus", session_id=None if resume else session_id, resume=resume)
        launched_at = self.deps.now()
        try:
            outcome = await self.deps.run_claude(cmd, cwd=self.root, session_id=session_id, max_seconds=SESSION_TIMEOUT, rules=cycle_rules(roadmap_id, fable))
        except Exception as err:
            return {"status": "failed", "pr": 0, "summary": str(err), "newIssues": [], "output": False, "ended": self.tick()}
        ended = self.tick()
        structured, result_text, api_error_status = parse_claude_output(outcome)
        base = {"ended": ended, **({"session": session_id} if outcome.started else {})}
        if structured is not None and structured.get("status") != "failed":
            return {**structured, "output": True, **base}
        if (merged_pr := await check_github_merged(self.deps.run_command, self.root, issue_num, launched_at)) is not None:
            return {"status": "merged", "pr": merged_pr, "summary": "the session lost or failed its structured output after merging", "newIssues": [], "output": False, **base}
        if structured is not None:
            return {**structured, "output": True, **base}
        died = (not outcome.stalled) and api_error_status == 429
        summary = outcome.kill_reason or tail_text(result_text) or tail_text(outcome.stderr) or f"claude exited with {outcome.returncode}"
        return {"status": "died" if died else "failed", "pr": 0, "summary": summary, "newIssues": [], "output": False, **base}

    async def _next_entry(self) -> dict | None:
        async with self.pick_lock:
            while self.design_task is not None and (self.design_holds or self.pending_alarms):
                await self.design_task
            if self.stops:
                return None
            if self.merged + self.roadmap_running() >= self.max_merges:
                return {"wait": True} if self.running else None
            seen, p, backlog = self.finished, await self.pick(), False
            if self.roadmap and p.get("open", 0) > 0:
                self.open_at_review = p["open"] if self.open_at_review is None else self.open_at_review
                self.open_now = p["open"]
            if self.stops:
                return None
            if (not p["issue"] and not p.get("halt") and self.backlog_enabled
                    and (self.roadmap_running() > 0 or p.get("held", 0) > 0) and p.get("reason") != "no room"):
                b = await self.pick(backlog_scope=True)
                if self.stops:
                    return None
                if b["issue"]:
                    p, backlog = b, True
                else:
                    p = {**p, "reason": f"{p.get('reason') or 'nothing is free'}; backlog: {b.get('reason') or 'nothing is free'}"}
            if not p["issue"]:
                return {"p": p, "seen": seen}
            if not backlog and self.merged + self.roadmap_running() >= self.max_merges:
                return {"wait": True} if self.running else None
            done = asyncio.Event()
            self.running[p["issue"]] = {"done": done, "backlog": backlog}
            return {"p": p, "done": done, "backlog": backlog}

    async def lane(self, lane_index: int) -> None:
        lane_num = lane_index + 1
        while True:
            entry = await self._next_entry()
            if entry is None:
                self.close_idle(lane_num)
                return
            if entry.get("wait"):
                self.close_idle(lane_num)
                await self.wait_other_lane()
                continue
            p = entry["p"]
            if not p["issue"]:
                reason = p.get("reason") or "nothing is free"
                if p.get("halt"):
                    self.close_idle(lane_num)
                    self.stops.append(reason)
                    return
                if self.finished != entry["seen"]:
                    continue
                if not self.running:
                    self.close_idle(lane_num)
                    self.exhausted = True
                    self.stops.append(reason)
                    return
                self.open_idle(lane_num, reason)
                await self.wait_other_lane(idle_timeout=IDLE_SECONDS)
                continue

            self.close_idle(lane_num)
            backlog, issue_num = entry["backlog"], p["issue"]
            fable = "model:fable" in p.get("labels", [])
            extra = {**({"backlog": True} if backlog else {}), **({"fable": True} if fable else {})}
            roadmap_id = (p.get("roadmap") or None) if (backlog or not self.roadmap) else self.roadmap
            self.deps.log(f"lane {lane_num}{' (backlog)' if backlog else ''}: #{issue_num} {p.get('title', '')}")

            first = r = await self.run_issue_cycle(issue_num, roadmap_id, fable, resume=None)
            if first.get("session") and not first.get("output") and first.get("status") != "merged":
                if first.get("status") != "died":
                    self.deps.log(f"#{issue_num}: the session ended without its structured output ({first.get('summary') or 'no summary'}); resuming it once")
                    r = await self.run_issue_cycle(issue_num, roadmap_id, fable, resume=first["session"])
                if not r.get("output") and r.get("status") != "merged" and (wt := self.deps.worktree_of(self.root, issue_num)):
                    self.resumable.append({"issue": issue_num, "session": first["session"], "worktree": wt})

            self.tick(r.get("ended"))
            self.running.pop(issue_num, None)
            self.handled.add(issue_num)
            self.skipped.pop(issue_num, None)
            self.finished += 1
            entry["done"].set()

            self.results.append({"issue": issue_num, "title": p.get("title", ""), **extra, **r})
            if r.get("status") == "died":
                self.stops.append(f"the run for #{issue_num} died (a usage limit or an API error); its claim and worktree stay")
                return
            pr = r.get("pr")
            self.deps.log(f"#{issue_num}: {r['status']}{f' (PR #{pr})' if pr else ''}")
            if r.get("status") == "merged":
                if backlog:
                    self.backlog_merged += 1
                else:
                    self.merged += 1
            self.note_trajectory(issue_num, r, r.get("status") == "merged" and not backlog, fable)
            if r.get("status") == "failed" or (self.roadmap and not backlog and r.get("status") == "owner"):
                self.stops.append(f"#{issue_num}: {r['status']}")
                return

    async def run_close(self) -> dict | None:
        session_id = self.deps.new_session_id()
        prompt = f"Every sub-issue of {project()} roadmap #{self.roadmap} is closed. Run the closing check that {ROADMAPS_DOC} describes, and record in the roadmap's state comment that it ran."
        cmd = build_claude_cmd(prompt, CLOSE_SCHEMA, model="opus", session_id=session_id)
        try:
            outcome = await self.deps.run_claude(cmd, cwd=self.root, session_id=session_id, max_seconds=SESSION_TIMEOUT, rules=CLOSE_RULES)
        except Exception as err:
            return {"summary": str(err), "newIssues": [], "ended": self.tick()}
        ended = self.tick()
        structured, result_text, _ = parse_claude_output(outcome)
        base = {"ended": ended, **({"session": session_id} if outcome.started else {})}
        if structured is not None:
            return {**structured, **base}
        summary = outcome.kill_reason or tail_text(result_text) or tail_text(outcome.stderr) or f"claude exited with {outcome.returncode}"
        return {"summary": summary, "newIssues": [], **base}

    async def run(self) -> dict:
        await self.take_carry()
        await asyncio.gather(*(self.lane(i) for i in range(self.lanes)))
        designs_before = len(self.designs)
        while self.design_task is not None:
            await self.design_task
        self.start_design_if_due(final=True)
        while self.design_task is not None:
            await self.design_task
        reopened = any(d["verdict"] == "stop" or d["filed"] for d in self.designs[designs_before:])
        closing = await self.run_close() if (self.roadmap and self.roadmap_done and self.exhausted and not reopened) else None
        result = {
            "merged": self.merged, "backlogMerged": self.backlog_merged,
            "stops": self.stops or [f"reached the maximum of {int(self.max_merges)} merges"],
            "alarms": self.alarms, "results": self.results, "resumable": self.resumable,
            "table": [
                f"#{r['issue']} {r['status']}{' PR #' + str(r['pr']) if r.get('pr') else ''}"
                f"{' (backlog)' if r.get('backlog') else ''}{' (fable)' if r.get('fable') else ''}"
                for r in self.results
            ],
            "backlog": [r for r in self.results if r.get("backlog")],
            "skipped": list(self.skipped.values()), "designs": self.designs, "carry": self.carry_info,
            "idle": [{**s, "hours": round((s["to"] - s["from"]) / 3600, 1)} for s in self.idle], "closing": closing,
        }
        write_run_record(self.root, result, self.deps.now())
        return result


def parse_issues(raw: list[str] | None, roadmap: int | None) -> list[int]:
    if raw is None:
        return []
    if roadmap is not None:
        raise ValueError("batch takes --roadmap or --issues, not both")
    tokens = [tok for item in raw for tok in re.split(r"[\s,#]+", str(item)) if tok]
    if not tokens or not all(tok.isdigit() and int(tok) > 0 for tok in tokens):
        raise ValueError(f"--issues must name issue numbers only: {raw!r}")
    return [int(tok) for tok in tokens]


def parse_args(argv: list[str]) -> Config:
    parser = argparse.ArgumentParser(prog="batch.py", description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--roadmap", type=int, help="carry sub-issues of this roadmap")
    parser.add_argument("--issues", nargs="*", help="carry only these issue numbers (space, comma or # separated)")
    parser.add_argument("--max", dest="max_merges", type=int, help="maximum merges (default: 6 for backlog, unlimited for roadmap/issues)")
    parser.add_argument("--lanes", type=int, choices=[1, 2], default=2, help="number of concurrent lanes (1 or 2)")
    parser.add_argument("--no-backlog", action="store_true", help="with --roadmap: stay idle instead of picking backlog issues")
    args = parser.parse_args(argv)
    if args.roadmap is not None and args.roadmap <= 0:
        parser.error("--roadmap must be a positive issue number")
    if args.max_merges is not None and args.max_merges <= 0:
        parser.error("--max must be positive")
    try:
        issues = parse_issues(args.issues, args.roadmap)
    except ValueError as err:
        parser.error(str(err))
    return Config(roadmap=args.roadmap, issues=issues, max_merges=args.max_merges, lanes=args.lanes, backlog=not args.no_backlog)


def main(argv: list[str] | None = None) -> int:
    config = parse_args(sys.argv[1:] if argv is None else argv)
    cwd = Path.cwd().resolve()
    try:
        root = issue.main_checkout(cwd).resolve()
    except Exception as err:
        print(f"batch must run inside the repository: {err}", file=sys.stderr)
        return 2
    if cwd != root:
        print("batch must run from the repository's main checkout", file=sys.stderr)
        return 2
    print(json.dumps(asyncio.run(BatchRunner(root, config).run()), indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
