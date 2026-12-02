"""Conservative incremental Draft Linux test selection; never a merge gate."""
from concurrent.futures import ThreadPoolExecutor
import json
import os
import re
import subprocess
import sys
from threading import Lock
from time import monotonic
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
    "profile-contract", "budget-rules", "application-status", "profile-abandonment",
    "selection-journal", "selection-pair", "status-authority", "status-journal",
    "status-verifier", "status-execution", "status-correction", "ownership",
    "model-dispatch", "guest-capture",
    "journal-core", "journal-model", "journal-formatter", "journal-final",
    "journal-admission", "journal-efficiency",
)


def shadow_plan(changes, matrix):
    dimensions = {}
    affected_paths = set()

    def result(reason, groups=PROBE_GROUPS, profile=FULL):
        # Platform candidates describe the reviewed scope, not skip permission.
        # Unknown or malformed metadata cannot narrow either platform.
        platforms = {
            "linux": list(groups),
            "windows": [g for g in groups
                        if profile == FULL or dimensions.get(g, {}).get("platform") != "independent"]
        }
        return {"mode": "shadow", "profile": profile, "reason": reason,
                "groupDimensions": dimensions,
                "affectedPaths": sorted(affected_paths),
                "platformCandidates": platforms,
                "groups": list(groups),
                "omittedGroups": [g for g in PROBE_GROUPS if g not in groups],
                "mandatory": ["existing-ci-gates", "build", "analyzers",
                              "changed-file-formatter", "development-self-test"]}

    if (not isinstance(matrix, dict)
            or set(matrix) != {"schemaVersion", "groups", "groupDimensions", "paths"}
            or type(matrix["schemaVersion"]) is not int
            or matrix["schemaVersion"] != 2
            or matrix["groups"] != list(PROBE_GROUPS)
            or not isinstance(matrix["groupDimensions"], dict)
            or set(matrix["groupDimensions"]) != set(PROBE_GROUPS)
            or not isinstance(matrix["paths"], dict)):
        return result("invalid-matrix")

    def labels(values, allowed=None):
        return (isinstance(values, list) and bool(values)
                and all(isinstance(v, str) and bool(re.fullmatch(r"[a-z][a-z0-9-]*", v))
                        and (allowed is None or v in allowed) for v in values)
                and len(set(values)) == len(values))

    for entry in matrix["groupDimensions"].values():
        if (not isinstance(entry, dict)
                or set(entry) != {"responsibilities", "testKinds", "platform", "concerns"}
                or not labels(entry["responsibilities"], {"developer", "execution-platform", "application"})
                or not labels(entry["testKinds"], {"unit", "component", "integration", "platform",
                                                  "end-to-end", "acceptance"})
                or entry["platform"] not in ("independent", "linux-windows")
                or not labels(entry["concerns"])
                or (entry["platform"] == "independent"
                    and any(kind in ("integration", "platform", "end-to-end", "acceptance")
                            for kind in entry["testKinds"]))):
            return result("invalid-matrix")

    for path, entry in matrix["paths"].items():
        if (not isinstance(path, str) or not path or "\\" in path
                or any(part in ("", ".", "..") for part in path.split("/"))
                or any(ord(char) < 32 or ord(char) == 127 for char in path)
                or not isinstance(entry, dict)
                or set(entry) != {"groups", "reason", "dependentPaths"}
                or not isinstance(entry["groups"], list)
                or any(not isinstance(g, str) or g not in PROBE_GROUPS
                       for g in entry["groups"])
                or len(set(entry["groups"])) != len(entry["groups"])
                or not isinstance(entry["reason"], str) or not entry["reason"]
                or not isinstance(entry["dependentPaths"], list)
                or any(not isinstance(p, str) or p not in matrix["paths"]
                       for p in entry["dependentPaths"])
                or len(set(entry["dependentPaths"])) != len(entry["dependentPaths"])):
            return result("invalid-matrix")

    # Reverse dependency closure over exact reviewed inputs. An unknown
    # dependency, cycle or entry without any reachable tests cannot narrow CI.
    resolved = {}
    active = set()

    def resolve(path):
        if path in active:
            raise ValueError("cyclic impact graph")
        if path not in resolved:
            active.add(path)
            entry = matrix["paths"][path]
            groups = set(entry["groups"])
            inputs = {path}
            for dependent in entry["dependentPaths"]:
                inherited, visited = resolve(dependent)
                groups.update(inherited)
                inputs.update(visited)
            active.remove(path)
            if not groups:
                raise ValueError("impact path without test coverage")
            resolved[path] = groups, inputs
        return resolved[path]

    try:
        for path in matrix["paths"]:
            resolve(path)
    except (ValueError, RecursionError):
        return result("invalid-impact-graph")
    dimensions = matrix["groupDimensions"]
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
        groups, inputs = resolved[path]
        selected.update(groups)
        affected_paths.update(inputs)
    if not selected or selected == set(PROBE_GROUPS):
        return result("all-groups-required")
    return result("reviewed-path-union",
                  tuple(g for g in PROBE_GROUPS if g in selected), "groups")


def shadow_self_test():
    import copy
    matrix = json.loads(Path(__file__).with_name(
        "draft-test-impact.v2.json").read_text(encoding="utf-8"))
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
    require(len(plan["omittedGroups"]) == len(PROBE_GROUPS) - len(plan["groups"])
            and "existing-ci-gates" in plan["mandatory"])
    budget_path = "tests/HaMi.Agentic.JobState.Probe/AutonomousCorrectionBudgetProbe.cs"
    admission_path = "tests/HaMi.Agentic.JobState.Probe/AutonomousCorrectionAdmissionProbe.cs"
    budget = shadow_plan([("M", budget_path), ("M", admission_path)], matrix)
    require(budget["groups"] == ["budget-rules"] and budget["profile"] == "groups")
    require(budget["platformCandidates"] == {"linux": ["budget-rules"], "windows": []})
    require(budget["groupDimensions"]["budget-rules"]["responsibilities"] == ["execution-platform"])
    require(shadow_plan([("M", path), ("M", budget_path)], matrix)["groups"]
            == ["budget-rules"] + plan["groups"])
    require_full([("A", budget_path)])
    require_full([("M", budget_path), ("M", DEV + "DevelopmentOrderBudgetPolicy.cs")])
    for key, value in (("responsibilities", ["unknown"]), ("testKinds", ["integration"]),
                       ("platform", "unknown"), ("concerns", [])):
        broken = copy.deepcopy(matrix)
        broken["groupDimensions"]["budget-rules"][key] = value
        require_full([("M", budget_path)], broken)
        require(shadow_plan([("M", budget_path)], broken)["platformCandidates"]
                == {"linux": list(PROBE_GROUPS), "windows": list(PROBE_GROUPS)})
    for group in ("selection-journal", "selection-pair", "status-authority", "status-journal",
                  "status-verifier", "status-execution", "status-correction"):
        require(matrix["groupDimensions"][group]["platform"] == "linux-windows")
    missing = copy.deepcopy(matrix)
    del missing["groupDimensions"]["budget-rules"]
    require_full([("M", budget_path)], missing)
    # Synthetic second mapping tests deterministic dependency union, not an
    # additional production allowlist entry.
    fixture = copy.deepcopy(matrix)
    fixture["paths"]["fixture.cs"] = {"groups": ["ownership"], "reason": "fixture", "dependentPaths": []}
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
                  "scripts/quality/draft-test-impact.v2.json",
                  DEV + "DevelopmentOrderOperationLedger.cs",
                  DEV + "DevelopmentOrderBudgetPolicy.cs",
                  DEV + "DevelopmentAiGenerator.cs",
                  "tests/HaMi.Agentic.JobState.Probe/Program.cs",
                  "unknown.cs", path + "\n"):
        require_full([("M", path), ("M", other)])
    for key, value in (("schemaVersion", 1), ("schemaVersion", True),
                       ("groups", []), ("paths", [])):
        broken = copy.deepcopy(matrix)
        broken[key] = value
        require_full([("M", path)], broken)
    for value in ([], ["unknown"], ["journal-core", "journal-core"], [None]):
        broken = copy.deepcopy(matrix)
        broken["paths"][path]["groups"] = value
        require_full([("M", path)], broken)
    specialist = DEV + "OrderStatusSpecialists.cs"
    status_groups = ["status-authority", "status-journal", "status-verifier",
                     "status-execution", "status-correction"]
    for prompt in ("OrderStatusProjection", "OrderStatusFormatter"):
        prompt_path = "prompts/development/" + prompt + ".prompty"
        candidate = shadow_plan([("M", prompt_path)], matrix)
        require(candidate["groups"] == status_groups)
        require(candidate["affectedPaths"] == sorted([prompt_path, specialist]))
        require(candidate["platformCandidates"] == {"linux": status_groups,
                                                    "windows": status_groups})
        require(candidate["groups"] == shadow_plan([("M", specialist)], matrix)["groups"])
        for bad in ([prompt_path], ["missing.cs"], [specialist, specialist], [None]):
            broken = copy.deepcopy(matrix)
            broken["paths"][prompt_path]["dependentPaths"] = bad
            require_full([("M", prompt_path)], broken)
        broken = copy.deepcopy(matrix)
        broken["paths"][specialist]["dependentPaths"] = [prompt_path]
        require_full([("M", prompt_path)], broken)
    selection_prompt = "prompts/development/OrderAgentSelection.prompty"
    require(shadow_plan([("M", selection_prompt)], matrix)["groups"]
            == ["selection-journal", "selection-pair"] + status_groups)
    require_full([("M", specialist), ("M", DEV + "DevelopmentJobStateStore.cs")])
    require_full([("M", specialist), ("M", DEV + "OrderAgentSelection.cs")])
    projection = DEV + "OrderExecutionStatus.cs"
    formatter = DEV + "OrderExecutionStatusFormatter.cs"
    application = shadow_plan([("M", projection)], matrix)
    require(application["groups"] == ["application-status"])
    require(application["affectedPaths"] == sorted([projection, formatter]))
    require(application["platformCandidates"] == {"linux": ["application-status"], "windows": []})
    require(application["groupDimensions"]["application-status"]["responsibilities"] == ["application"])
    require(shadow_plan([("M", formatter)], matrix)["groups"] == ["application-status"])
    status_fixture = "samples/DevelopmentOrder/execution-status-order.fixture.json"
    require(shadow_plan([("M", status_fixture)], matrix)["groups"] == status_groups)
    require(shadow_plan([("M", projection), ("M", status_fixture)], matrix)["groups"]
            == ["application-status"] + status_groups)
    pair_fixture = "tests/HaMi.Agentic.JobState.Probe/SelectionPairProbe.cs"
    require(shadow_plan([("M", pair_fixture)], matrix)["groups"] == ["selection-pair"])
    # Independent verifier oracle and shared authority/storage are not narrowed.
    require_full([("M", projection), ("M", "samples/DevelopmentOrder/ExecutionStatus/StatusProjectionChecks.cs.txt")])
    require_full([("M", projection), ("M", "samples/DevelopmentOrder/ExecutionStatus/StatusFormatterChecks.cs.txt")])
    require_full([("M", status_fixture), ("M", DEV + "OrderStatusAuthority.cs")])
    require(probe_group_output("budget-rules", "PROBE_START: budget-rules\n"
                               "PROBE_GROUP_START: budget-rules\n"
                               "PROBE_GROUP_PASS: budget-rules; elapsedMs=39\n"
                               "PROBE_PASS: budget-rules; elapsedMs=41\n"))
    require(not probe_group_output("budget-rules", "PROBE_PASS: budget-rules; elapsedMs=41\n"))
    require(not probe_group_output("budget-rules", "PROBE_GROUP_START: ownership\n"
                                   "PROBE_GROUP_PASS: budget-rules; elapsedMs=39\n"
                                   "PROBE_PASS: budget-rules; elapsedMs=41\n"))
    require(valid_probe_groups(["profile-contract", "budget-rules"]))
    for invalid in ([], ["unknown"], ["budget-rules", "budget-rules"]):
        require(not valid_probe_groups(invalid))
    print("PASS: shadow matrix, transitive dependency union, platform candidates, mandatory gates and full fallback.")
    print("PASS: explicit probe execution contract (inventory, group identity, fail closed).")



# Internal shadow-only boundary. A future trusted CI adapter must authenticate
# the reference and establish complete terminal run history; the data below
# is not an authorization token and is never read from a candidate artifact.
TRUSTED_PATHS = (".github", "scripts", ".editorconfig",
                 ".gitattributes", "Directory.Build.props",
                 "Directory.Packages.props", "global.json")
REFERENCE_KEYS = {"base", "head", "merge", "tree", "profile",
                  "conclusion", "historyComplete", "historyInterrupted"}


def merge_delta_plan(base, previous, current_merge, current_tree, inspect):
    def fallback(reason):
        plan = shadow_plan(None, {})
        plan["reason"] = reason
        return plan

    # Compare actual trees, not a workflow path string supplied by the PR.
    # Both endpoints must use the exact quality infrastructure from base.
    trusted = inspect("ls-tree", "-z", base, "--", *TRUSTED_PATHS)
    if (not trusted or trusted != inspect("ls-tree", "-z", previous["merge"], "--", *TRUSTED_PATHS)
            or trusted != inspect("ls-tree", "-z", current_merge, "--", *TRUSTED_PATHS)):
        return fallback("quality-infrastructure-changed")
    matrix = json.loads(inspect("show", base + ":scripts/quality/draft-test-impact.v2.json"))
    raw = inspect("diff", "--raw", "--no-abbrev", "--no-renames", "--no-ext-diff",
                  "--no-textconv", "-z", previous["merge"], current_merge, "--")
    if not raw or not raw.endswith(b"\0"):
        return fallback("missing-or-empty-diff")
    entries = raw[:-1].split(b"\0")
    if len(entries) % 2:
        return fallback("malformed-diff")
    changes = []
    for offset in range(0, len(entries), 2):
        meta = entries[offset].decode("ascii").split()
        # Mode changes, symlinks, submodules, rename/delete/add and
        # malformed or truncated records cannot qualify for selection.
        if (len(meta) != 5 or meta[0] != ":100644" or meta[1] != "100644"
                or not sha(meta[2]) or not sha(meta[3]) or meta[2] == meta[3]
                or meta[4] != "M"):
            return fallback("unsupported-change")
        changes.append(("M", entries[offset + 1].decode("utf-8", errors="strict")))
    plan = shadow_plan(changes, matrix)
    plan.update({"referenceMerge": previous["merge"], "referenceTree": previous["tree"],
                 "currentMerge": current_merge, "currentTree": current_tree,
                 "base": base, "changedPaths": sorted(path for _, path in changes)})
    return plan


def cumulative_shadow_plan(event_name, event, current_merge, reference, read_git=git, effective=None):
    def fallback(reason):
        plan = shadow_plan(None, {})
        plan["reason"] = reason
        return plan

    def inspect(*args):
        return read_git("--no-replace-objects", *args)

    def parents(commit):
        return inspect("rev-list", "--parents", "-n", "1", commit).decode("ascii").split()

    def tree(commit):
        return inspect("rev-parse", commit + "^{tree}").decode("ascii").strip()

    try:
        bounds = event_range(event_name, event)
        if bounds is None:
            return fallback("ineligible-event")
        before, after, base = bounds
        if not sha(current_merge) or not isinstance(reference, dict):
            return fallback("missing-reference")
        if (set(reference) != REFERENCE_KEYS
                or reference["profile"] != FULL
                or reference["conclusion"] != "success"
                or reference["historyComplete"] is not True
                or reference["historyInterrupted"] is not False
                or not all(sha(reference[key]) for key in ("base", "head", "merge", "tree"))):
            return fallback("unqualified-reference")
        if reference["base"] != base or reference["head"] == after:
            return fallback("reference-base-or-head-mismatch")
        if (inspect("rev-parse", "HEAD").decode("ascii").strip() != current_merge
                or parents(current_merge) != [current_merge, base, after]
                or parents(reference["merge"]) != [reference["merge"], base, reference["head"]]
                or tree(reference["merge"]) != reference["tree"]):
            return fallback("merge-identity-mismatch")
        current_tree = tree(current_merge)
        if not sha(current_tree):
            return fallback("merge-identity-mismatch")
        inspect("merge-base", "--is-ancestor", reference["head"], before)
        inspect("merge-base", "--is-ancestor", before, after)
        if inspect("merge-base", reference["head"], base) != inspect("merge-base", after, base):
            return fallback("merge-base-changed")

        previous = reference if effective is None else effective
        if effective is not None:
            if (not all(sha(previous[key]) for key in ("head", "merge", "tree"))
                    or previous["base"] != base or previous["head"] == after
                    or parents(previous["merge"]) != [previous["merge"], base, previous["head"]]
                    or tree(previous["merge"]) != previous["tree"]):
                return fallback("effective-reference-identity-mismatch")
            inspect("merge-base", "--is-ancestor", reference["head"], previous["head"])
            inspect("merge-base", "--is-ancestor", previous["head"], before)
        plan = merge_delta_plan(base, previous, current_merge, current_tree, inspect)
        plan.update(fullReferenceMerge=reference["merge"], fullReferenceTree=reference["tree"])
        return plan
    except (KeyError, TypeError, AttributeError, OSError, ValueError, subprocess.SubprocessError):
        return fallback("reference-or-git-unavailable")



# Diagnostic composition only. Never accept a reference from a candidate
# artifact, environment JSON, or command-line proof. The observer is injected
# only for offline tests; the live entry point uses the reviewed base adapter.
SHADOW_REPOSITORY = "Snahdul/HaMi-AI-Engineering-Agent"
SHADOW_REPOSITORY_ID = 1461651272


def shadow_full(reason):
    plan = shadow_plan(None, {})
    plan.update(reason=reason, selectionAuthorized=False)
    return plan


def positive_number(value):
    return type(value) is int and value > 0


def compose_shadow_plan(event_name, event, current_merge, reference_id,
                        current_id, observer, read_git=git):
    try:
        bounds = event_range(event_name, event)
        if bounds is None:
            return shadow_full("ineligible-event")
        _, head, base = bounds
        pr = event["pull_request"]
        number = event["number"]
        if (not positive_number(number) or pr["number"] != number
                or event["repository"]["id"] != SHADOW_REPOSITORY_ID
                or event["repository"]["full_name"] != SHADOW_REPOSITORY
                or pr["base"]["repo"]["id"] != SHADOW_REPOSITORY_ID
                or pr["head"]["repo"]["id"] != SHADOW_REPOSITORY_ID
                or pr["base"]["ref"] != "main"
                or not positive_number(reference_id) or not positive_number(current_id)
                or reference_id == current_id or not sha(current_merge)):
            return shadow_full("event-identity-mismatch")

        proof = observer(reference_id, current_id, number)
        if (not isinstance(proof, dict)
                or proof.get("observation") != "qualified-history-window"
                or proof.get("mode") != "shadow"
                or proof.get("selectionAuthorized") is not False):
            return shadow_full("unqualified-history")
        if (proof["referenceRunId"] != reference_id or proof["currentRunId"] != current_id
                or proof["base"] != base or proof["currentHead"] != head):
            return shadow_full("history-event-mismatch")
        ids = proof["qualifiedRunIds"]
        if (not isinstance(ids, list) or not ids or ids[0] != reference_id
                or not all(positive_number(value) for value in ids)
                or current_id in ids or len(ids) != len(set(ids))):
            return shadow_full("invalid-history-inventory")
        reference = {key: proof[key] for key in REFERENCE_KEYS}
        effective = proof.get("effectiveReference")
        effective_id = reference_id
        if effective is not None:
            if (not isinstance(effective, dict)
                    or set(effective) != {"runId", "base", "head", "merge", "tree", "profile"}
                    or not positive_number(effective["runId"])
                    or effective["runId"] != ids[-1] or effective["runId"] == reference_id
                    or effective["profile"] not in (FULL, "groups")):
                return shadow_full("invalid-effective-reference")
            effective_id = effective["runId"]
        elif ids[-1] != reference_id:
            return shadow_full("missing-effective-reference")
        plan = cumulative_shadow_plan(event_name, event, current_merge, reference, read_git,
                                      effective=effective)
        plan.update(selectionAuthorized=False, referenceRunId=reference_id,
                    effectiveReferenceRunId=effective_id, currentRunId=current_id,
                    environmentIdentity=proof.get("environmentIdentity"))
        return plan
    except (KeyError, TypeError, AttributeError, OSError, ValueError, subprocess.SubprocessError):
        return shadow_full("shadow-composition-unavailable")


def verify_selective_history(anchor, previous, proof, read_git=git):
    """Recompute a completed selective run against the preceding covered tree."""
    try:
        if (anchor["profile"] != FULL or proof["profile"] != "groups"
                or previous["profile"] not in (FULL, "groups")
                or not all(positive_number(item["runId"]) for item in (anchor, previous, proof))
                or proof["runId"] in (anchor["runId"], previous["runId"])):
            return False
        base = anchor["base"]
        if previous["base"] != base or proof["base"] != base or not sha(base):
            return False

        def inspect(*args):
            return read_git("--no-replace-objects", *args)

        for item in (anchor, previous, proof):
            if (not all(sha(item[key]) for key in ("head", "merge", "tree"))
                    or inspect("rev-list", "--parents", "-n", "1", item["merge"]).decode("ascii").split()
                       != [item["merge"], base, item["head"]]
                    or inspect("rev-parse", item["merge"] + "^{tree}").decode("ascii").strip()
                       != item["tree"]):
                return False
        inspect("merge-base", "--is-ancestor", anchor["head"], previous["head"])
        inspect("merge-base", "--is-ancestor", previous["head"], proof["head"])
        if previous["head"] == proof["head"]:
            return False
        computed = merge_delta_plan(base, previous, proof["merge"], proof["tree"], inspect)
        recorded = proof["selectionPlan"]
        if (computed["profile"] != "groups" or recorded["profile"] != "groups"
                or recorded["mode"] != "shadow" or recorded["selectionAuthorized"] is not False
                or recorded["referenceRunId"] != anchor["runId"]
                or recorded["effectiveReferenceRunId"] != previous["runId"]
                or recorded["currentRunId"] != proof["runId"]
                or recorded["fullReferenceMerge"] != anchor["merge"]
                or recorded["fullReferenceTree"] != anchor["tree"]
                or proof["executedGroups"] != computed["groups"]):
            return False
        return all(recorded[key] == computed[key] for key in
                   ("reason", "base", "referenceMerge", "referenceTree", "currentMerge",
                    "currentTree", "changedPaths", "affectedPaths", "groups",
                    "omittedGroups", "platformCandidates"))
    except (KeyError, TypeError, AttributeError, OSError, ValueError, subprocess.SubprocessError):
        return False


def reviewed_adapter(base, read_git=git):
    # Precondition: execute this entry point from protected-base code on a
    # trusted runner, with trusted Python/Git/gh and repository metadata.
    # This additional byte comparison is not itself a trust root.
    if not sha(base):
        raise ValueError("Invalid base identity")
    directory = Path(__file__).resolve().parent
    for name in ("select-draft-tests.py", "draft-ci-reference.py"):
        local = (directory / name).read_bytes()
        committed = read_git("--no-replace-objects", "show",
                             base + ":scripts/quality/" + name)
        if local != committed:
            raise ValueError("Quality script differs from reviewed base")
        if name == "draft-ci-reference.py":
            # Use the exact checked bytes, not a possibly cached module.
            namespace = {"__name__": "hami_ci_reference",
                         "__file__": str(directory / name)}
            exec(compile(local, str(directory / name), "exec"), namespace)
    return lambda ref, current, number: namespace["observe_history"](
        ref, current, number, namespace["github_read"])


def observe_shadow_environment(reference_text):
    try:
        if (not re.fullmatch(r"[1-9][0-9]{0,17}", reference_text)
                or os.environ.get("GITHUB_REPOSITORY") != SHADOW_REPOSITORY
                or os.environ.get("GITHUB_REPOSITORY_ID") != str(SHADOW_REPOSITORY_ID)
                or os.environ.get("GITHUB_RUN_ATTEMPT") != "1"
                or not re.fullmatch(r"[1-9][0-9]{0,17}", os.environ.get("GITHUB_RUN_ID", ""))):
            return shadow_full("missing-ci-context")
        event_name = os.environ["GITHUB_EVENT_NAME"]
        event = json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
        bounds = event_range(event_name, event)
        if bounds is None:
            return shadow_full("ineligible-event")
        merge = os.environ["GITHUB_SHA"]
        if not sha(merge) or git("--no-replace-objects", "rev-parse", "HEAD").decode("ascii").strip() != merge:
            return shadow_full("current-checkout-mismatch")
        observer = reviewed_adapter(bounds[2])
        return compose_shadow_plan(event_name, event, merge, int(reference_text),
                                   int(os.environ["GITHUB_RUN_ID"]), observer)
    except (KeyError, TypeError, AttributeError, OSError, ValueError, subprocess.SubprocessError, SyntaxError):
        return shadow_full("trusted-context-unavailable")



def cumulative_self_test():
    import copy
    import tempfile
    matrix = Path(__file__).with_name("draft-test-impact.v2.json").read_bytes()
    path = DEV + "DevelopmentOrderOperationLedgerTests.cs"

    def require(condition):
        if not condition:
            raise AssertionError("Cumulative shadow regression")

    with tempfile.TemporaryDirectory(prefix="hami-shadow-") as directory:
        root = Path(directory)

        def run(*args):
            return subprocess.check_output(
                ["git", "-C", directory, *args], stderr=subprocess.DEVNULL, timeout=15)

        def write(relative, data):
            target = root / relative
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)

        def commit(message):
            run("add", "--all")
            run("commit", "-m", message)
            return run("rev-parse", "HEAD").decode("ascii").strip()

        def merge(base, head):
            run("checkout", "--detach", base)
            run("merge", "--no-ff", "--no-edit", head)
            return run("rev-parse", "HEAD").decode("ascii").strip()

        run("init", "-b", "main")
        run("config", "user.name", "HaMi shadow fixture")
        run("config", "user.email", "shadow@example.invalid")
        run("config", "commit.gpgsign", "false")
        run("config", "core.autocrlf", "false")
        run("config", "core.hooksPath", str(root / "no-hooks"))
        write(path, b"baseline\n")
        write("unknown.txt", b"baseline\n")
        write(".github/workflows/dotnet.yml", b"fixture workflow\n")
        write("scripts/quality/draft-test-impact.v2.json", matrix)
        for name in ("select-draft-tests.py", "draft-ci-reference.py"):
            write("scripts/quality/" + name, Path(__file__).with_name(name).read_bytes())
        base = commit("base")
        require(callable(reviewed_adapter(base, run)))

        def wrong_adapter(*args):
            data = run(*args)
            return data + b"# changed\n" if args[-1].endswith(":scripts/quality/draft-ci-reference.py") else data

        try:
            reviewed_adapter(base, wrong_adapter)
        except ValueError:
            pass
        else:
            raise AssertionError("Unreviewed adapter accepted")
        run("checkout", "-b", "candidate")
        write(path, b"green\n")
        green = commit("green")
        ref_merge = merge(base, green)
        proof = {"base": base, "head": green, "merge": ref_merge,
                 "tree": run("rev-parse", "HEAD^{tree}").decode("ascii").strip(),
                 "profile": FULL, "conclusion": "success",
                 "historyComplete": True, "historyInterrupted": False}
        run("checkout", "candidate")
        write(path, b"intermediate\n")
        before = commit("intermediate")
        write(path, b"latest\n")
        after = commit("latest")
        current = merge(base, after)
        event = {"action": "synchronize", "before": before, "after": after,
                 "pull_request": {"draft": True, "labels": [],
                                  "head": {"sha": after}, "base": {"sha": base}}}

        def plan(candidate=proof, current_event=event, merge_commit=current):
            return cumulative_shadow_plan("pull_request", current_event, merge_commit,
                                          candidate, run)

        def full(candidate=proof, current_event=event, merge_commit=current):
            result = plan(candidate, current_event, merge_commit)
            require(result["profile"] == FULL and result["groups"] == list(PROBE_GROUPS)
                    and not result["omittedGroups"])

        result = plan()
        require(result["profile"] == "groups" and result["changedPaths"] == [path]
                and result["referenceMerge"] == ref_merge and result["currentMerge"] == current)
        # Composition tests use actual Git history and an injected synthetic
        # observer. The adapter's own API contract tests remain separate.
        bound_event = copy.deepcopy(event)
        bound_event["number"] = 7
        bound_event["repository"] = {"id": SHADOW_REPOSITORY_ID,
                                     "full_name": SHADOW_REPOSITORY}
        bound_event["pull_request"]["number"] = 7
        bound_event["pull_request"]["base"].update(ref="main", repo={"id": SHADOW_REPOSITORY_ID})
        bound_event["pull_request"]["head"]["repo"] = {"id": SHADOW_REPOSITORY_ID}
        observation = dict(proof, mode="shadow", observation="qualified-history-window",
                           selectionAuthorized=False, referenceRunId=10, currentRunId=12,
                           currentHead=after, qualifiedRunIds=[10])
        calls = []

        def composed(data=observation, current_event=bound_event, merge_commit=current):
            def observe(ref, active, pr_number):
                calls.append((ref, active, pr_number))
                return data
            return compose_shadow_plan("pull_request", current_event, merge_commit,
                                       10, 12, observe, run)

        result = composed()
        require(result["profile"] == "groups" and result["changedPaths"] == [path]
                and result["selectionAuthorized"] is False
                and calls == [(10, 12, 7)])
        for candidate in (None, {}, dict(observation, historyComplete=False),
                          dict(observation, historyInterrupted=True),
                          dict(observation, selectionAuthorized=True),
                          dict(observation, referenceRunId=11),
                          dict(observation, currentRunId=13),
                          dict(observation, currentHead=green),
                          dict(observation, qualifiedRunIds=[10, 10]),
                          dict(observation, qualifiedRunIds=[10, 12]),
                          dict(observation, tree="a" * 40)):
            rejected = composed(candidate)
            require(rejected["profile"] == FULL and not rejected["omittedGroups"]
                    and rejected["selectionAuthorized"] is False)
        mismatch = copy.deepcopy(bound_event)
        mismatch["pull_request"]["head"]["repo"]["id"] = 1
        count = len(calls)
        require(composed(current_event=mismatch)["reason"] == "event-identity-mismatch"
                and len(calls) == count)
        require(composed(current_event=dict(bound_event, action="ready_for_review"))["profile"] == FULL
                and len(calls) == count)
        require(composed(merge_commit=after)["profile"] == FULL)
        full(None)
        for key, value in (("conclusion", "failure"), ("conclusion", "cancelled"),
                           ("profile", "groups"), ("historyComplete", False),
                           ("historyInterrupted", True), ("tree", "a" * 40),
                           ("base", "b" * 40), ("head", after), ("merge", current)):
            full(dict(proof, **{key: value}))
        full(merge_commit=after)
        for action in ("opened", "ready_for_review", "reopened"):
            full(current_event=dict(event, action=action))
        forced = copy.deepcopy(event)
        forced["pull_request"]["labels"] = [{"name": "ci:full"}]
        full(current_event=forced)

        # A covered selective tree is not a new Full anchor.
        budget_path = "tests/HaMi.Agentic.JobState.Probe/AutonomousCorrectionBudgetProbe.cs"
        run("checkout", "-b", "composite", green)
        write(budget_path, b"fixture baseline\n")
        anchor_head = commit("composite full baseline")
        anchor_merge = merge(base, anchor_head)
        anchor_tree = run("rev-parse", "HEAD^{tree}").decode("ascii").strip()
        anchor = dict(proof, runId=20, head=anchor_head, merge=anchor_merge, tree=anchor_tree)
        run("checkout", "composite")
        write(path, b"ledger selective\n")
        first_head = commit("first selective")
        first_merge = merge(base, first_head)
        first_tree = run("rev-parse", "HEAD^{tree}").decode("ascii").strip()
        first_event = copy.deepcopy(event)
        first_event.update(before=anchor_head, after=first_head)
        first_event["pull_request"]["head"]["sha"] = first_head
        recorded = cumulative_shadow_plan("pull_request", first_event, first_merge,
                                          {key: anchor[key] for key in REFERENCE_KEYS}, run)
        recorded.update(selectionAuthorized=False, referenceRunId=20,
                        effectiveReferenceRunId=20, currentRunId=21)
        first_proof = {"runId": 21, "base": base, "head": first_head, "merge": first_merge,
                       "tree": first_tree, "profile": "groups", "selectionPlan": recorded,
                       "executedGroups": recorded["groups"]}
        require(verify_selective_history(anchor, anchor, first_proof, run))
        require(not verify_selective_history(anchor, anchor,
                    dict(first_proof, executedGroups=["budget-rules"]), run))
        require(not verify_selective_history(anchor, anchor,
                    dict(first_proof, selectionPlan=dict(recorded, effectiveReferenceRunId=99)), run))
        run("checkout", "composite")
        write(budget_path, b"budget selective\n")
        second_head = commit("second selective")
        second_merge = merge(base, second_head)
        second_event = copy.deepcopy(bound_event)
        second_event.update(before=first_head, after=second_head)
        second_event["pull_request"]["head"]["sha"] = second_head
        effective = {key: first_proof[key] for key in
                     ("runId", "base", "head", "merge", "tree", "profile")}
        chained = dict(observation, **{key: anchor[key] for key in REFERENCE_KEYS})
        chained.update(referenceRunId=20, currentRunId=22, currentHead=second_head,
                       qualifiedRunIds=[20, 21], effectiveReference=effective)
        second = compose_shadow_plan("pull_request", second_event, second_merge, 20, 22,
                                     lambda *_: chained, run)
        require(second["groups"] == ["budget-rules"] and second["changedPaths"] == [budget_path]
                and second["referenceRunId"] == 20 and second["effectiveReferenceRunId"] == 21
                and second["fullReferenceMerge"] == anchor_merge
                and second["referenceMerge"] == first_merge)
        require(compose_shadow_plan("pull_request", second_event, second_merge, 20, 22,
                    lambda *_: dict(chained, effectiveReference=dict(effective, tree="a" * 40)), run)
                ["profile"] == FULL)
        run("checkout", "candidate")

        # The unknown path was changed in an earlier push, not the last one.
        # A last-push selector would only see the allowlisted C# path.
        run("checkout", "candidate")
        write("unknown.txt", b"earlier unreviewed change\n")
        older = commit("unreviewed")
        write(path, b"latest again\n")
        newest = commit("allowlisted only")
        merged = merge(base, newest)
        later = copy.deepcopy(event)
        later.update({"before": older, "after": newest})
        later["pull_request"]["head"]["sha"] = newest
        full(current_event=later, merge_commit=merged)

        run("checkout", "candidate")
        write(".github/workflows/dotnet.yml", b"changed workflow\n")
        changed = commit("workflow change")
        merged = merge(base, changed)
        later.update({"before": newest, "after": changed})
        later["pull_request"]["head"]["sha"] = changed
        require(plan(current_event=later, merge_commit=merged)["reason"]
                == "quality-infrastructure-changed")
        full(current_event=later, merge_commit=merged)
    print("PASS: cumulative merge-tree diff, qualified reference and full fallback.")
    print("PASS: shadow composition, event binding and no selection authorization.")
    print("PASS: full anchor retained, selective evidence replay and covered-tree advancement.")


def valid_probe_groups(groups):
    return (bool(groups) and all(g in PROBE_GROUPS for g in groups)
            and len(groups) == len(set(groups)))


def probe_group_output(group, output):
    lines = output.splitlines()
    starts = [line for line in lines if line.startswith("PROBE_START:")]
    group_starts = [line for line in lines if line.startswith("PROBE_GROUP_START:")]
    group_passes = [line for line in lines if line.startswith("PROBE_GROUP_PASS:")]
    passes = [line for line in lines if line.startswith("PROBE_PASS:")]
    return (starts == ["PROBE_START: " + group]
            and group_starts == ["PROBE_GROUP_START: " + group]
            and len(group_passes) == 1
            and re.fullmatch(r"PROBE_GROUP_PASS: " + re.escape(group)
                             + r"; elapsedMs=[0-9]+(?:; scenarios=[0-9]+)?", group_passes[0]) is not None
            and len(passes) == 1
            and re.fullmatch(r"PROBE_PASS: " + re.escape(group)
                             + r"; elapsedMs=[0-9]+", passes[0]) is not None
            and lines.index(starts[0]) < lines.index(group_starts[0])
            < lines.index(group_passes[0]) < lines.index(passes[0]))


# These two groups use distinct GUID-scoped probe roots, repositories,
# journals and child processes. Keep the timing experiment and all other
# groups exclusive. Do not introduce concurrent operations within a scenario.
PARALLEL_RECOVERY = ("journal-final", "journal-admission")


def execute_probe_groups(groups, run_group, parallel_recovery=False):
    if not valid_probe_groups(groups):
        return False
    ordered = [group for group in PROBE_GROUPS if group in groups]
    pair = parallel_recovery and all(group in ordered for group in PARALLEL_RECOVERY)
    for group in ordered:
        if pair and group == PARALLEL_RECOVERY[0]:
            with ThreadPoolExecutor(max_workers=2) as executor:
                futures = [executor.submit(run_group, member) for member in PARALLEL_RECOVERY]
                # Wait for both controlled probes, including their cleanup.
                # A failure cannot publish a successful aggregate marker.
                results = [future.result() for future in futures]
            if not all(results):
                return False
        elif pair and group == PARALLEL_RECOVERY[1]:
            continue
        elif not run_group(group):
            return False
    return True


def run_probe_groups(groups, parallel_recovery=False, full_inventory=False):
    # Explicit offline execution only; no shadow plan or skip authorization.
    if not valid_probe_groups(groups) or (full_inventory and tuple(groups) != PROBE_GROUPS):
        return 2
    project = "tests/HaMi.Agentic.JobState.Probe/HaMi.Agentic.JobState.Probe.csproj"
    command = ["dotnet", "run", "--project", project, "--configuration", "Release", "--no-build", "--"]
    try:
        inventory = subprocess.run(command + ["--list-groups"], check=True,
                                   stdout=subprocess.PIPE, text=True, errors="replace", timeout=30)
        if inventory.stdout.splitlines() != list(PROBE_GROUPS):
            print("Probe inventory mismatch.", file=sys.stderr)
            return 1

        output_lock = Lock()
        started = monotonic()

        def run_group(group):
            result = subprocess.run(command + ["--group", group], check=False,
                                    stdout=subprocess.PIPE, text=True, errors="replace")
            # Keep each captured group log contiguous, even for the paired workers.
            with output_lock:
                print(result.stdout, end="", flush=True)
                if result.returncode != 0 or not probe_group_output(group, result.stdout):
                    print("Probe group failed or incomplete: " + group, file=sys.stderr)
                    return False
            return True

        if not execute_probe_groups(groups, run_group, parallel_recovery):
            return 1
        marker = "PROBE_ALL_GROUPS_PASS: " if full_inventory else "PROBE_SELECTION_PASS: "
        print(marker + ",".join(g for g in PROBE_GROUPS if g in groups))
        if parallel_recovery:
            print("PROBE_PARALLEL_WALL_MS=" + str(round((monotonic() - started) * 1000)))
        return 0
    except (OSError, subprocess.SubprocessError):
        print("Probe execution unavailable.", file=sys.stderr)
        return 1


def parallel_recovery_self_test():
    from threading import Barrier

    barrier = Barrier(2, timeout=5)
    lock = Lock()
    calls = []
    completed = set()

    def require(condition):
        if not condition:
            raise AssertionError("Parallel recovery scheduler regression")

    def run(group):
        with lock:
            require(group not in calls)
            calls.append(group)
            if group == "journal-efficiency":
                require(set(PARALLEL_RECOVERY) <= completed)
        if group in PARALLEL_RECOVERY:
            barrier.wait()
        with lock:
            completed.add(group)
        return True

    require(execute_probe_groups(list(PROBE_GROUPS), run, parallel_recovery=True))
    require(len(calls) == len(PROBE_GROUPS) and completed == set(PROBE_GROUPS))
    require(calls[-1] == "journal-efficiency")

    sequential = []
    require(execute_probe_groups(list(PARALLEL_RECOVERY),
                                 lambda group: sequential.append(group) or True))
    require(sequential == list(PARALLEL_RECOVERY))
    single = []
    require(execute_probe_groups([PARALLEL_RECOVERY[1]],
                                 lambda group: single.append(group) or True, parallel_recovery=True))
    require(single == [PARALLEL_RECOVERY[1]])

    calls = []
    barrier.reset()

    def fail(group):
        if group in PARALLEL_RECOVERY:
            barrier.wait()
        with lock:
            calls.append(group)
        return group != PARALLEL_RECOVERY[0]

    require(not execute_probe_groups([*PARALLEL_RECOVERY, "journal-efficiency"],
                                     fail, parallel_recovery=True))
    require(set(calls) == set(PARALLEL_RECOVERY))
    require(not execute_probe_groups(["unknown"], fail, parallel_recovery=True))
    require(not execute_probe_groups([PARALLEL_RECOVERY[0]] * 2, fail, parallel_recovery=True))
    print("PASS: parallel recovery pair, exact complete inventory, exclusive timing and failure propagation.")


def main():
    if sys.argv[1:] == ["--parallel-recovery-self-test"]:
        parallel_recovery_self_test()
        return
    if sys.argv[1:] == ["--run-parallel-recovery-pair"]:
        sys.exit(run_probe_groups(list(PARALLEL_RECOVERY), parallel_recovery=True))
    if sys.argv[1:] == ["--run-windows-full-probe"]:
        if os.name != "nt":
            sys.exit(2)
        sys.exit(run_probe_groups(list(PROBE_GROUPS), parallel_recovery=True, full_inventory=True))
    if len(sys.argv) >= 2 and sys.argv[1] == "--run-probe-groups":
        sys.exit(run_probe_groups(sys.argv[2:]))
    if len(sys.argv) == 3 and sys.argv[1] == "--observe-shadow":
        print(json.dumps(observe_shadow_environment(sys.argv[2]), sort_keys=True))
        return
    if sys.argv[1:] == ["--cumulative-self-test"]:
        cumulative_self_test()
        return
    if sys.argv[1:] == ["--shadow-self-test"]:
        shadow_self_test()
        return
    if sys.argv[1:] == ["--self-test"]:
        self_test()
        return
    if sys.argv[1:]:
        # Unknown or malformed explicit modes must never reach the active
        # default selector or write a profile into GITHUB_OUTPUT.
        sys.exit(2)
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
