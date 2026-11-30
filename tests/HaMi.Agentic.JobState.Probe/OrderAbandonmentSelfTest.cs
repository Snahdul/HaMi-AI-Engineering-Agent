using Akka.Actor;
using Akka.Pattern;
using HaMi.Agentic.Cli.Features.Development;

internal static partial class PersistenceBridgeProbe
{
    internal static async Task SelfTestAbandonmentAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "hami-job-probe-" + Guid.NewGuid().ToString("N"));
        var store = DevelopmentJobStateRoot.OpenOrderProbeFixture(root, create: true);
        try
        {
            Reject(() => { _ = store.RequireFailedPairHandover(); });
            var approval = FixtureApproval();
            DevelopmentOrderClaim claim;
            DevelopmentOrderOperationLedger ledger;
            string journal;
            using (var owner = store.AcquireOrder(Issue))
            {
                owner.ClaimOrder(Guid.NewGuid().ToString("N"), approval);
                claim = owner.CurrentOrder ?? throw new InvalidOperationException("Claim missing.");
                var archive = owner.RequireArchivedOrder();
                using (var host = await OrderJournalHost.OpenAsync(owner, first: true))
                {
                    journal = host.Database;
                    try
                    {
                        var actor = host.System.ActorOf(Props.Create(() => new BridgeActor(claim, archive,
                            archive.EffectiveLimits, approval.BudgetPolicy, owner, true, false, false, root)), "bridge");
                        async Task<BridgeState> AskAsync(object message)
                        {
                            Task<BridgeState> response = actor.Ask<BridgeState>(message, Deadline);
                            await host.Guard.AwaitAsync(response);
                            return await response;
                        }

                        _ = await AskAsync(new ReadState());
                        long now = DateTime.UtcNow.Ticks;
                        var state = await AskAsync(new Advance(DevelopmentOrderOperationLedger.EncodeStart(
                            new(1, claim.ArchiveHash, now))));
                        var operation = state.Ledger.Propose(claim.JobId, "S01", "model", 30, now,
                            OrderOperationAgentBinding.FromAssignment(ModelFixtureAssignment(claim, archive)));
                        state = await AskAsync(new Advance(DevelopmentOrderOperationLedger.EncodeReservation(operation)));
                        owner.ConsumeOrderModelDispatch(state.Ledger, operation);
                    }
                    finally
                    {
                        await host.StopAsync();
                    }
                }
            }

            Reject(() => store.RequireAcceptanceBackendIdle(Issue + 1));
            using (var owner = store.AcquireOrder(Issue))
            {
                var archive = owner.RequireArchivedOrder();
                using (var host = await OrderJournalHost.OpenAsync(owner, first: false))
                {
                    try
                    {
                        var actor = host.System.ActorOf(Props.Create(() => new BridgeActor(claim, archive,
                            archive.EffectiveLimits, approval.BudgetPolicy, owner, true, false, false, root)), "bridge");
                        Task<BridgeState> response = actor.Ask<BridgeState>(new ReadState(), Deadline);
                        await host.Guard.AwaitAsync(response);
                        ledger = (await response).Ledger;
                    }
                    finally
                    {
                        await host.StopAsync();
                    }
                }

                byte[] originalJournal = File.ReadAllBytes(journal);
                byte[] originalDispatch = File.ReadAllBytes(journal + ".model-dispatch-1");
                string journalHash = DevelopmentJobState.Hash(originalJournal);
                string dispatchHash = DevelopmentJobState.Hash(originalDispatch);
                string commit = new('a', 40);
                var binding = claim.Binding;
                var now = DateTimeOffset.UtcNow;
                var decision = new OrderCommentObservation(100, binding.OwnerId, binding.OwnerLogin,
                    OrderAbandonment.Marker(claim, journalHash, dispatchHash, commit), now, now);
                var observed = new OrderIssueObservation(binding.Repository, binding.IssueId, binding.IssueNumber,
                    archive.Title, binding.OwnerId, binding.OwnerLogin, true, true, [], now, true, [decision]);
                using var backend = store.AcquireSandboxBackend();
                Reject(() => owner.AbandonFirstModel(ledger, commit, journalHash, dispatchHash, observed with { Comments = [] }));
                Reject(() => owner.AbandonFirstModel(ledger, commit, journalHash, dispatchHash,
                    observed with { CompleteHistory = false }));
                Reject(() => owner.AbandonFirstModel(ledger, commit, journalHash, dispatchHash, observed with { Comments = [decision, decision] }));
                Reject(() => owner.AbandonFirstModel(ledger, commit, journalHash, dispatchHash, observed with
                {
                    Comments = [decision with { AuthorId = binding.OwnerId + 1 }]
                }));
                Reject(() => owner.AbandonFirstModel(ledger, commit, journalHash, dispatchHash, observed with
                {
                    Comments = [decision with { UpdatedAt = now.AddSeconds(1) }]
                }));
                Reject(() => owner.AbandonFirstModel(ledger, new string('b', 40), journalHash, dispatchHash, observed));
                Reject(() => owner.AbandonFirstModel(ledger, commit, new string('B', 64), dispatchHash, observed));
                Reject(() => owner.AbandonFirstModel(ledger with { S01Guests = 1 }, commit, journalHash, dispatchHash, observed));
                var disposition = owner.AbandonFirstModel(ledger, commit, journalHash, dispatchHash, observed);
                if (disposition.Reservation != ledger.Pending || disposition.Reservation.ReservedSeconds != 30
                    || !File.ReadAllBytes(journal).AsSpan().SequenceEqual(originalJournal)
                    || !File.ReadAllBytes(journal + ".model-dispatch-1").AsSpan().SequenceEqual(originalDispatch))
                    throw new InvalidOperationException("Abandonment changed the original operation.");
                Reject(() => owner.AbandonFirstModel(ledger, commit, journalHash, dispatchHash, observed));
            }

            // A new acceptance may pass the registry, but the abandoned
            // issue cannot be acquired again. Tampering fails closed.
            Reject(() => { using var forbidden = store.AcquireOrder(Issue); });
            store.RequireAcceptanceBackendIdle(Issue + 1);
            string marker = Path.Combine(root, "issue-" + Issue.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + OrderAbandonment.Suffix);
            byte[] receipt = File.ReadAllBytes(marker);
            var prior = OrderStorageJson.Decode<OrderAbandonment>(receipt, OrderAbandonment.MaxBytes);
            store.RequireAbandonedOrder(Issue, prior.JobId, prior.ArchiveHash, prior.JournalHash, prior.DispatchHash);
            Reject(() => store.RequireAbandonedOrder(Issue, new string('b', 32),
                prior.ArchiveHash, prior.JournalHash, prior.DispatchHash));
            Reject(() => store.RequireAbandonedOrder(Issue + 1, prior.JobId,
                prior.ArchiveHash, prior.JournalHash, prior.DispatchHash));
            File.WriteAllBytes(marker, [.. receipt, 0x20]);
            Reject(() => store.RequireAcceptanceBackendIdle(Issue + 1));
            File.WriteAllBytes(marker, receipt);
            string savedMarker = Path.Combine(root, "saved-abandonment-receipt");
            File.Move(marker, savedMarker);
            try
            {
                Reject(() => store.RequireAcceptanceBackendIdle(Issue + 1));
                Reject(() => store.RequireAbandonedOrder(Issue, prior.JobId,
                    prior.ArchiveHash, prior.JournalHash, prior.DispatchHash));
            }
            finally
            {
                File.Move(savedMarker, marker);
            }
            // A second or forged terminal marker cannot release the registry.
            // These are disposable fixture files, never real account claims.
            string pairMarker = Path.Combine(root, "issue-" + Issue.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + FailedPairDisposition.Suffix);
            File.WriteAllBytes(pairMarker, [1]);
            try
            {
                Reject(() => store.RequireAcceptanceBackendIdle(Issue + 1));
                File.Move(marker, savedMarker);
                try
                {
                    Reject(() => store.RequireAcceptanceBackendIdle(Issue + 1));
                    Reject(() => { using var forbidden = store.AcquireOrder(Issue); });
                }
                finally
                {
                    File.Move(savedMarker, marker);
                }
            }
            finally
            {
                File.Delete(pairMarker);
            }

            string unexpected = journal + ".guest-dispatch-2";
            File.WriteAllBytes(unexpected, [1]);
            Reject(() => store.RequireAcceptanceBackendIdle(Issue + 1));
            File.Delete(unexpected);
            byte[] dispatch = File.ReadAllBytes(journal + ".model-dispatch-1");
            File.WriteAllBytes(journal + ".model-dispatch-1", [.. dispatch, 0x20]);
            Reject(() => store.RequireAcceptanceBackendIdle(Issue + 1));
            File.WriteAllBytes(journal + ".model-dispatch-1", dispatch);
            store.RequireAcceptanceBackendIdle(Issue + 1);
            Console.WriteLine("PASS: replayed first-model abandonment, immutable approval, no retry, preserved budget/evidence, registry release, tamper rejection.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
