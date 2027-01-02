using WindowAnchor.Services;

namespace WindowAnchor.Tests;

public class ExplorerRestartRecoveryOfferTests
{
    [Fact]
    public void No_offer_on_baseline_ordinary_close_or_windowanchor_restart_while_explorer_survives()
    {
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var candidate = Snapshot("s1", Window(@"C:\Work", @"C:\Docs"));
        var service = new ExplorerRestartRecoveryOfferService(
            () => candidate,
            settleTimeout: TimeSpan.FromSeconds(4),
            utcNow: () => now);
        int offerCount = 0;
        service.OfferReady += (_, _) => offerCount++;

        var gen = new ExplorerProcessGeneration(1000, 100);
        // Baseline (WindowAnchor start while Explorer survives).
        Assert.Null(service.Observe([gen], [Window(@"C:\Work", @"C:\Docs")]));

        // Ordinary tab close & window close while same Explorer generation stays alive.
        now = now.AddSeconds(10);
        Assert.Null(service.Observe([gen], [Window(@"C:\Work")]));
        now = now.AddSeconds(10);
        Assert.Null(service.Observe([gen], []));

        // Multi-process Explorer: secondary worker exits while primary shell survives.
        var worker = new ExplorerProcessGeneration(2000, 200);
        Assert.Null(service.Observe([gen, worker], []));
        now = now.AddSeconds(10);
        Assert.Null(service.Observe([gen], []));

        Assert.Equal(0, offerCount);
        Assert.Null(service.PendingOffer);
    }

    [Fact]
    public void Offers_once_after_bounded_settle_when_explorer_restarts_with_missing_windows()
    {
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var candidate = Snapshot("s1", Window(@"C:\Work", @"C:\Docs"), Window(@"C:\Media"));
        var service = new ExplorerRestartRecoveryOfferService(
            () => candidate,
            settleTimeout: TimeSpan.FromSeconds(4),
            utcNow: () => now);
        var raised = new List<ExplorerRecoveryOffer>();
        service.OfferReady += (_, offer) => raised.Add(offer);

        var oldGen = new ExplorerProcessGeneration(1000, 100);
        var newGen = new ExplorerProcessGeneration(1000, 500); // Same PID reused, different start ticks!

        service.Observe([oldGen], candidate.Windows);

        // Restart detected, settle window not elapsed yet -> no offer yet.
        now = now.AddSeconds(1);
        Assert.Null(service.Observe([newGen], []));
        Assert.Empty(raised);

        // Still inside settle window.
        now = now.AddSeconds(2);
        Assert.Null(service.Observe([newGen], []));
        Assert.Empty(raised);

        // Settle window elapsed, windows still missing -> exactly one offer.
        now = now.AddSeconds(3);
        ExplorerRecoveryOffer? offer = service.Observe([newGen], [Window(@"C:\ExplicitFolder")]);
        Assert.NotNull(offer);
        Assert.Equal(candidate.SnapshotId, offer.Candidate.SnapshotId);
        Assert.Single(raised);

        // Subsequent observations for same candidate do not spam.
        now = now.AddSeconds(30);
        Assert.Null(service.Observe([newGen], [Window(@"C:\ExplicitFolder")]));
        var thirdGen = new ExplorerProcessGeneration(3000, 900);
        Assert.Null(service.Observe([thirdGen], []));
        now = now.AddSeconds(10);
        Assert.Null(service.Observe([thirdGen], []));
        Assert.Single(raised);
    }

    [Fact]
    public void No_offer_when_native_restart_already_returned_all_windows_including_duplicates()
    {
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        var candidate = Snapshot("s1", Window(@"C:\Work", @"C:\Work", @"C:\Docs"));
        var service = new ExplorerRestartRecoveryOfferService(
            () => candidate,
            settleTimeout: TimeSpan.FromSeconds(2),
            utcNow: () => now);
        int offerCount = 0;
        service.OfferReady += (_, _) => offerCount++;

        service.Observe([new ExplorerProcessGeneration(1000, 100)], candidate.Windows);
        now = now.AddSeconds(1);
        Assert.Null(service.Observe([new ExplorerProcessGeneration(2000, 200)], []));

        // Native restart returned all 3 tabs including duplicate C:\Work -> no offer.
        now = now.AddSeconds(5);
        Assert.Null(service.Observe([new ExplorerProcessGeneration(2000, 200)], [Window(@"C:\Docs", @"C:\Work", @"C:\Work")]));
        Assert.Equal(0, offerCount);
        Assert.Null(service.PendingOffer);

        // Verify duplicate multiplicity check: missing one duplicate returns false.
        Assert.False(ExplorerRestartRecoveryOfferService.AreAllSavedWindowsPresent(
            candidate.Windows,
            [Window(@"C:\Work", @"C:\Docs")]));
    }

    [Fact]
    public void Dismiss_suppresses_candidate_permanently_until_new_snapshot_exists()
    {
        var now = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        ExplorerRecoverySnapshot candidate = Snapshot("s1", Window(@"C:\Work"));
        var service = new ExplorerRestartRecoveryOfferService(
            () => candidate,
            settleTimeout: TimeSpan.Zero,
            utcNow: () => now);

        service.Observe([new ExplorerProcessGeneration(1, 1)], candidate.Windows);
        ExplorerRecoveryOffer? first = service.Observe([new ExplorerProcessGeneration(2, 2)], []);
        Assert.NotNull(first);

        service.DismissPendingOffer();
        Assert.Null(service.PendingOffer);

        // Restart again with same snapshot s1 -> suppressed.
        Assert.Null(service.Observe([new ExplorerProcessGeneration(3, 3)], []));

        // New candidate s2 exists -> restart can offer s2.
        candidate = Snapshot("s2", Window(@"C:\NewProject"));
        ExplorerRecoveryOffer? second = service.Observe([new ExplorerProcessGeneration(4, 4)], []);
        Assert.NotNull(second);
        Assert.Equal("s2", second.Candidate.SnapshotId);
    }

    private static ExplorerRecoverySnapshot Snapshot(string id, params ExplorerRecoveryWindow[] windows) => new()
    {
        SnapshotId = id,
        CapturedAtUtc = new DateTime(2027, 1, 2, 9, 55, 0, DateTimeKind.Utc),
        CaptureStatus = ExplorerCaptureStatus.Complete,
        Windows = windows.ToList()
    };

    private static ExplorerRecoveryWindow Window(params string[] tabs) => new()
    {
        TabPaths = tabs.ToList(),
        ActiveTabIndex = 0,
        FolderPath = tabs[0]
    };
}
