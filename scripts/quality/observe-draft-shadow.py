"""Read-only Draft shadow composition for the public HaMi Agent repository.

This entry point is extracted from the protected base, never from a candidate.
Shadow observation remains diagnostic. The separate CI output entry point
is disabled until an explicit reviewed activation.
"""
import json
import os
import re
import runpy
import subprocess
import sys
import urllib.request
from pathlib import Path

REPOSITORY = "Snahdul/HaMi-AI-Engineering-Agent"
PREFIX = "repos/" + REPOSITORY
WORKFLOW_ID = 421628858
MAX_BYTES = 16 * 1024 * 1024
FILES = ("observe-draft-shadow.py", "select-draft-tests.py", "draft-ci-reference.py")
# Owner activation requires a separately reviewed change after real shadow
# acceptance. Neither a PR label nor candidate-supplied JSON enables this.
SELECTIVE_DRAFT_ENABLED = False


def require(condition):
    if not condition:
        raise ValueError("Invalid shadow context")


def api_url(endpoint):
    require(isinstance(endpoint, str) and endpoint.startswith(PREFIX + "/"))
    suffix = endpoint[len(PREFIX) + 1:]
    # The existing observer uses GitHub's exact SHA...SHA comparison route.
    # Allow it explicitly; all other routes remain narrowly allowlisted.
    routes = (
        r"actions/runs/[1-9][0-9]*",
        r"actions/runs/[1-9][0-9]*/attempts/1/jobs\?per_page=100",
        r"actions/jobs/[1-9][0-9]*/logs",
        r"actions/workflows/421628858/runs\?per_page=100&page=1",
        r"git/commits/[0-9a-f]{40}",
        r"git/trees/[0-9a-f]{40}",
        r"compare/[0-9a-f]{40}\.\.\.[0-9a-f]{40}",
    )
    require(any(re.fullmatch(route, suffix) for route in routes))
    return "https://api.github.com/" + endpoint


class HttpsRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        require(newurl.startswith("https://"))
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def public_read(endpoint, raw=False):
    # No authentication, GitHub token, secret or write permission is needed.
    # API/log failures and public rate limits are conservative Full fallbacks.
    request = urllib.request.Request(api_url(endpoint), headers={
        "Accept": "application/vnd.github+json",
        "User-Agent": "HaMi-Draft-Shadow",
        "X-GitHub-Api-Version": "2022-11-28",
    }, method="GET")
    opener = urllib.request.build_opener(HttpsRedirect())
    with opener.open(request, timeout=12) as response:
        require(response.geturl().startswith("https://"))
        data = response.read(MAX_BYTES + 1)
    require(len(data) <= MAX_BYTES)
    result = data.decode("utf-8", errors="strict")
    return result if raw else json.loads(result)


def select_reference(runs, current, identity):
    require(type(runs["total_count"]) is int and isinstance(runs["workflow_runs"], list))
    inventory = runs["workflow_runs"]
    require(len(inventory) <= 100 and runs["total_count"] >= len(inventory))
    numbers = [run["run_number"] for run in inventory]
    ids = [run["id"] for run in inventory]
    require(all(type(value) is int and value > 0 for value in numbers + ids))
    require(len(numbers) == len(set(numbers)) and len(ids) == len(set(ids)))
    candidates = []
    for run in inventory:
        if run["run_number"] >= current[1] or run["event"] != "pull_request":
            continue
        prs = run["pull_requests"]
        if not any(pr["number"] == current[2] for pr in prs):
            continue
        value = identity(run, current[2])
        if (value[4] == current[4] and value[3] != current[3]
                and value[5:] == ("completed", "success")):
            candidates.append(value)
    # Do not silently search past a rejected candidate for a convenient PASS.
    # observe_history verifies the chosen reference and the complete window.
    return max(candidates, key=lambda value: value[1])[0] if candidates else None


def git(*args):
    return subprocess.check_output(["git", "--no-replace-objects", *args],
                                   stderr=subprocess.DEVNULL, timeout=15)


def fallback(reason):
    return {"mode": "shadow", "profile": "full", "reason": reason,
            "selectionAuthorized": False}


def observe():
    try:
        require(os.environ.get("GITHUB_REPOSITORY") == REPOSITORY
                and os.environ.get("GITHUB_REPOSITORY_ID") == "1461651272"
                and os.environ.get("GITHUB_RUN_ATTEMPT") == "1"
                and os.environ.get("GITHUB_EVENT_NAME") == "pull_request")
        event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
        base = event["pull_request"]["base"]["sha"]
        merge = os.environ["GITHUB_SHA"]
        require(all(re.fullmatch(r"[0-9a-f]{40}", value) and value != "0" * 40
                    for value in (base, merge)))
        require(git("rev-parse", "HEAD").decode("ascii").strip() == merge)
        directory = Path(__file__).resolve().parent
        for name in FILES:
            require((directory / name).read_bytes() == git("show", base + ":scripts/quality/" + name))
        selector = runpy.run_path(str(directory / "select-draft-tests.py"))
        reference = runpy.run_path(str(directory / "draft-ci-reference.py"))
        bounds = selector["event_range"]("pull_request", event)
        if bounds is None:
            return fallback("ineligible-event")
        _, head, event_base = bounds
        require(base == event_base)
        trusted = selector["TRUSTED_PATHS"]
        if git("ls-tree", "-z", base, "--", *trusted) != git("ls-tree", "-z", merge, "--", *trusted):
            return fallback("quality-infrastructure-changed")
        run_text = os.environ["GITHUB_RUN_ID"]
        require(re.fullmatch(r"[1-9][0-9]{0,17}", run_text))
        current_id = int(run_text)
        number = event["number"]
        current = reference["run_identity"](public_read(f"{PREFIX}/actions/runs/{current_id}"), number)
        require(current[0] == current_id and current[3:5] == (head, base)
                and current[5:] == ("in_progress", None))
        inventory = public_read(f"{PREFIX}/actions/workflows/{WORKFLOW_ID}/runs?per_page=100&page=1")
        reference_id = select_reference(inventory, current, reference["run_identity"])
        if reference_id is None:
            return fallback("missing-reference")
        verifier = None
        if SELECTIVE_DRAFT_ENABLED is True:
            newest = reference["observe"](reference_id, number, public_read, allow_selective=True)
            if newest["observation"] == "selective-linux-run":
                reference_id = newest["selectionPlan"]["referenceRunId"]
            elif newest["observation"] != "full-linux-run":
                return fallback("unqualified-latest-reference")
            verifier = selector["verify_selective_history"]
        return selector["compose_shadow_plan"](
            "pull_request", event, merge, reference_id, current_id,
            lambda ref, run, pr: reference["observe_history"](ref, run, pr, public_read,
                                                            verify_selective=verifier))
    except (KeyError, TypeError, AttributeError, IndexError, OSError, ValueError,
            OverflowError, subprocess.SubprocessError, SyntaxError):
        return fallback("public-shadow-context-unavailable")


def ci_groups(plan, enabled, inventory, base, merge, run_id):
    """Return canonical Linux groups only for an explicitly enabled, qualified plan."""
    if enabled is not True:
        return []
    try:
        require(isinstance(plan, dict)
                and plan["mode"] == "shadow"
                and plan["profile"] == "groups"
                and plan["reason"] == "reviewed-path-union"
                and plan["selectionAuthorized"] is False
                and re.fullmatch(r"[a-f0-9]{64}", plan["environmentIdentity"]) is not None
                and all(re.fullmatch(r"[0-9a-f]{40}", value) and value != "0" * 40
                        for value in (base, merge, plan["referenceMerge"],
                                      plan["referenceTree"], plan["currentTree"],
                                      plan["fullReferenceMerge"], plan["fullReferenceTree"]))
                and plan["base"] == base and plan["currentMerge"] == merge
                and type(run_id) is int and run_id > 0
                and type(plan["currentRunId"]) is int and plan["currentRunId"] == run_id
                and type(plan["referenceRunId"]) is int
                and 0 < plan["referenceRunId"] != run_id
                and type(plan["effectiveReferenceRunId"]) is int
                and 0 < plan["effectiveReferenceRunId"] != run_id)
        groups = plan["groups"]
        require(isinstance(groups, list) and 0 < len(groups) < len(inventory)
                and all(isinstance(group, str) and group in inventory for group in groups)
                and groups == [group for group in inventory if group in groups]
                and plan["omittedGroups"] == [group for group in inventory if group not in groups]
                and plan["platformCandidates"]["linux"] == groups
                and isinstance(plan["changedPaths"], list) and bool(plan["changedPaths"]))
        return groups
    except (KeyError, TypeError, AttributeError, ValueError):
        return []


def emit_ci_groups():
    # The shell captures stdout only after successful process completion.
    # No observer output is treated as shell code or arbitrary CI output.
    plan = observe()
    print("HAMI_SHADOW_PLAN=" + json.dumps(plan, sort_keys=True), file=sys.stderr)
    if SELECTIVE_DRAFT_ENABLED is not True:
        print("HAMI_SELECTION_DISABLED=owner-activation-required", file=sys.stderr)
        return
    if plan.get("profile") != "groups":
        return
    try:
        selector = runpy.run_path(str(Path(__file__).resolve().with_name("select-draft-tests.py")))
        groups = ci_groups(plan, SELECTIVE_DRAFT_ENABLED, selector["PROBE_GROUPS"],
                           os.environ["BASE_SHA"], os.environ["GITHUB_SHA"], int(os.environ["GITHUB_RUN_ID"]))
        if groups:
            print(plan["environmentIdentity"] + ":" + ",".join(groups))
    except (KeyError, TypeError, AttributeError, OSError, ValueError, SyntaxError):
        return


def self_test():
    current = (12, 12, 79, "head-new", "base", "in_progress", None)
    def run(number, pr=79, head="head-old", base="base", status="completed", conclusion="success"):
        return {"id": number, "run_number": number, "event": "pull_request",
                "pull_requests": [{"number": pr}],
                "identity": (number, number, pr, head, base, status, conclusion)}
    def identity(value, pr):
        require(value["identity"][2] == pr)
        return value["identity"]
    def inventory(*values):
        return {"total_count": len(values), "workflow_runs": list(values)}
    require(select_reference(inventory(run(8), run(10), run(11, pr=80)), current, identity) == 10)
    require(select_reference(inventory(run(11, base="old"), run(10, head="head-new")), current, identity) is None)
    require(select_reference(inventory(run(10), run(11, conclusion="failure")), current, identity) == 10)
    try:
        select_reference(inventory(run(10), run(10)), current, identity)
    except ValueError:
        pass
    else:
        raise ValueError("Duplicate run accepted")
    require(api_url(f"{PREFIX}/actions/runs/12") == f"https://api.github.com/{PREFIX}/actions/runs/12")
    comparison = f"{PREFIX}/compare/{'a' * 40}...{'b' * 40}"
    require(api_url(comparison) == f"https://api.github.com/{comparison}")
    for route in ("actions/runs/12/attempts/1/jobs?per_page=100",
                  "actions/jobs/12/logs", "actions/workflows/421628858/runs?per_page=100&page=1",
                  "git/commits/" + "a" * 40, "git/trees/" + "b" * 40):
        require(api_url(f"{PREFIX}/{route}") == f"https://api.github.com/{PREFIX}/{route}")
    for endpoint in ("https://example.com", PREFIX + "/../other", PREFIX + "/x#y",
                     PREFIX + "/compare/../other", PREFIX + "/actions/runs/12?extra=1"):
        try:
            api_url(endpoint)
        except ValueError:
            continue
        raise ValueError("Unsafe endpoint accepted")
    require(fallback("test")["selectionAuthorized"] is False)
    groups = ("profile-contract", "budget-rules", "ownership")
    base, merge, reference, tree = ("a" * 40, "b" * 40, "c" * 40, "d" * 40)
    plan = {"mode": "shadow", "profile": "groups", "reason": "reviewed-path-union",
            "selectionAuthorized": False, "base": base, "currentMerge": merge,
            "referenceMerge": reference, "referenceTree": tree, "currentTree": tree,
            "referenceRunId": 10, "effectiveReferenceRunId": 10, "currentRunId": 12,
            "fullReferenceMerge": reference, "fullReferenceTree": tree, "groups": ["budget-rules"],
            "environmentIdentity": "a" * 64,
            "omittedGroups": ["profile-contract", "ownership"],
            "platformCandidates": {"linux": ["budget-rules"], "windows": []},
            "changedPaths": ["reviewed.cs"]}
    require(ci_groups(plan, False, groups, base, merge, 12) == [])
    require(ci_groups(plan, True, groups, base, merge, 12) == ["budget-rules"])
    require(ci_groups(plan, "true", groups, base, merge, 12) == [])
    require(ci_groups(fallback("missing-reference"), True, groups, base, merge, 12) == [])
    for change in ({"profile": "full"}, {"selectionAuthorized": True},
                   {"currentMerge": reference}, {"base": reference}, {"currentRunId": 11},
                   {"referenceRunId": 12}, {"referenceRunId": True},
                   {"effectiveReferenceRunId": 12}, {"effectiveReferenceRunId": True},
                   {"environmentIdentity": None}, {"environmentIdentity": "invalid"},
                   {"groups": []}, {"groups": list(groups)}, {"groups": ["unknown"]},
                   {"groups": ["budget-rules", "budget-rules"]}, {"omittedGroups": []},
                   {"platformCandidates": {"linux": ["ownership"]}}, {"changedPaths": []}):
        require(ci_groups(dict(plan, **change), True, groups, base, merge, 12) == [])
    print("PASS: qualified canonical CI groups, explicit activation and full fallback.")
    print("DRAFT_PUBLIC_SHADOW_SELF_TEST_PASS")


if __name__ == "__main__":
    if sys.argv[1:] == ["--self-test"]:
        self_test()
    elif sys.argv[1:] == ["--ci-groups"]:
        emit_ci_groups()
    elif not sys.argv[1:]:
        print("HAMI_SHADOW_PLAN=" + json.dumps(observe(), sort_keys=True))
    else:
        sys.exit(2)
