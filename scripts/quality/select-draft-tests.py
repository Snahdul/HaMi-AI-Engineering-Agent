"""Conservative incremental Draft Linux test selection; never a merge gate."""
import json
import os
import re
import subprocess
import sys
from pathlib import Path

FULL = "full"
ORDER = "order-recovery"
DEV = "src/HaMi.Agentic.Cli/Features/Development/"
# Exact reviewed paths only. Shared stores, contracts for other slices,
# project files, dependencies, CI, unknown/new files => full suite.
ORDER_PATHS = frozenset({
    DEV + "DevelopmentOrderOperationLedger.cs",
    DEV + "DevelopmentOrderOperationLedgerTests.cs",
    DEV + "DevelopmentOrderCandidateCheckpoint.cs",
    DEV + "DevelopmentOrderBudgetPolicy.cs",
    "policies/development/pair-budget.fixture.policy.json",
    "tests/HaMi.Agentic.JobState.Probe/PersistenceBridgeProbe.cs",
    "docs/decisions/0006-persistent-development-order-journal.md",
    "docs/developer-order-contract.md",
})


def select_paths(changed):
    return ORDER if changed and set(changed) <= ORDER_PATHS else FULL


def sha(value):
    return isinstance(value, str) and re.fullmatch(r"[0-9a-f]{40}", value) and value != "0" * 40


def event_range(event_name, event):
    if event_name != "pull_request" or event.get("action") != "synchronize":
        return None
    pr = event["pull_request"]
    if pr["draft"] is not True:
        return None
    if any(label["name"] == "ci:full" for label in pr["labels"]):
        return None
    before, after, base = event.get("before"), event.get("after"), pr["base"]["sha"]
    if not all(sha(value) for value in (before, after, base, pr["head"]["sha"])):
        return None
    if before == after or after != pr["head"]["sha"]:
        return None
    return before, after, base


def git(*args):
    return subprocess.check_output(["git", *args], stderr=subprocess.DEVNULL, timeout=15)


def classify(event_name, event):
    try:
        bounds = event_range(event_name, event)
        if bounds is None:
            return FULL
        before, after, base = bounds
        # The default PR checkout is GitHub's merge commit, not the head.
        # Validate the exact parents; never infer a previous head from HEAD~1.
        if git("rev-list", "--parents", "-n", "1", "HEAD").decode().split()[1:] != [base, after]:
            return FULL
        git("merge-base", "--is-ancestor", before, after)
        if git("merge-base", before, base) != git("merge-base", after, base):
            return FULL
        # Compare both endpoints of the pushed range. Disable rename detection
        # so deletion of an unrelated path cannot disappear into a rename.
        raw = git("diff", "--no-ext-diff", "--no-renames", "--name-only", "-z", before, after, "--")
        if not raw or not raw.endswith(b"\0"):
            return FULL
        return select_paths(raw[:-1].decode("utf-8", errors="strict").split("\0"))
    except (KeyError, TypeError, AttributeError, OSError, ValueError, subprocess.SubprocessError):
        return FULL


def self_test():
    def require(condition):
        if not condition:
            raise AssertionError("Draft test selection regression")

    one = DEV + "DevelopmentOrderOperationLedger.cs"
    two = DEV + "DevelopmentOrderCandidateCheckpoint.cs"
    require(select_paths([one]) == ORDER)
    require(select_paths([one, two]) == ORDER)
    require(select_paths([]) == FULL)
    for other in (
        "Directory.Build.props", "Directory.Packages.props", "global.json",
        ".github/workflows/dotnet.yml", "scripts/quality/select-draft-tests.py",
        DEV + "DevelopmentJobStateStore.cs", DEV + "DevelopmentOrderApproval.cs",
        DEV + "NewFile.cs", "unknown.cs", one + "\n",
    ):
        require(select_paths([one, other]) == FULL)
    import copy
    before, after, base = "a" * 40, "b" * 40, "c" * 40
    good = {"action": "synchronize", "before": before, "after": after,
            "pull_request": {"draft": True, "labels": [],
                             "head": {"sha": after}, "base": {"sha": base}}}
    require(event_range("pull_request", good) == (before, after, base))
    require(event_range("workflow_dispatch", good) is None)
    for action in ("opened", "reopened", "ready_for_review", "converted_to_draft"):
        require(event_range("pull_request", dict(good, action=action)) is None)
    for change in ({"before": None}, {"after": base}, {"before": after},
                   {"before": "0" * 40}, {"before": "--help"}):
        require(event_range("pull_request", dict(good, **change)) is None)
    review = copy.deepcopy(good)
    review["pull_request"]["draft"] = False
    require(event_range("pull_request", review) is None)
    full = copy.deepcopy(good)
    full["pull_request"]["labels"] = [{"name": "ci:full"}]
    require(event_range("pull_request", full) is None)
    require(classify("pull_request", {}) == FULL)
    require(classify("pull_request", {"action": "synchronize"}) == FULL)
    print("PASS: conservative draft test selection (paths, event, full fallback).")



# Shadow planning only. No output from this function is a CI skip permission.
# The matrix is deliberately small: shared/production/security paths, additions,
# deletions, renames and unreviewed changes are full until reviewed explicitly.
PROBE_GROUPS = (
    "profile-abandonment", "ownership", "model-dispatch", "guest-capture",
    "journal-core", "journal-model", "journal-formatter", "journal-final",
    "journal-admission", "journal-efficiency",
)


def shadow_plan(changes, matrix):
    def result(reason, groups=PROBE_GROUPS, profile=FULL):
        return {"mode": "shadow", "profile": profile, "reason": reason,
                "groups": list(groups),
                "omittedGroups": [g for g in PROBE_GROUPS if g not in groups],
                "mandatory": ["existing-ci-gates", "build", "analyzers",
                              "changed-file-formatter", "development-self-test"]}

    if (not isinstance(matrix, dict)
            or set(matrix) != {"schemaVersion", "groups", "paths"}
            or type(matrix["schemaVersion"]) is not int
            or matrix["schemaVersion"] != 1
            or matrix["groups"] != list(PROBE_GROUPS)
            or not isinstance(matrix["paths"], dict)):
        return result("invalid-matrix")
    for path, entry in matrix["paths"].items():
        if (not isinstance(path, str) or not path or "\\" in path
                or any(part in ("", ".", "..") for part in path.split("/"))
                or any(ord(char) < 32 or ord(char) == 127 for char in path)
                or not isinstance(entry, dict)
                or set(entry) != {"groups", "reason"}
                or not isinstance(entry["groups"], list)
                or not entry["groups"]
                or any(not isinstance(g, str) or g not in PROBE_GROUPS
                       for g in entry["groups"])
                or len(set(entry["groups"])) != len(entry["groups"])
                or not isinstance(entry["reason"], str) or not entry["reason"]):
            return result("invalid-matrix")
    if not isinstance(changes, list) or not changes:
        return result("missing-or-empty-diff")
    selected = set()
    seen = set()
    for change in changes:
        if (not isinstance(change, (tuple, list)) or len(change) != 2
                or change[0] != "M" or not isinstance(change[1], str)):
            return result("unsupported-change")
        path = change[1]
        if path in seen:
            return result("duplicate-path")
        seen.add(path)
        if path not in matrix["paths"]:
            return result("unreviewed-path")
        selected.update(matrix["paths"][path]["groups"])
    if not selected or selected == set(PROBE_GROUPS):
        return result("all-groups-required")
    return result("reviewed-path-union",
                  tuple(g for g in PROBE_GROUPS if g in selected), "groups")


def shadow_self_test():
    import copy
    matrix = json.loads(Path(__file__).with_name(
        "draft-test-impact.v1.json").read_text(encoding="utf-8"))
    path = DEV + "DevelopmentOrderOperationLedgerTests.cs"

    def require(condition):
        if not condition:
            raise AssertionError("Shadow test planning regression")

    def require_full(changes, candidate=matrix):
        plan = shadow_plan(changes, candidate)
        require(plan["profile"] == FULL and plan["groups"] == list(PROBE_GROUPS)
                and plan["omittedGroups"] == [] and plan["mode"] == "shadow")

    plan = shadow_plan([("M", path)], matrix)
    require(plan["profile"] == "groups")
    require(plan["groups"] == [g for g in PROBE_GROUPS if g.startswith("journal-")])
    require(len(plan["omittedGroups"]) == 4 and "existing-ci-gates" in plan["mandatory"])
    # Synthetic second mapping tests deterministic dependency union, not an
    # additional production allowlist entry.
    fixture = copy.deepcopy(matrix)
    fixture["paths"]["fixture.cs"] = {"groups": ["ownership"], "reason": "fixture"}
    union = shadow_plan([("M", "fixture.cs"), ("M", path)], fixture)
    require(union["groups"] == ["ownership"] + plan["groups"])
    require(union == shadow_plan([("M", path), ("M", "fixture.cs")], fixture))
    require_full([])
    require_full(None)
    require_full([("M", path), ("M", path)])
    for status in ("A", "D", "R100", "C100", "T", "U", "?"):
        require_full([(status, path)])
    for other in ("global.json", "Directory.Build.props", "Directory.Packages.props",
                  ".github/workflows/dotnet.yml", "scripts/quality/select-draft-tests.py",
                  "scripts/quality/draft-test-impact.v1.json",
                  DEV + "DevelopmentOrderOperationLedger.cs",
                  DEV + "DevelopmentOrderBudgetPolicy.cs",
                  DEV + "DevelopmentAiGenerator.cs",
                  "tests/HaMi.Agentic.JobState.Probe/Program.cs",
                  "unknown.cs", path + "\n"):
        require_full([("M", path), ("M", other)])
    for key, value in (("schemaVersion", 2), ("schemaVersion", True),
                       ("groups", []), ("paths", [])):
        broken = copy.deepcopy(matrix)
        broken[key] = value
        require_full([("M", path)], broken)
    for value in ([], ["unknown"], ["journal-core", "journal-core"], [None]):
        broken = copy.deepcopy(matrix)
        broken["paths"][path]["groups"] = value
        require_full([("M", path)], broken)
    print("PASS: shadow matrix, dependency union, mandatory gates and full fallback.")


def main():
    if sys.argv[1:] == ["--shadow-self-test"]:
        shadow_self_test()
        return
    if sys.argv[1:] == ["--self-test"]:
        self_test()
        return
    try:
        event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
        profile = classify(os.environ["GITHUB_EVENT_NAME"], event)
    except (KeyError, OSError, ValueError):
        profile = FULL
    print("Draft test profile: " + profile)
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        output.write("profile=" + profile + "\n")


if __name__ == "__main__":
    main()
