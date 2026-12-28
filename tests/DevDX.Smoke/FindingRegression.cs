using System.Text.Json;
using DevDX.Core;

public static class FindingRegression
{
    static readonly string Hash1 = new('a', 64), Hash2 = new('b', 64), Hash3 = new('c', 64);
    static void Check(bool ok, string why) { if (!ok) throw new Exception("Finding regression: " + why); }
    static void Reject(Action action, string code)
    {
        try { action(); } catch (AgentFailure error) when (error.Code == code) { return; }
        throw new Exception("Finding regression: expected " + code);
    }
    static Finding Bug(string severity = "P2", string id = "") =>
        new(severity, "Retain all source", "src/import.cs", "The import drops an existing source file.", id);

    public static void Run()
    {
        var empty = FindingLedger.Empty;
        var initial = new Review(true, [Bug(), new("P3", "Button label", "src/window.cs", "The label could be clearer.")]);
        var first = FindingTracker.Apply(empty, initial, Hash1, 1, "REVIEW");
        Check(empty.Findings.Length == 0, "Apply does not mutate the previous checkpoint");
        Check(first.Findings.Select(x => x.Id).SequenceEqual(new[]{"F000001", "F000002"}), "Stable local IDs");
        Check(FindingTracker.HasBlockers(first) && !FindingTracker.Stagnant(first), "P2 blocks before stagnation limit");
        Check(first.Findings[0].FirstCandidate == Hash1 && first.Findings[0].LastCandidate == Hash1, "Candidate provenance");
        Check(ReferenceEquals(first, FindingTracker.Apply(first, initial, Hash1, 1, "REVIEW")), "Receipt replay is idempotent");
        Reject(() => FindingTracker.Apply(first, new Review(true, []), Hash1, 1, "REVIEW"), "REVIEW_RECEIPT_CONFLICT");
        var claimed = FindingTracker.MarkFixClaimed(first, Hash2, 2);
        Check(claimed.Findings.All(x => x.Status == FindingTracker.FixClaimed) && FindingTracker.HasBlockers(claimed), "Developer cannot close a finding");
        var omitted = FindingTracker.Apply(claimed, new Review(true, []), Hash2, 2, "REVIEW");
        Check(omitted.Findings[0].Status == FindingTracker.Open && omitted.Findings[0].UnresolvedIterations == 2, "Omission remains unresolved");
        var omittedFinal = FindingTracker.Apply(omitted, new Review(true, []), Hash2, 2, "FINAL_REVIEW");
        Check(omittedFinal.Findings[0].UnresolvedIterations == 2 && !FindingTracker.FinalConfirmed(omittedFinal, new Review(true, [])), "Final neither double counts nor bypasses blocker");
        var stagnant = FindingTracker.Apply(omittedFinal, new Review(false, []), Hash3, 3, "REVIEW");
        Check(FindingTracker.Stagnant(stagnant) && stagnant.History.Any(x => x.Id == "F000001" && x.Iteration == 3), "Omitted blockers reach stagnation with retained history");
        var resolution = new FindingResolution("F000001", "The candidate preserves the original file through the corrected import.");
        Reject(() => FindingTracker.Apply(first, new Review(false, [], [resolution]), Hash2, 2, "REVIEW"), "INCOMPLETE_REVIEW_RESOLUTION");
        var fixedLedger = FindingTracker.Apply(claimed, new Review(true, [], [resolution]), Hash2, 2, "REVIEW");
        Check(fixedLedger.Findings[0].Status == FindingTracker.VerifiedFixed && fixedLedger.Findings[0].UnresolvedIterations == 0, "Explicit verification closes finding");
        Check(!FindingTracker.HasBlockers(fixedLedger) && fixedLedger.Findings[1].Status == FindingTracker.Open, "Open P3 remains visible without blocking");
        Check(!FindingTracker.FinalConfirmed(fixedLedger, new Review(true, [])), "Final must re-confirm prior blocker");
        var final = new Review(true, [], [new("F000001", "Fresh final inspection confirms the fix.")]);
        var verified = FindingTracker.Apply(fixedLedger, final, Hash2, 2, "FINAL_REVIEW");
        Check(FindingTracker.FinalConfirmed(verified, final), "Independent final confirms fix");
        Check(verified.History.Count(x => x.Id == "F000001" && x.ToStatus == FindingTracker.VerifiedFixed) == 2, "Regular/final evidence stays separate");
        var restored = JsonSerializer.Deserialize<FindingLedger>(JsonSerializer.Serialize(verified))!;
        FindingTracker.Validate(restored);
        Check(FindingTracker.FinalConfirmed(restored, final), "Persistent ledger round trip");
        var restarted = FindingTracker.RestartFromBaseline(verified, Hash1, 3);
        Check(restarted.Findings.All(x => x.Status == FindingTracker.Open && x.UnresolvedIterations == 1 &&
            x.LastIteration == 3 && x.LastCandidate == Hash1 && x.LastStage == "DEVELOP"), "Baseline retry reopens every finding and resets stagnation");
        Check(restarted.Findings[0].FirstCandidate == Hash1 && restarted.Receipts!.Length == verified.Receipts!.Length &&
            restarted.History.Length == verified.History.Length + verified.Findings.Length, "Baseline retry retains identities, receipts and full history");
        Check(!FindingTracker.FinalConfirmed(restarted, final), "Historical final verification cannot authorize the restored baseline");
        var retriedReview = FindingTracker.Apply(restarted, new Review(true, [Bug(id:"F000001")]), Hash3, 3, "REVIEW");
        Check(retriedReview.Findings[0].UnresolvedIterations == 1, "First review after baseline retry does not double count the new iteration");
        Reject(() => FindingTracker.RestartFromBaseline(verified,Hash1,2), "REVIEW_ITERATION_REGRESSION");
        var nextRegular = FindingTracker.Apply(verified, new Review(true, []), Hash3, 3, "REVIEW");
        Check(!FindingTracker.FinalConfirmed(nextRegular, final), "A prior candidate's final review cannot approve a newer candidate");
        var reopened = FindingTracker.Apply(verified, new Review(true, [Bug(id:"F000001")]), Hash3, 3, "REVIEW");
        Check(reopened.Findings[0].Status == FindingTracker.Open && reopened.Findings[0].FirstCandidate == Hash1 &&
            reopened.Findings[0].LastCandidate == Hash3 && reopened.Findings[0].UnresolvedIterations == 1, "Recurrence retains ID and first provenance");
        var fallback = FindingTracker.Apply(first, new Review(true, [new("P2", " Retain   all source ", "SRC/import.cs", "Still missing the file.")]), Hash2, 2, "REVIEW");
        Check(fallback.Findings.Length == 2 && fallback.Findings[0].Id == "F000001", "Normalized identity fallback");
        CheckInvalidReports(first, resolution, stagnant);
        CheckHistoryIntegrity(first, claimed, omitted, verified, restarted);
        var levels = FindingTracker.Apply(FindingLedger.Empty, new Review(true,
            Enumerable.Range(0,4).Select(i => new Finding("P"+i, "Issue "+i, "src/app.cs", "Evidence "+i)).ToArray()), Hash1, 1, "REVIEW");
        Check(levels.Findings.Select(x => x.Severity).SequenceEqual(new[]{"P0","P1","P2","P3"}), "All severity levels persist");
        var critical = levels.Findings.Where(x => x.Severity != "P3").Select(x => new FindingResolution(x.Id,"Verified "+x.Id)).ToArray();
        var allFixed = FindingTracker.Apply(levels, new Review(true, [], critical), Hash2, 2, "REVIEW");
        Check(!FindingTracker.HasBlockers(allFixed), "All critical issues can be verified");
        Check(!FindingTracker.FinalConfirmed(allFixed,new Review(true,[],critical.Take(2).ToArray())), "Final cannot omit one historical blocker");
        using var prompt = JsonDocument.Parse(FindingTracker.DescribeForReview(allFixed));
        Check(prompt.RootElement.GetArrayLength() == 4 && prompt.RootElement[0].GetProperty("id").GetString() == "F000001", "Known context includes stable IDs");
        Console.WriteLine("PASS: persistent P0-P3 ledger, independent resolutions, final reconfirmation, recurrence, omission/severity guards, stagnation, idempotent receipts and summary/history/receipt consistency");
    }

    static void CheckHistoryIntegrity(FindingLedger first, FindingLedger claimed, FindingLedger omitted,
        FindingLedger verified, FindingLedger restarted)
    {
        // v0.2.0 accepted a summary-only P2 -> P3 edit despite the original P2 history/receipt,
        // allowing an empty final review to pass. Neither reopening a checkpoint nor receipt
        // replay may turn an inconsistent finding summary into independent evidence.
        var downgraded = first with { Findings = [first.Findings[0] with { Severity = "P3" }, first.Findings[1]] };
        Reject(() => FindingTracker.Validate(downgraded), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Apply(downgraded, new(true, []), Hash1, 1, "FINAL_REVIEW"), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.FinalConfirmed(downgraded, new(true, [])), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(first with { Findings = [first.Findings[0] with
            { Status = FindingTracker.VerifiedFixed, UnresolvedIterations = 0 }, first.Findings[1]] }), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(omitted with { Findings = [omitted.Findings[0] with
            { UnresolvedIterations = 1 }, omitted.Findings[1]] }), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(verified with { Findings = [verified.Findings[0] with
            { LastCandidate = Hash3 }, verified.Findings[1]] }), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(first with { Findings = [first.Findings[0] with
            { FirstCandidate = Hash3 }, first.Findings[1]] }), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(first with { History = [] }), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(first with { Receipts = [] }), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(first with { History = [first.History[0] with
            { FromStatus = FindingTracker.Open }, first.History[1]] }), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(verified with { Receipts = verified.Receipts!.Reverse().ToArray() }), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(verified with { History = verified.History.Reverse().ToArray() }), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(first with { Receipts = [first.Receipts![0] with
            { Candidate = Hash3 }] }), "INVALID_FINDING_LEDGER");
        foreach (var valid in new[] { first, claimed, omitted, verified, restarted })
        {
            var restored = JsonSerializer.Deserialize<FindingLedger>(JsonSerializer.Serialize(valid))!;
            FindingTracker.Validate(restored);
        }
        var restartedClaim = FindingTracker.MarkFixClaimed(restarted, Hash3, 3);
        FindingTracker.Validate(restartedClaim);
        var retry = FindingTracker.Apply(restartedClaim, new(true, [Bug(id: "F000001")]), Hash3, 3, "REVIEW");
        FindingTracker.Validate(retry);
        Check(retry.Findings[0].UnresolvedIterations == 1, "History reconstruction preserves baseline retry counting");
    }

    static void CheckInvalidReports(FindingLedger first, FindingResolution resolution, FindingLedger stagnant)
    {
        void Apply(Review review) => FindingTracker.Apply(first, review, Hash2, 2, "REVIEW");
        Reject(() => Apply(new(true,[Bug("P3","F000001")])), "REVIEW_SEVERITY_DOWNGRADE");
        Check(first.Findings[0].Severity == "P2", "Rejected report is atomic");
        Check(FindingTracker.Apply(first,new(true,[Bug("P0","F000001")]),Hash2,2,"REVIEW").Findings[0].Severity == "P0", "Severity can escalate");
        Reject(() => Apply(new(true,[Bug(id:"F999999")])), "UNKNOWN_FINDING_ID");
        Reject(() => Apply(new(true,[],[new("F999999","Claimed fixed")])), "UNKNOWN_FINDING_ID");
        Reject(() => Apply(new(true,[Bug(id:"F000001"),Bug(id:"F000001")])), "DUPLICATE_FINDING_ID");
        Reject(() => Apply(new(true,[Bug(),Bug()])), "DUPLICATE_FINDING_ID");
        Reject(() => Apply(new(true,[Bug(id:"F000001")],[resolution])), "CONFLICTING_FINDING_RESULT");
        Reject(() => Apply(new(true,[],[resolution,resolution])), "INVALID_REVIEW_OUTPUT");
        Reject(() => Apply(new(true,[],[new("F000001"," ")])), "INVALID_REVIEW_OUTPUT");
        Reject(() => Apply(new(true,[Bug("P9")])), "INVALID_REVIEW_OUTPUT");
        Reject(() => Apply(new(true,[Bug(id:"F000001\n")])), "INVALID_REVIEW_OUTPUT");
        Reject(() => FindingTracker.Apply(first,new(true,[]),"unknown",2,"REVIEW"), "INVALID_FINDING_CONTEXT");
        Reject(() => FindingTracker.Apply(first,new(true,[]),Hash2,2,"DEVELOP"), "INVALID_FINDING_CONTEXT");
        Reject(() => FindingTracker.Apply(first,new(true,[]),Hash2,1,"FINAL_REVIEW"), "REVIEW_CANDIDATE_CONFLICT");
        Reject(() => FindingTracker.Apply(first,new(true,[]),Hash2,2,"FINAL_REVIEW"), "FINAL_REVIEW_WITHOUT_REVIEW");
        Reject(() => FindingTracker.Apply(stagnant,new(true,[]),Hash1,1,"FINAL_REVIEW"), "REVIEW_ITERATION_REGRESSION");
        Reject(() => FindingTracker.Validate(first with { Findings=[first.Findings[0],first.Findings[0]] }), "INVALID_FINDING_LEDGER");
        Reject(() => FindingTracker.Validate(first with { Findings=[first.Findings[0] with { Status="ACCEPTED_RISK" }] }), "INVALID_FINDING_LEDGER");
        Check(!FindingTracker.FinalConfirmed(first,new(false,[])), "Incomplete final cannot pass");
    }
}
