# M5c S01 – Akka.Persistence bridge experiment

Status: implemented as a disposable offline probe, CI and architectural decision pending. Issue #70; ADR-0004/0005 remain authoritative for production. This is not a new runtime, production persistence provider or migration.

## Design

Reuse the existing JobState.Probe executable and its canonical issue lease/process-launch isolation. Each case has its own temporary directory, SQLite database and stable persistence ID derived from the same synthetic JobId. The existing V1 Accepted record is **only an ownership sentinel**, never updated as a parallel workflow state. The journal is the sole authority for this fixture's workflow transitions. The actor folds string events into a small state; its commands acknowledge only from Persist callbacks. RecoveryCompleted gates commands; replay never starts effects. Synthetic result files are created exclusively and flushed; the first accepted digest is persisted before the parent kills the process. A new process must acquire the same lease, replay and compare the accepted bytes before proceeding to S02. An alternate case recovers a reserved but uncertain S01 and refuses further effects. The preexisting cross-process ownership and V1 tests remain mandatory.

Use maintained Akka.Persistence.Sql.Hosting 1.5.73 with Akka.Persistence and Akka.Persistence.Hosting 1.5.74, matching existing Akka.Hosting 1.5.74, and Microsoft.Data.Sqlite 11.0.0. All references are test-only; no custom journal implementation, no snapshots, no actual model/sandbox/GitHub operations. Use the current existing Linux and Windows probe invocation; no new CI workflow. Database opens ReadWrite (not create) on reentry. Actual package compatibility, resolved dependency/advisory/license review and runtime results remain pending.

Sources: https://getakka.net/articles/persistence/event-sourcing.html ; https://www.nuget.org/packages/Akka.Persistence.Sql.Hosting/1.5.73 ; https://www.nuget.org/packages/Akka.Persistence/1.5.74 ; https://www.nuget.org/packages/Microsoft.Data.Sqlite/11.0.0 ; https://linq2db.github.io/api/linq2db/linq2db--LinqToDB.ProviderName.html .

## Acceptance and limits

- Child holds existing issue lease; competing process receives BUSY. Kill child after persistence acknowledgment (accepted or reserved); parent confirms original claim remains, then starts a new process with the same database and identity.
- Accepted branch: replay recovers S01 artifact digest; verify actual bytes, create S02 output once; unchanged S01, no second generation effect. Unknown branch: reservation remains consumed, no output or retry.
- Test actual journal and native SQLite on both OS, not an in-memory journal or an ActorSystem-only restart. Existing V1 probe unchanged except invocation of the extra test.
- These are synthetic effects, not real external operation reconciliation or proof of durable storage through power loss. No proof of production ACLs/Unix file modes for database and sidecars, link/rollback protection, backups or migration. The simple event vocabulary is not the eventual production contract. No dual state authority; production decision and concrete private storage integration require S02 review. No CI bypass or separate workflow.


## S01 result and S02 decision

CI 45613428906 passed on both OS including the actual journal process-kill/reentry marker. The owner approved the standard-journal bridge direction (Issue #70 comment 7162605006). [ADR-0006](decisions/0006-persistent-development-order-journal.md) records the production boundary and staged implementation. S03.1 replaces the fixture's conceptual V1 sentinel with a separate versioned order-claim primitive in the host code; the existing probe still tests the original isolated S01 experiment until S03.2 integrates the protected journal. No claim of completed production journal integration or package/security acceptance.

## S07.2 – bounded predecessor handover from #74

The terminal failed-pair disposition at host `2c8ff505533e5f3b904a7009a2dc173e92d88144` preserves the old pending S02 guest, the original 1020-second reservation charge and the previously accepted S01 candidate. The historical job is never reopened or completed. The positive handover gate takes the existing account backend and historical issue locks, verifies the exact original evidence set and archive, validates the canonical terminal receipt and exact original owner decision, and reads only the protected calculator bytes matching the accepted digest. It does not open the historical SQLite journal for writing, dispatch a guest or model, create a successor claim, or expose the source in console output. The original verified replay and revalidation are bound by the exact historical evidence digest; this gate is not a new execution or independent verifier run.

The explicit HaMi11 probe command `pair-acceptance-74-handover <clean-host-checkout> <host-commit>` emits a redacted `ACCEPTANCE_PAIR_HANDOVER_VERIFIED` marker with the receipt digest only on success. A positive real result still requires the actual private historical state. Synthetic tests only exercise identity and negative byte checks; no fake accepted historical fixture is introduced.

Proposed next increment, subject to review and separate authorization: bind a new correction order and host revision to the predecessor issue/job/archive/evidence/receipt/accepted calculator digest, original charge, and reviewed baseline/contract/scope. Import only the immutable S01 bytes after re-reading the gate under locks. Do not copy the failed S02 candidate or fabricate a new S01 model/guest receipt. Model S02, independent formatter verification and FINAL need a separately approved bounded budget and new operation identities. The old charge remains historical; the successor ledger must distinguish imported evidence from its own effects. Registry admission and independent S02/FINAL verification remain mandatory. No generic cross-order migration, retry policy, production CLI entry or merge. Full S07 acceptance and the equivalent-quality efficiency comparison remain open.

### S07.3a – correction-order import evidence contract

The optional `acceptedPredecessor` field is limited to the exact verified #74 evidence and disposition digest. A correction order explicitly allocates zero S01 calls/guests, one S02 model, one S02 guest and one FINAL guest; the old 1020 seconds are historical, not reusable credit. Existing orders still require positive S01/S02 budgets. A correction policy must have identical defaults and maximums, 420 s FINAL and 150 s safety reserve. The 1200 s test window is a proposal, not an approved runtime budget.

The protected successor import file is an immutable evidence envelope containing exact calculator bytes, historical receipt identity and the new claim/archive binding. It must be written exclusively and checked against a fresh validated historical handover. It is not a second workflow journal. This increment explicitly blocks the existing workflow selector and reservations for correction budgets; the import journal event and integration of S02/FINAL are still required before any real successor can execute. No new issue, approval or dispatch in this increment.

The explicit `pair-acceptance-74-import-self-test <clean-host-checkout> <host-commit>` command exercises real historic bytes against an isolated temporary synthetic successor. It verifies exclusive creation, close/reopen and exact readback, wrong hash/source rejection and tamper rejection. The synthetic authority is never written to the account registry or GitHub; no import workflow event or external operation is produced. It is not a real successor execution or a process-crash journal replay.
