using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevDX.Core;

public sealed record FindingResolution(string Id, string Evidence);

public sealed record TrackedFinding(
    string Id, string Severity, string Title, string Path, string Evidence, string Status,
    string FirstCandidate, string LastCandidate, int FirstIteration, int LastIteration,
    int UnresolvedIterations, string LastStage);

public sealed record FindingHistoryEntry(
    string Id, string Candidate, int Iteration, string Stage,
    string FromStatus, string ToStatus, string Severity, string Evidence);

public sealed record ReviewReceipt(string Candidate, int Iteration, string Stage, string ReportHash);

public sealed record FindingLedger(TrackedFinding[] Findings, FindingHistoryEntry[] History, ReviewReceipt[]? Receipts = null)
{
    public static FindingLedger Empty => new([], [], []);
}

/// <summary>
/// A persisted review is evidence about a particular frozen candidate. The developer's completion
/// and a review's omission of an old issue never count as independent verification of its fix.
/// </summary>
public static class FindingTracker
{
    public const string Open = "OPEN";
    public const string FixClaimed = "FIX_CLAIMED";
    public const string VerifiedFixed = "VERIFIED_FIXED";
    public const int MaxTrackedFindings = 5000;
    public const int MaxHistoryEntries = 100000;

    static bool ValidId(string id) => Regex.IsMatch(id, @"\AF[0-9]{6}\z");
    static bool ValidHash(string hash) => Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z");
    static int Rank(string severity) => severity switch
    {
        "P0" => 0, "P1" => 1, "P2" => 2, "P3" => 3,
        _ => throw new AgentFailure("INVALID_REVIEW_OUTPUT")
    };

    static string Identity(string path, string title) =>
        path.Replace('\\', '/').Trim().Normalize(NormalizationForm.FormC) + "\n" +
        Regex.Replace(title.Trim().Normalize(NormalizationForm.FormC), @"\s+", " ");

    static bool ValidText(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Contains('\0');

    static string ReportHash(Review review) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(new { review.Complete, review.Findings, Resolved = review.Resolved ?? [] })))).ToLowerInvariant();

    static void CheckContext(string candidate, int iteration, string stage)
    {
        if (candidate is null || !ValidHash(candidate) || iteration < 1 ||
            stage is not ("REVIEW" or "FINAL_REVIEW" or "DEVELOP"))
            throw new AgentFailure("INVALID_FINDING_CONTEXT");
    }

    public static void Validate(FindingLedger ledger)
    {
        if (ledger is null || ledger.Findings is null || ledger.History is null ||
            ledger.Findings.Length > MaxTrackedFindings || ledger.History.Length > MaxHistoryEntries ||
            (ledger.Receipts?.Length ?? 0) > MaxHistoryEntries)
            throw new AgentFailure("INVALID_FINDING_LEDGER");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in ledger.Findings)
        {
            if (item is null || item.Id is null || !ValidId(item.Id) || !ids.Add(item.Id) ||
                item.Severity is not ("P0" or "P1" or "P2" or "P3") ||
                !ValidText(item.Title, CliAgents.MaxTitle) || !ValidText(item.Path, CliAgents.MaxPath) ||
                !ValidText(item.Evidence, CliAgents.MaxEvidence) ||
                item.Status is not (Open or FixClaimed or VerifiedFixed) ||
                item.FirstCandidate is null || !ValidHash(item.FirstCandidate) ||
                item.LastCandidate is null || !ValidHash(item.LastCandidate) ||
                item.FirstIteration < 1 || item.LastIteration < item.FirstIteration ||
                item.UnresolvedIterations < 0 ||
                (item.Status == VerifiedFixed ? item.UnresolvedIterations != 0 : item.UnresolvedIterations < 1) ||
                item.LastStage is not ("REVIEW" or "FINAL_REVIEW" or "DEVELOP"))
                throw new AgentFailure("INVALID_FINDING_LEDGER");
        }
        foreach (var entry in ledger.History)
        {
            if (entry is null || !ids.Contains(entry.Id) || entry.Candidate is null || !ValidHash(entry.Candidate) ||
                entry.Iteration < 1 || entry.Stage is not ("REVIEW" or "FINAL_REVIEW" or "DEVELOP") ||
                entry.FromStatus is not ("" or Open or FixClaimed or VerifiedFixed) ||
                entry.ToStatus is not (Open or FixClaimed or VerifiedFixed) ||
                entry.Severity is not ("P0" or "P1" or "P2" or "P3") ||
                !ValidText(entry.Evidence, CliAgents.MaxEvidence))
                throw new AgentFailure("INVALID_FINDING_LEDGER");
        }
        var receiptKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var receipt in ledger.Receipts ?? [])
        {
            if (receipt is null || receipt.Candidate is null || !ValidHash(receipt.Candidate) ||
                receipt.Iteration < 1 || receipt.Stage is not ("REVIEW" or "FINAL_REVIEW") ||
                receipt.ReportHash is null || !ValidHash(receipt.ReportHash) ||
                !receiptKeys.Add(receipt.Candidate + ":" + receipt.Iteration + ":" + receipt.Stage))
                throw new AgentFailure("INVALID_FINDING_LEDGER");
        }
        ValidateHistory(ledger);
    }

    sealed record HistoryState(string Status, string Severity, string FirstCandidate, int FirstIteration,
        string LastCandidate, int LastIteration, int UnresolvedIterations, string LastStage);

    // A summary is not independent evidence. Reconstruct the gate-relevant fields from the
    // append-only transitions so a damaged summary cannot downgrade or silently close a blocker.
    // DEVELOP/FIX_CLAIMED deliberately preserves the last independently observed candidate;
    // this also accepts the valid histories written by v0.2.0.
    static void ValidateHistory(FindingLedger ledger)
    {
        static string Key(string hash, int iteration, string stage) => hash.ToLowerInvariant() + ":" + iteration + ":" + stage;
        static void Invalid() => throw new AgentFailure("INVALID_FINDING_LEDGER");
        var receiptKeys = new HashSet<string>(StringComparer.Ordinal);
        var candidates = new Dictionary<int, string>();
        var lastReceiptIteration = 0;
        foreach (var receipt in ledger.Receipts ?? [])
        {
            var hash = receipt.Candidate.ToLowerInvariant();
            if (receipt.Iteration < lastReceiptIteration ||
                candidates.TryGetValue(receipt.Iteration, out var candidate) && candidate != hash ||
                !receiptKeys.Add(Key(hash, receipt.Iteration, receipt.Stage))) Invalid();
            if (receipt.Stage == "FINAL_REVIEW" && !receiptKeys.Contains(Key(hash, receipt.Iteration, "REVIEW"))) Invalid();
            candidates[receipt.Iteration] = hash;
            lastReceiptIteration = receipt.Iteration;
        }
        var states = new Dictionary<string, HistoryState>(StringComparer.Ordinal);
        var lastHistoryIteration = 0;
        foreach (var entry in ledger.History)
        {
            if (entry.Iteration < lastHistoryIteration) Invalid();
            lastHistoryIteration = entry.Iteration;
            var hash = entry.Candidate.ToLowerInvariant();
            if (entry.Stage != "DEVELOP" && !receiptKeys.Contains(Key(hash, entry.Iteration, entry.Stage))) Invalid();
            if (!states.TryGetValue(entry.Id, out var previous))
            {
                if (entry.FromStatus != "" || entry.ToStatus != Open || entry.Stage == "DEVELOP") Invalid();
                states[entry.Id] = new(Open, entry.Severity, hash, entry.Iteration, hash, entry.Iteration, 1, entry.Stage);
                continue;
            }
            if (entry.FromStatus != previous.Status || Rank(entry.Severity) > Rank(previous.Severity)) Invalid();
            if (entry.Stage == "DEVELOP")
            {
                if (entry.Severity != previous.Severity) Invalid();
                if (entry.ToStatus == FixClaimed && previous.Status == Open)
                    states[entry.Id] = previous with { Status = FixClaimed };
                else if (entry.ToStatus == Open && entry.Iteration > previous.LastIteration)
                    states[entry.Id] = previous with
                    {
                        Status = Open, LastCandidate = hash, LastIteration = entry.Iteration,
                        UnresolvedIterations = 1, LastStage = "DEVELOP"
                    };
                else Invalid();
            }
            else
            {
                if (entry.ToStatus is not (Open or VerifiedFixed) ||
                    entry.ToStatus == VerifiedFixed && entry.Severity != previous.Severity) Invalid();
                var count = entry.ToStatus == VerifiedFixed ? 0 :
                    previous.Status == VerifiedFixed || previous.Severity == "P3" && entry.Severity != "P3" ? 1 :
                    previous.UnresolvedIterations + (previous.LastIteration < entry.Iteration ? 1 : 0);
                states[entry.Id] = previous with
                {
                    Status = entry.ToStatus, Severity = entry.Severity, LastCandidate = hash,
                    LastIteration = entry.Iteration, UnresolvedIterations = count, LastStage = entry.Stage
                };
            }
        }
        foreach (var item in ledger.Findings)
        {
            if (!states.TryGetValue(item.Id, out var state) ||
                item.Status != state.Status || item.Severity != state.Severity ||
                item.FirstCandidate.ToLowerInvariant() != state.FirstCandidate || item.FirstIteration != state.FirstIteration ||
                item.LastCandidate.ToLowerInvariant() != state.LastCandidate || item.LastIteration != state.LastIteration ||
                item.UnresolvedIterations != state.UnresolvedIterations || item.LastStage != state.LastStage) Invalid();
        }
    }

    public static bool HasBlockers(FindingLedger ledger) =>
        ledger.Findings.Any(item => item.Status != VerifiedFixed && Rank(item.Severity) <= 2);

    public static bool Stagnant(FindingLedger ledger, int threshold = 3) =>
        ledger.Findings.Any(item => item.Status != VerifiedFixed && Rank(item.Severity) <= 2 &&
                                    item.UnresolvedIterations >= threshold);

    /// <summary>
    /// An explicit baseline retry discards prior repair bytes, so prior verification cannot close
    /// an issue in this new attempt. Resume uses its preserved candidate and must not call this.
    /// </summary>
    public static FindingLedger RestartFromBaseline(FindingLedger ledger, string baselineSha256, int newGlobalIteration)
    {
        Validate(ledger);
        CheckContext(baselineSha256, newGlobalIteration, "DEVELOP");
        if ((ledger.Receipts ?? []).Any(x => x.Iteration >= newGlobalIteration) ||
            ledger.Findings.Any(x => x.LastIteration >= newGlobalIteration))
            throw new AgentFailure("REVIEW_ITERATION_REGRESSION");
        var hash = baselineSha256.ToLowerInvariant();
        var history = ledger.History.ToList();
        var findings = ledger.Findings.Select(item =>
        {
            history.Add(new(item.Id, hash, newGlobalIteration, "DEVELOP", item.Status, Open, item.Severity,
                "Explicit retry from the original baseline invalidates prior fix verification. Independent review is required again."));
            return item with
            {
                Status = Open, LastCandidate = hash, LastIteration = newGlobalIteration,
                UnresolvedIterations = 1, LastStage = "DEVELOP"
            };
        }).ToArray();
        if (history.Count > MaxHistoryEntries) throw new AgentFailure("FINDING_HISTORY_LIMIT");
        return ledger with { Findings = findings, History = history.ToArray() };
    }

    public static FindingLedger MarkFixClaimed(FindingLedger ledger, string candidateSha256, int iteration)
    {
        Validate(ledger);
        CheckContext(candidateSha256, iteration, "DEVELOP");
        var hash = candidateSha256.ToLowerInvariant();
        var history = ledger.History.ToList();
        var items = ledger.Findings.Select(item =>
        {
            if (item.Status == VerifiedFixed || item.Status == FixClaimed) return item;
            history.Add(new(item.Id, hash, iteration, "DEVELOP", item.Status, FixClaimed, item.Severity,
                "Developer completed a repair attempt. Independent verification is still required."));
            return item with { Status = FixClaimed };
        }).ToArray();
        if (history.Count > MaxHistoryEntries) throw new AgentFailure("FINDING_HISTORY_LIMIT");
        return ledger with { Findings = items, History = history.ToArray() };
    }

    /// <summary>Apply an independent review atomically; a rejected report leaves the input ledger intact.</summary>
    public static FindingLedger Apply(FindingLedger ledger, Review review, string candidateSha256,
        int iteration, string stage)
    {
        Validate(ledger);
        CheckContext(candidateSha256, iteration, stage);
        if (stage == "DEVELOP") throw new AgentFailure("INVALID_FINDING_CONTEXT");
        ValidateReview(review);
        var hash = candidateSha256.ToLowerInvariant();
        var reportHash = ReportHash(review);
        var receipt = (ledger.Receipts ?? []).SingleOrDefault(x =>
            x.Candidate == hash && x.Iteration == iteration && x.Stage == stage);
        if (receipt is not null)
        {
            if (receipt.ReportHash != reportHash) throw new AgentFailure("REVIEW_RECEIPT_CONFLICT");
            return ledger;
        }
        if ((ledger.Receipts ?? []).Any(x => x.Iteration > iteration))
            throw new AgentFailure("REVIEW_ITERATION_REGRESSION");
        if ((ledger.Receipts ?? []).Any(x => x.Iteration == iteration && x.Candidate != hash))
            throw new AgentFailure("REVIEW_CANDIDATE_CONFLICT");
        if (stage == "FINAL_REVIEW" && !(ledger.Receipts ?? []).Any(x =>
                x.Iteration == iteration && x.Candidate == hash && x.Stage == "REVIEW"))
            throw new AgentFailure("FINAL_REVIEW_WITHOUT_REVIEW");

        var items = ledger.Findings.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var history = ledger.History.ToList();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sequence = items.Count == 0 ? 0 : items.Keys.Max(id => int.Parse(id.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture));

        foreach (var finding in review.Findings)
        {
            TrackedFinding? previous = null;
            if (finding.Id.Length != 0)
            {
                if (!items.TryGetValue(finding.Id, out previous)) throw new AgentFailure("UNKNOWN_FINDING_ID");
            }
            else
            {
                var identity = Identity(finding.Path, finding.Title);
                var matches = items.Values.Where(item =>
                    string.Equals(Identity(item.Path, item.Title), identity, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length > 1) throw new AgentFailure("AMBIGUOUS_FINDING_ID");
                previous = matches.SingleOrDefault();
            }
            if (previous is not null && Rank(finding.Severity) > Rank(previous.Severity))
                throw new AgentFailure("REVIEW_SEVERITY_DOWNGRADE");
            var id = previous?.Id ?? "F" + (++sequence).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
            if (!seen.Add(id)) throw new AgentFailure("DUPLICATE_FINDING_ID");
            var count = previous is null || previous.Status == VerifiedFixed ||
                (previous.Severity == "P3" && finding.Severity != "P3") ? 1 :
                previous.UnresolvedIterations + (previous.LastIteration < iteration ? 1 : 0);
            var current = new TrackedFinding(id, finding.Severity, finding.Title, finding.Path, finding.Evidence,
                Open, previous?.FirstCandidate ?? hash, hash, previous?.FirstIteration ?? iteration,
                iteration, count, stage);
            items[id] = current;
            history.Add(new(id, hash, iteration, stage, previous?.Status ?? "", Open, current.Severity, finding.Evidence));
        }
        foreach (var resolution in review.Resolved ?? [])
        {
            if (!items.TryGetValue(resolution.Id, out var previous)) throw new AgentFailure("UNKNOWN_FINDING_ID");
            if (!seen.Add(resolution.Id)) throw new AgentFailure("CONFLICTING_FINDING_RESULT");
            items[previous.Id] = previous with
            {
                Status = VerifiedFixed, Evidence = resolution.Evidence, LastCandidate = hash,
                LastIteration = iteration, UnresolvedIterations = 0, LastStage = stage
            };
            history.Add(new(previous.Id, hash, iteration, stage, previous.Status, VerifiedFixed, previous.Severity, resolution.Evidence));
        }
        // Missing findings remain open. Count the unresolved candidate once even if both regular
        // and final reviews inspect it, or the reviewer accidentally omits it from the new report.
        foreach (var previous in items.Values.ToArray())
        {
            if (seen.Contains(previous.Id) || previous.Status == VerifiedFixed || previous.LastIteration == iteration) continue;
            items[previous.Id] = previous with
            {
                Status = Open, LastCandidate = hash, LastIteration = iteration, LastStage = stage,
                UnresolvedIterations = previous.UnresolvedIterations + 1
            };
            history.Add(new(previous.Id, hash, iteration, stage, previous.Status, Open, previous.Severity,
                "The review did not explicitly verify this finding as fixed. It remains unresolved."));
        }
        if (items.Count > MaxTrackedFindings) throw new AgentFailure("FINDING_COUNT_LIMIT");
        if (history.Count > MaxHistoryEntries) throw new AgentFailure("FINDING_HISTORY_LIMIT");
        var receipts = (ledger.Receipts ?? []).Append(new ReviewReceipt(hash, iteration, stage, reportHash)).ToArray();
        return new(items.Values.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray(), history.ToArray(), receipts);
    }

    public static void ValidateReview(Review review)
    {
        if (review is null || review.Findings is null || review.Findings.Length > CliAgents.MaxFindings ||
            (review.Resolved?.Length ?? 0) > CliAgents.MaxFindings)
            throw new AgentFailure("INVALID_REVIEW_OUTPUT");
        foreach (var finding in review.Findings)
        {
            if (finding is null || finding.Id is null || (finding.Id.Length != 0 && !ValidId(finding.Id)) ||
                finding.Severity is not ("P0" or "P1" or "P2" or "P3") ||
                !ValidText(finding.Title, CliAgents.MaxTitle) || !ValidText(finding.Path, CliAgents.MaxPath) ||
                !ValidText(finding.Evidence, CliAgents.MaxEvidence))
                throw new AgentFailure("INVALID_REVIEW_OUTPUT");
        }
        var resolved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var resolution in review.Resolved ?? [])
        {
            if (resolution is null || resolution.Id is null || !ValidId(resolution.Id) ||
                !ValidText(resolution.Evidence, CliAgents.MaxEvidence) || !resolved.Add(resolution.Id))
                throw new AgentFailure("INVALID_REVIEW_OUTPUT");
        }
        if (!review.Complete && resolved.Count != 0)
            throw new AgentFailure("INCOMPLETE_REVIEW_RESOLUTION");
    }

    public static bool FinalConfirmed(FindingLedger ledger, Review finalReview)
    {
        Validate(ledger);
        ValidateReview(finalReview);
        if (!finalReview.Complete || HasBlockers(ledger) || finalReview.Findings.Any(f => Rank(f.Severity) <= 2)) return false;
        var receipts = ledger.Receipts ?? [];
        var finalReceipt = receipts.LastOrDefault(x => x.Stage == "FINAL_REVIEW");
        if (finalReceipt is null || finalReceipt.Iteration != receipts.Max(x => x.Iteration) ||
            finalReceipt.ReportHash != ReportHash(finalReview)) return false;
        var confirmed = (finalReview.Resolved ?? []).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        return ledger.Findings.Where(item => Rank(item.Severity) <= 2)
            .All(item => item.Status == VerifiedFixed && confirmed.Contains(item.Id));
    }

    public static string DescribeForReview(FindingLedger ledger)
    {
        Validate(ledger);
        return JsonSerializer.Serialize(ledger.Findings.Select(item => new
        {
            id = item.Id, severity = item.Severity, title = item.Title, path = item.Path,
            evidence = item.Evidence, status = item.Status,
            first_candidate = item.FirstCandidate, last_candidate = item.LastCandidate
        }), new JsonSerializerOptions { WriteIndented = true });
    }
}
