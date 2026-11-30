"""Read-only CI evidence collector, not an authorization or skip mechanism.

Run only from reviewed quality infrastructure. Never execute it with a
candidate-controlled interpreter, PATH, working directory or credentials.
A single qualified run is NOT proof of complete intervening run history.
"""
import datetime
import json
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


def checkout_sha(log, step, pr):
    # The pinned checkout action prints git log -1 --format=%H before
    # any candidate test executes. Only accept that exact command/output
    # inside the API-reported checkout step's time window.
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
    checkout = f"[command]/usr/bin/git checkout --progress --force refs/remotes/pull/{pr}/merge"
    command = "[command]/usr/bin/git log -1 --format=%H"
    require(lines.count(checkout) == 1 and lines.count(command) == 1)
    index = lines.index(command)
    require(lines.index(checkout) < index < len(lines) - 1)
    result = lines[index + 1]
    require(sha(result))
    return result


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


def observe(run_id, pr_number, api):
    """Observe one full Linux run through a trusted, read-only API transport."""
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
        merge = checkout_sha(api(f"{prefix}/actions/jobs/{job['id']}/logs", raw=True), checkout, pr_number)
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
        return {"mode": "shadow", "observation": "full-linux-run",
                "runId": run_id, "runNumber": run["run_number"], "jobId": job["id"],
                "base": base, "head": head, "merge": merge, "tree": tree,
                "profile": "full", "conclusion": "success",
                "historyComplete": False, "historyInterrupted": None,
                "selectionAuthorized": False}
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
    jobs = {"total_count": 1, "jobs": [{"id": 30, "run_id": 10, "run_attempt": 1,
            "name": "Draft Linux build", "status": "completed", "conclusion": "success", "steps": steps}]}
    log = "\n".join(("2026-01-01T10:00:00.1Z [command]/usr/bin/git checkout --progress --force refs/remotes/pull/7/merge",
                     "2026-01-01T10:00:00.2Z [command]/usr/bin/git log -1 --format=%H",
                     "2026-01-01T10:00:00.3Z " + merge))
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

    def unavailable(endpoint, raw=False):
        raise subprocess.CalledProcessError(1, ["gh"], output=b"fixture-secret")

    result = observe(10, 7, unavailable)
    require(result["rejectionStage"] == "run-api" and result["rejectionKind"] == "transport"
            and result["selectionAuthorized"] is False and "fixture-secret" not in json.dumps(result))
    print("PASS: fixed rejection stages and redacted transport diagnostics.")
    print("PASS: CI run, complete Linux steps, checkout merge identity and fail-closed evidence.")


if __name__ == "__main__":
    if sys.argv[1:] == ["--self-test"]:
        self_test()
    elif len(sys.argv) == 4 and sys.argv[1] == "--observe-run" and all(
            re.fullmatch(r"[1-9][0-9]{0,17}", value) for value in sys.argv[2:]):
        print(json.dumps(observe(int(sys.argv[2]), int(sys.argv[3]), github_read), sort_keys=True))
    else:
        sys.exit(2)
