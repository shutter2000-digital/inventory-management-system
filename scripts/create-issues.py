#!/usr/bin/env python3
"""Seed IMS GitHub issues from the committed Markdown backlog using gh CLI.

Preview by default (offline). --apply creates missing labels, milestones and
issues. Existing issues, including closed issues, are never edited or reopened.
Run only one importer at a time. Requires Python 3.9+ and a recent gh CLI.
"""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time
from dataclasses import dataclass
from urllib.parse import quote

REPO = "shutter2000-digital/inventory-management-system"
BACKLOG = Path("docs/planning/development-backlog.md")
GATES = {
    1: ("Gate 1", "Foundation and first integrated opening-to-receipt slice (IMS-018)."),
    2: ("Gate 2", "Job fulfillment slice (IMS-026)."),
    3: ("Gate 3", "Complete mandatory workflow verification (IMS-038)."),
    4: ("Gate 4", "Hardening, adoption decision, release and handover (IMS-045)."),
}
BASE_LABELS = {
    "ims": ("1d76db", "Inventory Management System workstream"),
    "priority:must": ("b60205", "Mandatory MVP acceptance"),
    "priority:should": ("fbca04", "Optional after mandatory gate"),
    "backend": ("5319e7", "Backend implementation"),
    "frontend": ("1d76db", "Frontend implementation"),
    "database": ("006b75", "Persistence and database design"),
    "security": ("b60205", "Identity, authorization or security"),
    "testing": ("0e8a16", "Verification and test infrastructure"),
    "documentation": ("0075ca", "Documentation or decision work"),
    "needs-company-validation": ("fbca04", "Company decision or approval needed"),
}
# Secondary labels are a proposed classification, not extra backlog requirements.
TAGS = {
    "backend": [2,3,6,7,8,9,11,12,14,15,16,19,20,21,22,23,27,29,30,32,34,36,39,40],
    "frontend": [4,9,10,13,17,24,25,31,33,35,37,39,40],
    "database": [3,6,11,14,15,19,20,21,22,27,29,30,42],
    "security": [6,7,8,10,14,27,28,29,30,32,33,36,37,41],
    "testing": [5,18,26,38,41,42,43],
    "documentation": [1,4,28,44,45],
    "needs-company-validation": [1,15,28,42,43,45],
}

@dataclass(frozen=True)
class Issue:
    id: str
    title: str
    epic: str
    owner: str
    reviewer: str
    priority: str
    wave: int
    deps: tuple
    traceability: str
    acceptance: str

    @property
    def number(self):
        return int(self.id[4:])

    @property
    def labels(self):
        return ["ims", f"epic:{self.epic.lower()}",
                "priority:must" if self.priority == "M" else "priority:should",
                *[tag for tag, ids in TAGS.items() if self.number in ids]]


def parse_backlog(path):
    text = path.read_text(encoding="utf-8-sig")
    # Restrict parsing to the implementation backlog; ignore other references.
    match = re.search(r"^## 5\. Implementation backlog\s*$([\s\S]*?)(?=^## 6\.)", text, re.M)
    if not match:
        raise ValueError("Cannot locate implementation backlog section (5).")
    block = match.group(1)
    issues = []
    waves = re.split(r"^### Wave ([1-4])\s*$", block, flags=re.M)
    if len(waves) != 9:
        raise ValueError("Expected exactly four Wave headings.")
    for w, section in zip(waves[1::2], waves[2::2]):
        rows = re.findall(r"^\|\s*(IMS-\d{3})\s+—\s+([^|]+)\|\s*([^|]+)\|\s*(M[1-8])\s*/\s*(M[1-8])\s*\|\s*([MS])\s*\|\s*([^|]+)\|\s*$", section, re.M)
        details = dict()
        for m in re.finditer(r"^\*\*(IMS-\d{3})\s+—\s+(.+?)\*\*\s*\n\s*- Traceability: (.+?)\n- Acceptance: (.+?)(?=\n\s*\n|\Z)", section, re.M):
            key, title, trace, acceptance = m.groups()
            if key in details:
                raise ValueError(f"Duplicate detail: {key}")
            details[key] = (title.strip(), trace.strip(), acceptance.strip())
        if set(details) != {r[0] for r in rows}:
            raise ValueError(f"Wave {w}: table/detail mismatch.")
        for key, title, epic, owner, reviewer, priority, raw_deps in rows:
            title = title.strip()
            detail_title, trace, acceptance = details[key]
            if title != detail_title or not trace or not acceptance:
                raise ValueError(f"Invalid issue details: {key}")
            raw_deps = raw_deps.strip()
            if raw_deps in ("—", "-", ""):
                deps = ()
            else:
                if not re.fullmatch(r"\d{3}(?:\s*,\s*\d{3})*", raw_deps):
                    raise ValueError(f"Invalid dependencies for {key}: {raw_deps}")
                deps = tuple("IMS-" + d.strip() for d in raw_deps.split(","))
            issues.append(Issue(key, title, epic.strip(), owner, reviewer, priority, int(w), deps, trace, acceptance))
    ids = [i.id for i in issues]
    if ids != [f"IMS-{n:03d}" for n in range(1,46)]:
        raise ValueError("Expected IMS-001 through IMS-045 in order; review parser if backlog changed.")
    seen = set()
    for i in issues:
        if len(set(i.deps)) != len(i.deps) or any(d not in seen for d in i.deps):
            raise ValueError(f"Unknown, duplicate, cyclic or out-of-order dependencies: {i.id}")
        seen.add(i.id)
    return issues


def gh(*args, payload=None):
    env = dict(os.environ, GH_PROMPT_DISABLED="1", GH_PAGER="cat")
    cmd = ["gh", *args]
    if payload is not None:
        cmd += ["--input", "-"]
    p = subprocess.run(cmd, input=json.dumps(payload, ensure_ascii=True) if payload is not None else None,
                       text=True, encoding="utf-8", capture_output=True, env=env)
    if p.returncode:
        raise RuntimeError(f"gh {' '.join(args)} failed ({p.returncode}): {p.stderr.strip() or p.stdout.strip()}")
    return p.stdout


def api(path, payload=None):
    args = ["api", "--hostname", "github.com", f"repos/{REPO}/{path}"]
    if payload is not None:
        args += ["--method", "POST"]
        # Pace sequential writes; do not blindly retry ambiguous POST failures.
        time.sleep(1.1)
    result = gh(*args, payload=payload)
    return json.loads(result) if result.strip() else None


def list_all(path):
    pages = json.loads(gh("api", "--hostname", "github.com", "--paginate", "--slurp", f"repos/{REPO}/{path}"))
    if not isinstance(pages, list) or any(not isinstance(p, list) for p in pages):
        raise RuntimeError(f"Unexpected paginated response: {path}")
    return [item for page in pages for item in page]


def find_existing(items, known_ids):
    found = {}
    for item in items:
        if "pull_request" in item:
            continue
        # Existing importer titles, conventional IMS titles, or explicit body marker.
        title = re.match(r"^\[?(IMS-\d{3})\]?(?=\s|:|—|$)", item.get("title", ""))
        marker = re.search(r"<!--\s*planning-id:\s*(IMS-\d{3})\s*-->", item.get("body") or "")
        if title and marker and title.group(1) != marker.group(1):
            raise RuntimeError(f"Conflicting planning IDs in issue #{item['number']}")
        key = (marker or title).group(1) if marker or title else None
        if key not in known_ids:
            continue
        if key in found:
            raise RuntimeError(f"Duplicate existing {key}: #{found[key]['number']} and #{item['number']}; resolve manually.")
        found[key] = item
    return found


def load_assignees(path):
    if path is None:
        return {}
    value = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(value, dict):
        raise ValueError("Assignee JSON must be an object mapping M1..M8 to GitHub usernames.")
    for member, user in value.items():
        if not re.fullmatch(r"M[1-8]", member) or not isinstance(user, str) or not re.fullmatch(r"[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?", user):
            raise ValueError(f"Invalid assignee mapping for {member}; use GitHub login without @.")
    if len({u.lower() for u in value.values()}) != len(value):
        raise ValueError("Map each member to a distinct GitHub login.")
    return value


def body(issue, existing, assignees):
    # Link actual issue numbers, never assume IMS-001 == GitHub #1.
    dependencies = "\n".join(f"- {d} — #{existing[d]['number']}" for d in issue.deps) or "None."
    owner = issue.owner + (f" (@{assignees[issue.owner]})" if issue.owner in assignees else " (proposed)")
    # Reviewer is a suggestion only, not an automatically assigned second owner.
    reviewer = issue.reviewer + (f" ({assignees[issue.reviewer]})" if issue.reviewer in assignees else " (proposed)")
    return f"""<!-- planning-id: {issue.id} -->
## Outcome
{issue.title}

## Planning
- Planning ID: `{issue.id}`
- Epic: {issue.epic}
- Delivery gate: {issue.wave}
- Priority: {'Must have' if issue.priority == 'M' else 'Should have (after mandatory gate)'}
- Owner: {owner}
- Suggested reviewer: {reviewer}

## Traceability
- {issue.traceability}
- [Development backlog](https://github.com/{REPO}/blob/main/docs/planning/development-backlog.md)
- [Agent instructions](https://github.com/{REPO}/blob/main/AGENTS.md)

## Dependencies
{dependencies}

Integration acceptance waits for dependencies. Confirm readiness and scope before starting.

## Acceptance criteria (from backlog)
- [ ] {issue.acceptance}
- [ ] Relevant negative paths, permission checks and integrity tests verified where applicable.
- [ ] Relevant docs/contracts/migrations updated; CI and peer review complete.

## Validation and evidence
- Commands and actual outcomes:
- Evidence / PR:
- Remaining company decisions or limitations:
- Reviewer outcome:

Use synthetic data only unless authorized. Do not claim company acceptance or completed tests without evidence.
"""


def apply(issues, assignees):
    gh("auth", "status", "--hostname", "github.com")
    meta = json.loads(gh("api", "--hostname", "github.com", f"repos/{REPO}"))
    if meta.get("full_name", "").lower() != REPO.lower() or meta.get("archived") or not meta.get("has_issues"):
        raise RuntimeError("Target repository unavailable, archived or issues disabled.")
    if not meta.get("permissions", {}).get("push"):
        raise RuntimeError("Write access required to set issue labels and milestones.")
    existing = find_existing(list_all("issues?state=all&per_page=100"), {i.id for i in issues})
    missing = [i for i in issues if i.id not in existing]
    print(f"Remote check: {len(existing)} existing, {len(missing)} missing.", flush=True)
    if not missing:
        return
    for login in sorted(set(assignees.values())):
        # Returns 204 for an assignable user; fails before any writes otherwise.
        gh("api", "--hostname", "github.com", f"repos/{REPO}/assignees/{quote(login, safe='')}")
    labels = {x["name"].lower() for x in list_all("labels?per_page=100")}
    milestones = {x["title"]: x for x in list_all("milestones?state=all&per_page=100")}
    for i in missing:
        if GATES[i.wave][0] in milestones and milestones[GATES[i.wave][0]].get("state") == "closed":
            raise RuntimeError(f"Milestone {GATES[i.wave][0]} is closed; review manually before seeding missing issues.")
    definitions = dict(BASE_LABELS)
    definitions.update({f"epic:{i.epic.lower()}": ("c5def5", f"IMS epic: {i.epic}") for i in issues})
    for label in sorted({l for i in missing for l in i.labels}):
        if label.lower() not in labels:
            color, description = definitions[label]
            api("labels", {"name": label, "color": color, "description": description})
            print(f"Created label: {label}", flush=True)
    for wave in sorted({i.wave for i in missing}):
        title, description = GATES[wave]
        if title not in milestones:
            milestones[title] = api("milestones", {"title": title, "description": description})
            print(f"Created milestone: {title}", flush=True)
    for issue in issues:
        if issue.id in existing:
            print(f"Skip {issue.id}: #{existing[issue.id]['number']} (existing; unchanged)", flush=True)
            continue
        payload = {"title": f"[{issue.id}] {issue.title}", "body": body(issue, existing, assignees),
                   "labels": issue.labels, "milestone": milestones[GATES[issue.wave][0]]["number"]}
        if issue.owner in assignees:
            payload["assignees"] = [assignees[issue.owner]]
        result = api("issues", payload)
        existing[issue.id] = result
        print(f"Created {issue.id}: {result['html_url']}", flush=True)
        # GitHub can silently ignore metadata if permissions insufficient.
        if not set(issue.labels).issubset({l['name'].lower() for l in result.get('labels', [])}) or (result.get('milestone') or {}).get('number') != payload['milestone']:
            raise RuntimeError(f"#{result['number']} created but metadata incomplete; review permissions and fix manually.")
        if "assignees" in payload and payload['assignees'][0].lower() not in {u['login'].lower() for u in result.get('assignees', [])}:
            raise RuntimeError(f"#{result['number']} created but assignee missing; review manually.")
    print(f"Complete: {len(missing)} issues created; {len(issues)-len(missing)} existing preserved.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--backlog", type=Path, default=BACKLOG, help="Path to committed development-backlog.md (default: relative to repo root)")
    parser.add_argument("--assignees", type=Path, help="Optional JSON mapping M1..M8 to verified GitHub logins")
    parser.add_argument("--apply", action="store_true", help="Create missing labels, milestones and issues in the IMS repository")
    args = parser.parse_args()
    try:
        issues = parse_backlog(args.backlog)
        assignees = load_assignees(args.assignees)
        print(f"Target: {REPO}\nSource: {args.backlog}\nPlan: {len(issues)} issues ({sum(i.priority=='M' for i in issues)} must, {sum(i.priority=='S' for i in issues)} should)")
        if not args.apply:
            for i in issues:
                print(f"{i.id} | Gate {i.wave} | {i.priority} | {i.owner}/{i.reviewer} | {i.title} | deps: {', '.join(i.deps) or '-'}")
            print("PREVIEW ONLY: no GitHub requests or writes. Use --apply after review.")
        else:
            apply(issues, assignees)
    except (OSError, ValueError, KeyError, RuntimeError) as exc:
        print(f"ERROR: {exc}\nIf applying, inspect GitHub then rerun; existing planning IDs are skipped. Do not run concurrent importers.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
