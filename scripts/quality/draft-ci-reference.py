"""Read-only CI evidence collector, not an authorization or skip mechanism.

Run only from reviewed quality infrastructure. Never execute it with a
candidate-controlled interpreter, PATH, working directory or credentials.
A single qualified run is NOT proof of complete intervening run history.
"""
import datetime
import hashlib
import json
import os
import platform
from pathlib import Path
import re
import subprocess
import sys

REPOSITORY = "Snahdul/HaMi-AI-Engineering-Agent"
REPOSITORY_ID = 1461651272
WORKFLOW_ID = 421628858
WORKFLOW_PATH = ".github/workflows/dotnet.yml"
FULL_STEPS = (
    "Checkout source",
    "Test conservative draft test selection",
    "Install .NET SDK from global.json",
    "Restore CLI and JobState probe dependency graph",
    "Record resolved dependency graph (no restore)",
    "Build",
    "Verify changed C# formatting and analyzers (production and tests)",
    "Test HaMi formatter integration and source scope",
    "Validate versioned development task contract (offline)",
    "Exercise detached multi-file development scope guard (offline)",
    "Validate System.CommandLine and actor-driven retry workflow (offline)",
    "Verify exclusive developer job ownership across processes (offline)",
    "Measure offline platform contract (shadow)",
    "Verify production-verify CLI dispatch reaches reviewed contract gate (offline)",
    "Validate general C# sandbox runner input isolation (offline)",
    "Validate Docker Sandbox PoC preflight and report handling (offline)",
    "CLI help smoke test (no API key needed)",
    "Validate historical templates without model call",
    "Reject premature mandatory result fields (regression)",
    "Verify unattended replay preflight without model access",
    "Validate MVP 0.2 two-stage manifest offline",
    "Verify two-stage orchestration without model or GitHub writes",
    "Reject live workflow when API key is absent",
    "Verify persistent Windows-style settings resolver offline",
    "Verify worktree path and masked named key via config check (no API)",
    "Build trusted fixed C# test fixture",
    "Build and test real RetryBudget Coding feature fixture",
    "Validate two bounded coding tasks with real compiler, tests and correction (offline)",
    "Validate versioned execution policy without API/network access",
    "Validate task-specific retry policy (offline)",
    "Test structured file logging, decisions and defaults without API access",
    "Test Microsoft.Extensions.AI IChatClient coding adapter offline",
    "Reject live coding without API key",
)
OPTIONAL_STEPS = {"Select incremental Draft Linux tests",
                  "Generate formatting correction patch on failure (read-only CI)"}
INFRASTRUCTURE = {".github", "scripts", ".editorconfig", ".gitattributes",
                  "Directory.Build.props", "Directory.Packages.props", "global.json"}


def require(condition):
    if not condition:
        raise ValueError("CI reference evidence rejected")


def sha(value):
    return isinstance(value, str) and re.fullmatch(r"[a-f0-9]{40}", value) is not None and value != "0" * 40


def positive_id(value):
    return type(value) is int and value > 0


def identity(repository):
    return repository["id"] == REPOSITORY_ID and repository["full_name"] == REPOSITORY


def timestamp(value):
    return datetime.datetime.fromisoformat(value.replace("Z", "+00:00"))


def step_lines(log, step):
    start, end = timestamp(step["started_at"]), timestamp(step["completed_at"])
    require(start <= end)
    lines = []
    for line in log.splitlines():
        stamp, separator, message = line.partition(" ")
        if not separator:
            continue
        try:
            time = timestamp(stamp)
        except ValueError:
            continue
        # API step timestamps have second precision.
        if start <= time < end + datetime.timedelta(seconds=1):
            lines.append(message)
    return lines


def checkout_sha(log, step, pr):
    # The pinned checkout action prints git log -1 --format=%H before
    # any candidate test executes. Only accept that exact command/output
    # inside the API-reported checkout step's time window.
    lines = step_lines(log, step)
    checkout = f"[command]/usr/bin/git checkout --progress --force refs/remotes/pull/{pr}/merge"
    command = "[command]/usr/bin/git log -1 --format=%H"
    require(lines.count(checkout) == 1 and lines.count(command) == 1)
    index = lines.index(command)
    require(lines.index(checkout) < index < len(lines) - 1)
    result = lines[index + 1]
    require(sha(result))
    return result


def environment_hash(value):
    return isinstance(value, str) and re.fullmatch(r"[a-f0-9]{64}", value) is not None


def dependency_identity(assets):
    # Exclude machine-specific restore locations. Retain the resolved target
    # graph, package content hashes and relative project/library identities.
    targets, libraries = assets["targets"], assets["libraries"]
    require(isinstance(targets, dict) and bool(targets)
            and isinstance(libraries, dict) and bool(libraries))
    require(all(isinstance(target, dict) and bool(target)
                and set(target) <= libraries.keys() for target in targets.values()))
    for name, entry in libraries.items():
        require(isinstance(name, str) and "/" in name and isinstance(entry, dict))
        require(entry["type"] in ("package", "project"))
        if entry["type"] == "package":
            require(isinstance(entry["sha512"], str)
                    and re.fullmatch(r"[A-Za-z0-9+/]{86}==", entry["sha512"]) is not None)
        require(isinstance(entry["path"], str) and bool(entry["path"]))
    return {"targets": targets, "libraries": libraries,
            "projectFileDependencyGroups": assets["projectFileDependencyGroups"]}


def fingerprint(environment, graphs):
    return hashlib.sha256(json.dumps({"schema": 1, "environment": environment, "graphs": graphs},
                                     sort_keys=True, separators=(",", ":"), ensure_ascii=True)
                          .encode("ascii")).hexdigest()


def execution_environment():
    # A missing runner identity or unresolved graph cannot authorize reuse.
    require(platform.system() == "Linux" and os.environ["RUNNER_OS"] == "Linux")
    image = [os.environ[key] for key in ("ImageOS", "ImageVersion", "RUNNER_ARCH")]
    require(all(re.fullmatch(r"[A-Za-z0-9_.-]+", value) for value in image))

    def command(*args):
        return subprocess.check_output(args, text=True, timeout=15).strip()

    sdk = command("dotnet", "--version")
    require(re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:[-.][A-Za-z0-9.-]+)?", sdk) is not None)
    runtimes = []
    for line in command("dotnet", "--list-runtimes").splitlines():
        match = re.fullmatch(r"([A-Za-z0-9.]+) ([A-Za-z0-9.+-]+) \[.+\]", line)
        require(match is not None)
        runtimes.append(list(match.groups()))
    require(bool(runtimes))
    environment = {"runner": image, "machine": platform.machine(),
                   "kernel": platform.release(), "sdk": sdk,
                   "runtimes": sorted(runtimes), "git": command("git", "--version"),
                   "python": platform.python_version()}
    graphs = {}
    for project in ("src/HaMi.Agentic.Cli", "tests/HaMi.Agentic.JobState.Probe"):
        assets = json.loads((Path(project) / "obj/project.assets.json").read_text(encoding="utf-8-sig"))
        graphs[project] = dependency_identity(assets)
    return fingerprint(environment, graphs)


def require_environment_identity(log, steps):
    step = next(item for item in steps if item["name"] == "Record resolved dependency graph (no restore)")
    markers = [line for line in step_lines(log, step) if line.startswith("HAMI_ENVIRONMENT_IDENTITY=")]
    require(len(markers) == 1)
    value = markers[0].split("=", 1)[1]
    require(environment_hash(value))
    return value


def require_full_probe(log, step):
    # A successful job or step alone must never turn a selective probe
    # invocation into a full reference. Bind the execution markers to the
    # actual probe step, not the separate platform-contract or other steps.
    lines = step_lines(log, step)
    starts = [line for line in lines if line.startswith("PROBE_START:")]
    passes = [line for line in lines if line.startswith("PROBE_PASS:")]
    require(starts == ["PROBE_START: full"]
            and len(passes) == 1
            and re.fullmatch(r"PROBE_PASS: full; elapsedMs=[0-9]+", passes[0]) is not None
            and lines.index(starts[0]) < lines.index(passes[0])
            and not any(line.startswith("PROBE_SELECTION_PASS:") for line in lines))


def require_selective_probe(log, steps, probe):
    selections = [step for step in steps if step["name"] == "Select incremental Draft Linux tests"]
    require(len(selections) == 1 and selections[0]["conclusion"] == "success")
    scope = step_lines(log, selections[0])
    records = [line for line in scope if line.startswith("HAMI_SHADOW_PLAN=")]
    require(len(records) == 1)
    plan = json.loads(records[0].split("=", 1)[1])
    groups = plan["groups"]
    require(plan["profile"] == "groups" and plan["mode"] == "shadow"
            and plan["selectionAuthorized"] is False
            and positive_id(plan["referenceRunId"]) and positive_id(plan["effectiveReferenceRunId"])
            and isinstance(groups, list) and 0 < len(groups) <= 64
            and all(isinstance(group, str) and re.fullmatch(r"[a-z][a-z0-9-]*", group)
                    for group in groups)
            and len(groups) == len(set(groups))
            and scope.count("Draft test profile: groups (" + ",".join(groups) + ")") == 1)
    lines = step_lines(log, probe)
    markers = [line for line in lines if line.startswith(("PROBE_START:", "PROBE_GROUP_START:",
               "PROBE_GROUP_PASS:", "PROBE_PASS:", "PROBE_SELECTION_PASS:"))]
    require(len(markers) == 4 * len(groups) + 1)
    for index, group in enumerate(groups):
        start, group_start, group_pass, passed = markers[index * 4:index * 4 + 4]
        require(start == "PROBE_START: " + group and group_start == "PROBE_GROUP_START: " + group
                and re.fullmatch(r"PROBE_GROUP_PASS: " + re.escape(group)
                                 + r"; elapsedMs=[0-9]+(?:; scenarios=[0-9]+)?", group_pass)
                and re.fullmatch(r"PROBE_PASS: " + re.escape(group) + r"; elapsedMs=[0-9]+", passed))
    require(markers[-1] == "PROBE_SELECTION_PASS: " + ",".join(groups))
    return plan, groups


def reviewed_infrastructure(entries):
    require(entries["truncated"] is False)
    paths = [entry["path"] for entry in entries["tree"]]
    require(len(paths) == len(set(paths)))
    selected = {entry["path"]: (entry["mode"], entry["type"], entry["sha"])
                for entry in entries["tree"] if entry["path"] in INFRASTRUCTURE}
    require({".github", "scripts", ".editorconfig", "Directory.Build.props",
             "Directory.Packages.props", "global.json"} <= selected.keys())
    require(all(sha(item[2]) for item in selected.values()))
    return selected


def observe(run_id, pr_number, api, allow_selective=False):
    """Observe a Full run, or explicitly collect separately typed selective evidence."""
    stage = "input"
    try:
        require(positive_id(run_id) and positive_id(pr_number))
        prefix = f"repos/{REPOSITORY}"
        stage = "run-api"
        run = api(f"{prefix}/actions/runs/{run_id}")
        stage = "run-identity"
        require(run["id"] == run_id and run["workflow_id"] == WORKFLOW_ID
                and run["event"] == "pull_request" and run["run_attempt"] == 1
                and run["status"] == "completed" and run["conclusion"] == "success"
                and identity(run["repository"]) and identity(run["head_repository"])
                and run["path"].split("@", 1)[0] == WORKFLOW_PATH
                and positive_id(run["run_number"]))
        stage = "pull-request-identity"
        prs = run["pull_requests"]
        require(len(prs) == 1 and prs[0]["number"] == pr_number)
        pr = prs[0]
        require(pr["head"]["repo"]["id"] == REPOSITORY_ID
                and pr["base"]["repo"]["id"] == REPOSITORY_ID
                and pr["base"]["ref"] == "main")
        head, base = pr["head"]["sha"], pr["base"]["sha"]
        require(sha(head) and sha(base) and run["head_sha"] == head)

        stage = "jobs-api"
        jobs = api(f"{prefix}/actions/runs/{run_id}/attempts/1/jobs?per_page=100")
        stage = "jobs-inventory"
        require(jobs["total_count"] == len(jobs["jobs"]) < 100)
        linux = [job for job in jobs["jobs"] if job["name"] in ("Draft Linux build", "build")]
        require(len(linux) == 1)
        job = linux[0]
        stage = "job-identity"
        require(positive_id(job["id"]) and job["run_id"] == run_id
                and job["run_attempt"] == 1 and job["status"] == "completed"
                and job["conclusion"] == "success")
        stage = "step-coverage"
        steps = job["steps"]
        names = [step["name"] for step in steps]
        require(len(names) == len(set(names)))
        require([name for name in names if name in FULL_STEPS] == list(FULL_STEPS))
        require(all(step["status"] == "completed" and step["conclusion"] == "success"
                    for step in steps if step["name"] in FULL_STEPS))
        require(all(step["name"] in FULL_STEPS or step["name"] in OPTIONAL_STEPS
                    or step["name"] in ("Set up job", "Complete job",
                                        "Post Checkout source", "Post Install .NET SDK from global.json")
                    for step in steps))
        require(all(step["status"] == "completed" and step["conclusion"] in ("success", "skipped")
                    for step in steps))
        require(all(step["conclusion"] == "success" for step in steps
                    if step["name"] not in OPTIONAL_STEPS))
        stage = "checkout-log"
        checkout = next(step for step in steps if step["name"] == "Checkout source")
        log = api(f"{prefix}/actions/jobs/{job['id']}/logs", raw=True)
        merge = checkout_sha(log, checkout, pr_number)
        stage = "full-probe-evidence"
        probe = next(step for step in steps if step["name"] ==
                     "Verify exclusive developer job ownership across processes (offline)")
        selection_plan, executed = None, None
        if (allow_selective is True and job["name"] == "Draft Linux build"
                and any(line.startswith("PROBE_SELECTION_PASS:") for line in step_lines(log, probe))):
            stage = "selective-probe-evidence"
            selection_plan, executed = require_selective_probe(log, steps, probe)
        else:
            require_full_probe(log, probe)
        stage = "environment-identity"
        environment = require_environment_identity(log, steps)
        stage = "merge-api"
        commit = api(f"{prefix}/git/commits/{merge}")
        stage = "merge-identity"
        require(commit["sha"] == merge and [parent["sha"] for parent in commit["parents"]] == [base, head])
        tree = commit["tree"]["sha"]
        stage = "base-api"
        base_commit = api(f"{prefix}/git/commits/{base}")
        stage = "tree-identity"
        require(base_commit["sha"] == base and sha(tree) and sha(base_commit["tree"]["sha"]))
        stage = "infrastructure-identity"
        require(reviewed_infrastructure(api(f"{prefix}/git/trees/{tree}"))
                == reviewed_infrastructure(api(f"{prefix}/git/trees/{base_commit['tree']['sha']}")))
        result = {"mode": "shadow", "observation": "full-linux-run",
                  "runId": run_id, "runNumber": run["run_number"], "jobId": job["id"],
                  "base": base, "head": head, "merge": merge, "tree": tree,
                  "profile": "full", "conclusion": "success",
                  "environmentIdentity": environment,
                  "historyComplete": False, "historyInterrupted": None,
                  "selectionAuthorized": False}
        if selection_plan is not None:
            stage = "selective-identity"
            require(selection_plan["base"] == base and selection_plan["currentMerge"] == merge
                    and selection_plan["currentTree"] == tree
                    and selection_plan["environmentIdentity"] == environment
                    and type(selection_plan["currentRunId"]) is int
                    and selection_plan["currentRunId"] == run_id)
            result.update(observation="selective-linux-run", profile="groups",
                          selectionPlan=selection_plan, executedGroups=executed)
        return result
    except (KeyError, TypeError, AttributeError, IndexError, OSError, ValueError,
            OverflowError, subprocess.SubprocessError) as error:
        # Only fixed stage names and error categories; never expose raw API
        # responses, exception messages, logs, credentials or command output.
        kind = ("transport" if isinstance(error, (OSError, subprocess.SubprocessError))
                else "missing-field" if isinstance(error, KeyError)
                else "invalid-evidence")
        return {"mode": "shadow", "observation": "unqualified", "profile": "full",
                "historyComplete": False, "selectionAuthorized": False,
                "rejectionStage": stage, "rejectionKind": kind}



# A bounded, deliberately conservative history window. Missing/deleted runs,
# ambiguous PR identity or any retry/interruption cause full fallback.
# This is an observation, not an authorization to skip a CI gate.
MAX_HISTORY_DISTANCE = 20


def run_identity(run, pr_number=None):
    require(positive_id(run["id"]) and positive_id(run["run_number"])
            and run["workflow_id"] == WORKFLOW_ID
            and run["path"].split("@", 1)[0] == WORKFLOW_PATH
            and identity(run["repository"]) and identity(run["head_repository"])
            and run["event"] == "pull_request" and run["run_attempt"] == 1)
    prs = run["pull_requests"]
    require(len(prs) == 1 and positive_id(prs[0]["number"]))
    pr = prs[0]
    require(pr_number is None or pr["number"] == pr_number)
    require(pr["head"]["repo"]["id"] == REPOSITORY_ID
            and pr["base"]["repo"]["id"] == REPOSITORY_ID
            and pr["base"]["ref"] == "main")
    head, base = pr["head"]["sha"], pr["base"]["sha"]
    require(sha(head) and sha(base) and run["head_sha"] == head)
    return (run["id"], run["run_number"], pr["number"], head, base,
            run["status"], run["conclusion"])


def observe_history(reference_id, current_id, pr_number, api, verify_selective=None):
    stage = "reference"
    try:
        require(all(positive_id(value) for value in (reference_id, current_id, pr_number))
                and reference_id != current_id)
        reference = observe(reference_id, pr_number, api)
        require(reference["observation"] == "full-linux-run")
        prefix = f"repos/{REPOSITORY}"
        stage = "current-run"
        current = run_identity(api(f"{prefix}/actions/runs/{current_id}"), pr_number)
        require(current[0] == current_id and current[4] == reference["base"]
                and current[3] != reference["head"]
                and current[5:] == ("in_progress", None))
        first, last = reference["runNumber"], current[1]
        stage = "history-window"
        require(0 < last - first <= MAX_HISTORY_DISTANCE)

        def inventory():
            response = api(f"{prefix}/actions/workflows/{WORKFLOW_ID}/runs?per_page=100&page=1")
            runs = response["workflow_runs"]
            require(type(response["total_count"]) is int
                    and len(runs) <= 100 and response["total_count"] >= len(runs))
            require(all(positive_id(run["run_number"]) and positive_id(run["id"]) for run in runs))
            numbers = [run["run_number"] for run in runs]
            ids = [run["id"] for run in runs]
            require(len(numbers) == len(set(numbers)) and len(ids) == len(set(ids)))
            selected = {run["run_number"]: run_identity(run)
                        for run in runs if first <= run["run_number"] <= last}
            require(set(selected) == set(range(first, last + 1)))
            require(selected[first] == (reference_id, first, pr_number, reference["head"],
                                        reference["base"], "completed", "success"))
            require(selected[last] == current)
            return selected

        stage = "history-inventory"
        initial = inventory()
        previous = reference["head"]
        qualified = [reference_id]
        effective = reference

        def ancestor(older, newer):
            if older == newer:
                return
            result = api(f"{prefix}/compare/{older}...{newer}")
            require(result["status"] == "ahead" and result["behind_by"] == 0
                    and result["base_commit"]["sha"] == older
                    and result["merge_base_commit"]["sha"] == older)

        for number in range(first + 1, last):
            stage = "intervening-run"
            run = initial[number]
            # Even unrelated runs must have an unambiguous identity and be
            # terminal, successful first attempts in this conservative pilot.
            require(run[5:] == ("completed", "success"))
            if run[2] != pr_number:
                continue
            stage = "intervening-full-coverage"
            proof = observe(run[0], pr_number, api, allow_selective=verify_selective is not None)
            require(proof["observation"] in ("full-linux-run", "selective-linux-run")
                    and proof["runNumber"] == number and proof["head"] == run[3]
                    and proof["base"] == reference["base"] == run[4])
            stage = "intervening-environment-identity"
            require(proof["environmentIdentity"] == reference["environmentIdentity"])
            if proof["observation"] == "selective-linux-run":
                stage = "intervening-selective-coverage"
                require(verify_selective is not None and verify_selective(reference, effective, proof) is True)
            stage = "intervening-ancestry"
            ancestor(previous, run[3])
            previous = run[3]
            qualified.append(run[0])
            effective = proof
        stage = "current-ancestry"
        ancestor(previous, current[3])
        stage = "history-stability"
        require(inventory() == initial)
        require(run_identity(api(f"{prefix}/actions/runs/{current_id}"), pr_number) == current)
        result = {"mode": "shadow", "observation": "qualified-history-window",
                "referenceRunId": reference_id, "currentRunId": current_id,
                "referenceRunNumber": first, "currentRunNumber": last,
                "qualifiedRunIds": qualified, "base": reference["base"],
                "head": reference["head"], "merge": reference["merge"],
                "tree": reference["tree"], "currentHead": current[3],
                "profile": "full", "conclusion": "success",
                "environmentIdentity": reference["environmentIdentity"],
                "historyComplete": True, "historyInterrupted": False,
                "selectionAuthorized": False}
        if effective["runId"] != reference_id:
            result["effectiveReference"] = {key: effective[key] for key in
                                            ("runId", "base", "head", "merge", "tree", "profile")}
        return result
    except (KeyError, TypeError, AttributeError, IndexError, OSError, ValueError,
            OverflowError, subprocess.SubprocessError):
        return {"mode": "shadow", "observation": "unqualified-history",
                "profile": "full", "historyComplete": False,
                "historyInterrupted": None, "selectionAuthorized": False,
                "rejectionStage": stage}


def github_read(endpoint, raw=False):
    # All endpoints are constructed from fixed repository identity, validated
    # numeric IDs and SHA values. No URL from an API response is followed here.
    data = subprocess.check_output(
        ["gh", "api", "--hostname", "github.com", "--method", "GET", endpoint],
        stderr=subprocess.DEVNULL, timeout=30)
    require(len(data) <= 16 * 1024 * 1024)
    return data.decode("utf-8", errors="strict") if raw else json.loads(data)


def self_test():
    import copy
    base, head, merge, tree, base_tree = (character * 40 for character in "abcde")
    repo = {"id": REPOSITORY_ID, "full_name": REPOSITORY}
    prefix = f"repos/{REPOSITORY}"
    run = {"id": 10, "run_number": 20, "workflow_id": WORKFLOW_ID, "event": "pull_request",
           "run_attempt": 1, "status": "completed", "conclusion": "success",
           "repository": repo, "head_repository": repo, "path": WORKFLOW_PATH,
           "head_sha": head, "pull_requests": [{"number": 7,
               "head": {"repo": repo, "sha": head},
               "base": {"repo": repo, "ref": "main", "sha": base}}]}
    steps = [{"name": name, "status": "completed", "conclusion": "success",
              "started_at": "2026-01-01T10:00:00Z",
              "completed_at": "2026-01-01T10:00:01Z"} for name in FULL_STEPS]
    environment = "a" * 64
    dependency_step = next(step for step in steps if step["name"] == "Record resolved dependency graph (no restore)")
    dependency_step.update(started_at="2026-01-01T10:00:20Z", completed_at="2026-01-01T10:00:22Z")
    probe_step = next(step for step in steps if step["name"] ==
                      "Verify exclusive developer job ownership across processes (offline)")
    probe_step.update(started_at="2026-01-01T10:01:00Z", completed_at="2026-01-01T10:01:05Z")
    jobs = {"total_count": 1, "jobs": [{"id": 30, "run_id": 10, "run_attempt": 1,
            "name": "Draft Linux build", "status": "completed", "conclusion": "success", "steps": steps}]}
    log = "\n".join(("2026-01-01T10:00:00.1Z [command]/usr/bin/git checkout --progress --force refs/remotes/pull/7/merge",
                     "2026-01-01T10:00:00.2Z [command]/usr/bin/git log -1 --format=%H",
                     "2026-01-01T10:00:00.3Z " + merge,
                     "2026-01-01T10:00:21.0Z HAMI_ENVIRONMENT_IDENTITY=" + environment,
                     "2026-01-01T10:01:00.1Z PROBE_START: full",
                     "2026-01-01T10:01:04.9Z PROBE_PASS: full; elapsedMs=4800"))
    infrastructure = {"truncated": False, "tree": [
        {"path": name, "mode": "040000" if name in (".github", "scripts") else "100644",
         "type": "tree" if name in (".github", "scripts") else "blob", "sha": "f" * 40}
        for name in sorted(INFRASTRUCTURE)]}
    responses = {f"{prefix}/actions/runs/10": run,
                 f"{prefix}/actions/runs/10/attempts/1/jobs?per_page=100": jobs,
                 f"{prefix}/actions/jobs/30/logs": log,
                 f"{prefix}/git/commits/{merge}": {"sha": merge, "parents": [{"sha": base}, {"sha": head}], "tree": {"sha": tree}},
                 f"{prefix}/git/commits/{base}": {"sha": base, "tree": {"sha": base_tree}},
                 f"{prefix}/git/trees/{tree}": infrastructure,
                 f"{prefix}/git/trees/{base_tree}": copy.deepcopy(infrastructure)}

    def evaluate(data):
        return observe(10, 7, lambda endpoint, raw=False: data[endpoint])

    result = evaluate(responses)
    require(result["observation"] == "full-linux-run" and result["merge"] == merge
            and result["historyComplete"] is False and result["selectionAuthorized"] is False)

    def rejected(edit, stage=None, kind=None):
        data = copy.deepcopy(responses)
        edit(data)
        result = evaluate(data)
        require(result["observation"] == "unqualified"
                and result["profile"] == "full"
                and result["historyComplete"] is False
                and result["selectionAuthorized"] is False
                and result["rejectionStage"] and result["rejectionKind"])
        if stage is not None:
            require(result["rejectionStage"] == stage)
        if kind is not None:
            require(result["rejectionKind"] == kind)

    r = f"{prefix}/actions/runs/10"
    j = f"{prefix}/actions/runs/10/attempts/1/jobs?per_page=100"
    l = f"{prefix}/actions/jobs/30/logs"
    for key, value in (("conclusion", "failure"), ("run_attempt", 2),
                       ("workflow_id", 1), ("event", "workflow_dispatch"),
                       ("head_sha", "f" * 40), ("pull_requests", [])):
        rejected(lambda data: data[r].update({key: value}))
    rejected(lambda data: data[j].update(total_count=2), "jobs-inventory", "invalid-evidence")
    rejected(lambda data: data[j]["jobs"][0]["steps"][-1].update(conclusion="skipped"), "step-coverage")
    rejected(lambda data: data[j]["jobs"][0]["steps"].pop())
    rejected(lambda data: data.update({l: log + "\n" + log}))
    rejected(lambda data: data.update({l: log.replace("10:00:00", "10:01:00")}))
    rejected(lambda data: data[f"{prefix}/git/commits/{merge}"].update(parents=[{"sha": head}, {"sha": base}]))
    rejected(lambda data: data[f"{prefix}/git/trees/{base_tree}"]["tree"][0].update(sha="1" * 40),
             "infrastructure-identity", "invalid-evidence")
    rejected(lambda data: data[f"{prefix}/git/trees/{tree}"].update(truncated=True))
    rejected(lambda data: data.pop(l), "checkout-log", "missing-field")
    rejected(lambda data: data.update({l: log.replace("PROBE_PASS: full", "PROBE_PASS: budget-rules")}),
             "full-probe-evidence", "invalid-evidence")
    rejected(lambda data: data.update({l: log.replace("PROBE_START: full", "PROBE_START: budget-rules")}),
             "full-probe-evidence", "invalid-evidence")
    rejected(lambda data: data.update({l: log.replace("10:01:04.9Z", "10:02:04.9Z")}),
             "full-probe-evidence", "invalid-evidence")
    rejected(lambda data: data.update({l: log + "\n2026-01-01T10:01:05.0Z PROBE_SELECTION_PASS: budget-rules"}),
             "full-probe-evidence", "invalid-evidence")
    rejected(lambda data: data.update({l: log + "\n2026-01-01T10:01:05.0Z PROBE_PASS: full; elapsedMs=4800"}),
             "full-probe-evidence", "invalid-evidence")
    print("PASS: selective, missing, duplicate and out-of-step probe evidence cannot qualify as Full.")

    def unavailable(endpoint, raw=False):
        raise subprocess.CalledProcessError(1, ["gh"], output=b"fixture-secret")

    result = observe(10, 7, unavailable)
    require(result["rejectionStage"] == "run-api" and result["rejectionKind"] == "transport"
            and result["selectionAuthorized"] is False and "fixture-secret" not in json.dumps(result))
    rejected(lambda data: data.update({l: log.replace("HAMI_ENVIRONMENT_IDENTITY=", "missing=")}),
             "environment-identity", "invalid-evidence")
    rejected(lambda data: data.update({l: log + "\n2026-01-01T10:00:21.1Z HAMI_ENVIRONMENT_IDENTITY=" + environment}),
             "environment-identity", "invalid-evidence")
    rejected(lambda data: data.update({l: log.replace("10:00:21.0Z", "10:00:30.0Z")}),
             "environment-identity", "invalid-evidence")
    assets = {"targets": {"net11.0": {"Example/1.0": {"type": "package"}}},
              "libraries": {"Example/1.0": {"type": "package", "path": "example/1.0",
                            "sha512": "A" * 86 + "=="}},
              "projectFileDependencyGroups": {"net11.0": ["Example >= 1.0"]},
              "packageFolders": {"/machine/one": {}}}
    graph = dependency_identity(assets)
    baseline = fingerprint({"sdk": "11.0.100", "image": "one"}, graph)
    require(environment_hash(baseline))
    require(dependency_identity(dict(assets, packageFolders={"/machine/two": {}})) == graph)
    changed = copy.deepcopy(assets)
    changed["libraries"]["Example/1.0"]["sha512"] = "B" * 86 + "=="
    require(fingerprint({"sdk": "11.0.100", "image": "one"}, dependency_identity(changed)) != baseline)
    require(fingerprint({"sdk": "11.0.101", "image": "one"}, graph) != baseline)
    require(fingerprint({"sdk": "11.0.100", "image": "two"}, graph) != baseline)
    print("PASS: normalized dependency, SDK and runner identity; missing or duplicate evidence rejected.")
    print("PASS: fixed rejection stages and redacted transport diagnostics.")
    print("PASS: CI run, complete Linux steps, checkout merge identity and fail-closed evidence.")


    # A positive complete history window and conservative rejection fixtures.
    current = copy.deepcopy(run)
    current.update(id=12, run_number=22, status="in_progress", conclusion=None,
                   head_sha="9" * 40)
    current["pull_requests"][0]["head"]["sha"] = current["head_sha"]
    unrelated = copy.deepcopy(run)
    unrelated.update(id=11, run_number=21)
    unrelated["pull_requests"][0]["number"] = 8
    current_endpoint = f"{prefix}/actions/runs/12"
    history_endpoint = f"{prefix}/actions/workflows/{WORKFLOW_ID}/runs?per_page=100&page=1"
    compare_endpoint = f"{prefix}/compare/{head}...{current['head_sha']}"
    history = copy.deepcopy(responses)
    history.update({current_endpoint: current,
                    history_endpoint: {"total_count": 3, "workflow_runs": [current, unrelated, run]},
                    compare_endpoint: {"status": "ahead", "behind_by": 0,
                                       "base_commit": {"sha": head},
                                       "merge_base_commit": {"sha": head}}})

    def evaluate_history(data):
        return observe_history(10, 12, 7, lambda endpoint, raw=False: data[endpoint])

    result = evaluate_history(history)
    require(result["observation"] == "qualified-history-window"
            and result["historyComplete"] is True and result["historyInterrupted"] is False
            and result["qualifiedRunIds"] == [10] and result["selectionAuthorized"] is False)

    def rejected_history(edit, stage):
        data = copy.deepcopy(history)
        edit(data)
        result = evaluate_history(data)
        require(result["observation"] == "unqualified-history" and result["profile"] == "full"
                and result["historyComplete"] is False and result["selectionAuthorized"] is False
                and result["rejectionStage"] == stage)

    rejected_history(lambda data: data[history_endpoint]["workflow_runs"].pop(1), "history-inventory")
    rejected_history(lambda data: data[history_endpoint]["workflow_runs"][1].update(conclusion="cancelled"),
                     "intervening-run")
    rejected_history(lambda data: data[history_endpoint]["workflow_runs"][1].update(run_attempt=2),
                     "history-inventory")
    rejected_history(lambda data: data[history_endpoint]["workflow_runs"][1]["pull_requests"].clear(),
                     "history-inventory")
    rejected_history(lambda data: data[history_endpoint]["workflow_runs"][1]["pull_requests"][0].update(number=7),
                     "intervening-full-coverage")
    rejected_history(lambda data: data[current_endpoint]["pull_requests"][0]["base"].update(sha="8" * 40),
                     "current-run")
    rejected_history(lambda data: data[compare_endpoint].update(behind_by=1), "current-ancestry")
    rejected_history(lambda data: data[current_endpoint].update(run_number=100), "history-window")
    rejected_history(lambda data: data.pop(history_endpoint), "history-inventory")

    calls = 0

    def unstable(endpoint, raw=False):
        nonlocal calls
        data = copy.deepcopy(history[endpoint])
        if endpoint == history_endpoint:
            calls += 1
            if calls == 2:
                data["workflow_runs"][1]["conclusion"] = "failure"
        return data

    result = observe_history(10, 12, 7, unstable)
    require(result["rejectionStage"] == "history-stability" and result["historyComplete"] is False)
    print("PASS: bounded complete CI history, interrupted/missing runs and stable snapshot fallback.")

    selected = copy.deepcopy(run)
    selected_head, selected_merge, selected_tree = ("6" * 40, "7" * 40, "8" * 40)
    selected.update(id=11, run_number=21, head_sha=selected_head)
    selected["pull_requests"][0]["head"]["sha"] = selected_head
    selected_jobs = copy.deepcopy(jobs)
    selected_job = selected_jobs["jobs"][0]
    selected_job.update(id=31, run_id=11)
    selected_job["steps"].insert(1, {"name": "Select incremental Draft Linux tests",
                                    "status": "completed", "conclusion": "success",
                                    "started_at": "2026-01-01T10:00:10Z",
                                    "completed_at": "2026-01-01T10:00:11Z"})
    plan = {"mode": "shadow", "profile": "groups", "selectionAuthorized": False,
            "base": base, "currentMerge": selected_merge, "currentTree": selected_tree,
            "referenceRunId": 10, "effectiveReferenceRunId": 10, "currentRunId": 11,
            "environmentIdentity": environment, "groups": ["budget-rules"]}
    selected_log = "\n".join((log.splitlines()[0], log.splitlines()[1],
                    "2026-01-01T10:00:00.3Z " + selected_merge,
                    "2026-01-01T10:00:21.0Z HAMI_ENVIRONMENT_IDENTITY=" + environment,
                    "2026-01-01T10:00:10.1Z HAMI_SHADOW_PLAN=" + json.dumps(plan),
                    "2026-01-01T10:00:10.2Z Draft test profile: groups (budget-rules)",
                    "2026-01-01T10:01:00.1Z PROBE_START: budget-rules",
                    "2026-01-01T10:01:00.2Z PROBE_GROUP_START: budget-rules",
                    "2026-01-01T10:01:00.3Z PROBE_GROUP_PASS: budget-rules; elapsedMs=39",
                    "2026-01-01T10:01:00.4Z PROBE_PASS: budget-rules; elapsedMs=41",
                    "2026-01-01T10:01:00.5Z PROBE_SELECTION_PASS: budget-rules"))
    extended = copy.deepcopy(history)
    extended[history_endpoint]["workflow_runs"][1] = selected
    extended.update({f"{prefix}/actions/runs/11": selected,
                     f"{prefix}/actions/runs/11/attempts/1/jobs?per_page=100": selected_jobs,
                     f"{prefix}/actions/jobs/31/logs": selected_log,
                     f"{prefix}/git/commits/{selected_merge}": {"sha": selected_merge,
                         "parents": [{"sha": base}, {"sha": selected_head}], "tree": {"sha": selected_tree}},
                     f"{prefix}/git/trees/{selected_tree}": infrastructure})
    for older, newer in ((head, selected_head), (selected_head, current["head_sha"])):
        extended[f"{prefix}/compare/{older}...{newer}"] = {"status": "ahead", "behind_by": 0,
            "base_commit": {"sha": older}, "merge_base_commit": {"sha": older}}
    transport = lambda endpoint, raw=False: extended[endpoint]
    require(observe(11, 7, transport)["observation"] == "unqualified")
    selective = observe(11, 7, transport, allow_selective=True)
    require(selective["observation"] == "selective-linux-run" and selective["profile"] == "groups")
    require(observe_history(10, 12, 7, transport)["observation"] == "unqualified-history")
    calls = []

    def verify(anchor, previous, candidate):
        calls.append((anchor["runId"], previous["runId"], candidate["runId"]))
        return candidate["executedGroups"] == ["budget-rules"]

    covered = observe_history(10, 12, 7, transport, verify)
    require(covered["observation"] == "qualified-history-window"
            and covered["qualifiedRunIds"] == [10, 11] and calls == [(10, 10, 11)]
            and covered["effectiveReference"]["runId"] == 11
            and covered["effectiveReference"]["profile"] == "groups"
            and covered["merge"] == merge and covered["profile"] == "full")
    require(observe_history(10, 12, 7, transport, lambda *_: False)["rejectionStage"]
            == "intervening-selective-coverage")
    for marker in ("PROBE_GROUP_PASS: budget-rules", "PROBE_SELECTION_PASS: budget-rules",
                   "Draft test profile: groups (budget-rules)"):
        broken = dict(extended)
        broken[f"{prefix}/actions/jobs/31/logs"] = selected_log.replace(marker, "missing " + marker)
        require(observe(11, 7, lambda endpoint, raw=False: broken[endpoint], allow_selective=True)
                ["observation"] == "unqualified")
    different_environment = "b" * 64
    changed = dict(extended)
    changed[f"{prefix}/actions/jobs/31/logs"] = selected_log.replace(environment, different_environment)
    require(observe_history(10, 12, 7, lambda endpoint, raw=False: changed[endpoint], verify)
            ["rejectionStage"] == "intervening-environment-identity")
    print("PASS: selective coverage requires separate evidence and independent replay.")


if __name__ == "__main__":
    if sys.argv[1:] == ["--self-test"]:
        self_test()
    elif sys.argv[1:] == ["--environment-identity"]:
        try:
            print(execution_environment())
        except (KeyError, TypeError, AttributeError, OSError, ValueError, subprocess.SubprocessError):
            sys.exit(1)
    elif len(sys.argv) == 4 and sys.argv[1] == "--observe-run" and all(
            re.fullmatch(r"[1-9][0-9]{0,17}", value) for value in sys.argv[2:]):
        print(json.dumps(observe(int(sys.argv[2]), int(sys.argv[3]), github_read), sort_keys=True))
    elif len(sys.argv) == 5 and sys.argv[1] == "--observe-history" and all(
            re.fullmatch(r"[1-9][0-9]{0,17}", value) for value in sys.argv[2:]):
        print(json.dumps(observe_history(*(int(value) for value in sys.argv[2:]), github_read),
                         sort_keys=True))
    else:
        sys.exit(2)
