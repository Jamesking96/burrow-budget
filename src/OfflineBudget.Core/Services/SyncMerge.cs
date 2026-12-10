using System.Security.Cryptography;
using System.Text.Json;
using OfflineBudget.Core.Models;

namespace OfflineBudget.Core.Services;

public sealed class MergeReport
{
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Removed { get; set; }
    public bool SettingsUpdated { get; set; }
    public bool NothingChanged => Added == 0 && Updated == 0 && Removed == 0 && !SettingsUpdated;

    public override string ToString() => NothingChanged
        ? "Already in sync. Nothing needed changing."
        : $"{Added} added, {Updated} updated, {Removed} removed{(SettingsUpdated ? ", settings updated" : "")}.";
}

public sealed class DifferentBudgetException : Exception
{
    public DifferentBudgetException() : base("These are two different budgets (they were created separately), so they can't be merged. " +
                                             "To start syncing, copy one device's budget to the other with \"Open a budget file\" first.") { }
}

/// <summary>
/// Offline sync by merging two copies of the same budget.
///
/// Every save calls <see cref="StampChanges"/>, which compares each record with a content hash from
/// the previous save: new or edited records get Modified = now, and records that disappeared get a
/// tombstone. <see cref="Merge"/> then combines two copies record by record: the newer edit wins,
/// and deletions win over older edits. Merging A into B and then B back into A leaves both identical.
/// </summary>
public static class SyncMerge
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private static readonly TimeSpan TombstoneLifetime = TimeSpan.FromDays(730);

    public static IEnumerable<ISyncRecord> AllRecords(BudgetData d)
    {
        yield return d.Settings;
        foreach (var x in d.Accounts) yield return x;
        foreach (var x in d.Groups) yield return x;
        foreach (var x in d.Categories) yield return x;
        foreach (var x in d.Transactions) yield return x;
        foreach (var x in d.Assignments) yield return x;
        foreach (var x in d.Bills) yield return x;
        foreach (var x in d.Goals) yield return x;
        foreach (var x in d.Rules) yield return x;
        foreach (var x in d.CsvMappings) yield return x;
    }

    /// <summary>Hash of a record's content, ignoring its Modified stamp.</summary>
    public static string Hash(ISyncRecord r)
    {
        var saved = r.Modified;
        r.Modified = default;
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(r, r.GetType(), Json);
            return Convert.ToHexString(SHA256.HashData(bytes))[..24];
        }
        finally { r.Modified = saved; }
    }

    /// <summary>Called before every save: stamps changed records and records deletions.</summary>
    public static void StampChanges(BudgetData d, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        var seen = new HashSet<string>();
        var tombs = d.Tombstones.ToDictionary(t => t.Key, t => t);
        foreach (var r in AllRecords(d))
        {
            var key = r.SyncKey;
            if (!seen.Add(key)) continue; // duplicate keys shouldn't happen; ignore extras
            var h = Hash(r);
            if (!d.SyncHashes.TryGetValue(key, out var old) || old != h)
            {
                r.Modified = now;
                d.SyncHashes[key] = h;
                tombs.Remove(key);
            }
        }
        foreach (var key in d.SyncHashes.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            d.SyncHashes.Remove(key);
            tombs[key] = new Tombstone { Key = key, DeletedUtc = now };
        }
        d.Tombstones = tombs.Values.Where(t => now - t.DeletedUtc < TombstoneLifetime).ToList();
    }

    /// <summary>Recomputes hashes after a merge without touching Modified stamps.</summary>
    public static void RebaseHashes(BudgetData d)
    {
        d.SyncHashes = new Dictionary<string, string>();
        foreach (var r in AllRecords(d)) d.SyncHashes[r.SyncKey] = Hash(r);
    }

    public static bool SameBudget(BudgetData a, BudgetData b) =>
        a.BudgetId == Guid.Empty || b.BudgetId == Guid.Empty || a.BudgetId == b.BudgetId;

    /// <summary>
    /// Merges <paramref name="theirs"/> into <paramref name="mine"/> (mine is modified).
    /// Both copies should have been saved (stamped) before merging.
    /// </summary>
    public static MergeReport Merge(BudgetData mine, BudgetData theirs)
    {
        if (!SameBudget(mine, theirs)) throw new DifferentBudgetException();
        if (mine.BudgetId == Guid.Empty) mine.BudgetId = theirs.BudgetId != Guid.Empty ? theirs.BudgetId : Guid.NewGuid();

        var report = new MergeReport();
        var myTombs = mine.Tombstones.ToDictionary(t => t.Key, t => t.DeletedUtc);
        var theirTombs = theirs.Tombstones.ToDictionary(t => t.Key, t => t.DeletedUtc);

        if (theirs.Settings.Modified > mine.Settings.Modified && Hash(theirs.Settings) != Hash(mine.Settings))
        {
            mine.Settings = theirs.Settings;
            report.SettingsUpdated = true;
        }

        MergeList(mine.Accounts, theirs.Accounts, myTombs, theirTombs, report);
        MergeList(mine.Groups, theirs.Groups, myTombs, theirTombs, report);
        MergeList(mine.Categories, theirs.Categories, myTombs, theirTombs, report);
        MergeList(mine.Transactions, theirs.Transactions, myTombs, theirTombs, report);
        MergeList(mine.Assignments, theirs.Assignments, myTombs, theirTombs, report);
        MergeList(mine.Bills, theirs.Bills, myTombs, theirTombs, report);
        MergeList(mine.Goals, theirs.Goals, myTombs, theirTombs, report);
        MergeList(mine.Rules, theirs.Rules, myTombs, theirTombs, report);
        MergeList(mine.CsvMappings, theirs.CsvMappings, myTombs, theirTombs, report);

        // Combine tombstones, dropping any that a newer record has overridden.
        var live = AllRecords(mine).ToDictionary(r => r.SyncKey, r => r.Modified);
        var allTombs = new Dictionary<string, DateTime>(myTombs);
        foreach (var (k, t) in theirTombs)
            if (!allTombs.TryGetValue(k, out var cur) || t > cur) allTombs[k] = t;
        mine.Tombstones = allTombs
            .Where(kv => !live.TryGetValue(kv.Key, out var m) || m < kv.Value)
            .Select(kv => new Tombstone { Key = kv.Key, DeletedUtc = kv.Value })
            .ToList();

        RebaseHashes(mine);
        return report;
    }

    private static void MergeList<T>(List<T> mine, List<T> theirs, Dictionary<string, DateTime> myTombs,
        Dictionary<string, DateTime> theirTombs, MergeReport report) where T : class, ISyncRecord
    {
        var mineByKey = new Dictionary<string, T>();
        foreach (var r in mine) mineByKey.TryAdd(r.SyncKey, r);
        var theirsByKey = new Dictionary<string, T>();
        foreach (var r in theirs) theirsByKey.TryAdd(r.SyncKey, r);

        var result = new List<T>();
        foreach (var r in mine)
        {
            var key = r.SyncKey;
            if (theirsByKey.TryGetValue(key, out var t))
            {
                if (t.Modified > r.Modified && Hash(t) != Hash(r)) { result.Add(t); report.Updated++; }
                else result.Add(r);
            }
            else if (theirTombs.TryGetValue(key, out var deleted) && deleted >= r.Modified)
            {
                report.Removed++; // deleted on the other device after our last edit
            }
            else result.Add(r);
        }
        foreach (var t in theirs)
        {
            var key = t.SyncKey;
            if (mineByKey.ContainsKey(key)) continue;
            if (myTombs.TryGetValue(key, out var deleted) && deleted >= t.Modified) continue; // we deleted it
            result.Add(t);
            report.Added++;
        }
        mine.Clear();
        mine.AddRange(result);
    }
}
