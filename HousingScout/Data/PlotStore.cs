using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HousingScout.Game;
using Newtonsoft.Json;

namespace HousingScout.Data;

public enum EntrySource
{
    None,
    Placard,
    Paissa,
}

/// <summary>空き区画1つ分の記録。区と番地は 0 始まりで持ちます（表示は +1）。</summary>
public sealed class PlotRecord
{
    public ushort World { get; set; }
    public ushort Territory { get; set; }
    public byte Ward { get; set; }
    public byte Plot { get; set; }
    public byte Size { get; set; }
    public uint Price { get; set; }
    public PurchaseType PurchaseType { get; set; }
    public TenantType TenantType { get; set; }

    /// <summary>区画一覧で空きを確認した時刻（UTC）。</summary>
    public DateTime? WardSeenUtc { get; set; }

    public uint? Entries { get; set; }
    public EntrySource EntrySource { get; set; }
    public LotteryPhase Phase { get; set; }
    public DateTime? PhaseEndsUtc { get; set; }

    /// <summary>入札数を確認した時刻（UTC）。PaissaDB の値は時刻が分からないため null。</summary>
    public DateTime? EntriesSeenUtc { get; set; }

    [JsonIgnore]
    public string Key => KeyOf(World, Territory, Ward, Plot);

    public static string KeyOf(ushort world, ushort territory, int ward, int plot) => $"{world}-{territory}-{ward}-{plot}";

    /// <summary>締切を過ぎた受付期間の票数は前回の抽選のもの。</summary>
    [JsonIgnore]
    public bool EntriesStale => PhaseEndsUtc is { } end && end < DateTime.UtcNow && Phase == LotteryPhase.Accepting;
}

internal sealed class PlotStore
{
    private readonly object gate = new();
    private readonly string path;
    private Dictionary<string, PlotRecord> plots = new();

    public PlotStore(string directory)
    {
        path = Path.Combine(directory, "plots.json");
        Load();
    }

    public int Version { get; private set; }

    public List<PlotRecord> Snapshot()
    {
        lock (gate)
            return plots.Values.ToList();
    }

    public PlotRecord? Find(ushort world, ushort territory, int ward, int plot)
    {
        lock (gate)
            return plots.GetValueOrDefault(PlotRecord.KeyOf(world, territory, ward, plot));
    }

    /// <summary>区画一覧を反映します。所有済みになった区画は消し、空き区画を追加・更新します。戻り値は空き区画の数。</summary>
    public int ApplyWard(WardInfo info)
    {
        var open = 0;
        lock (gate)
        {
            for (var i = 0; i < WardInfo.PlotsPerWard; i++)
            {
                var key = PlotRecord.KeyOf(info.World, info.Territory, info.Ward, i);
                if ((info.Flags[i] & HousingFlags.PlotOwned) != 0)
                {
                    plots.Remove(key);
                    continue;
                }

                open++;
                if (!plots.TryGetValue(key, out var record))
                {
                    record = new PlotRecord
                    {
                        World = info.World,
                        Territory = info.Territory,
                        Ward = (byte)info.Ward,
                        Plot = (byte)i,
                    };
                    plots[key] = record;
                }

                record.Size = Districts.Size(info.Territory, i);
                record.Price = info.Prices[i];
                if (info.PurchaseType != PurchaseType.Unavailable)
                    record.PurchaseType = info.PurchaseType;
                if (record.EntrySource != EntrySource.Placard && info.TenantType != TenantType.Unknown)
                    record.TenantType = info.TenantType;
                record.WardSeenUtc = DateTime.UtcNow;
            }

            Changed();
        }

        return open;
    }

    public PlotRecord ApplyPlacard(ushort world, ushort territory, byte ward, byte plot, PlacardInfo info)
    {
        lock (gate)
        {
            var key = PlotRecord.KeyOf(world, territory, ward, plot);
            if (!plots.TryGetValue(key, out var record))
            {
                record = new PlotRecord
                {
                    World = world,
                    Territory = territory,
                    Ward = ward,
                    Plot = plot,
                    Size = Districts.Size(territory, plot),
                };
                plots[key] = record;
            }

            record.PurchaseType = info.PurchaseType;
            if (info.TenantType != TenantType.Unknown)
                record.TenantType = info.TenantType;
            record.Phase = info.Phase;
            record.PhaseEndsUtc = info.PhaseEndsAt == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(info.PhaseEndsAt).UtcDateTime;
            record.Entries = info.PurchaseType == PurchaseType.Lottery ? info.EntryCount : null;
            record.EntrySource = EntrySource.Placard;
            record.EntriesSeenUtc = DateTime.UtcNow;
            Changed();
            return record;
        }
    }

    /// <summary>PaissaDB の空き区画を取り込みます。自分で確認した情報の方が新しければそちらを残します。</summary>
    public void ApplyPaissa(ushort world, ushort territory, IReadOnlyList<PaissaPlot> openPlots)
    {
        lock (gate)
        {
            foreach (var p in openPlots)
            {
                var key = PlotRecord.KeyOf(world, territory, p.ward_number, p.plot_number);
                var updated = DateTimeOffset.FromUnixTimeMilliseconds((long)(p.last_updated_time * 1000)).UtcDateTime;
                if (!plots.TryGetValue(key, out var record))
                {
                    record = new PlotRecord
                    {
                        World = world,
                        Territory = territory,
                        Ward = (byte)p.ward_number,
                        Plot = (byte)p.plot_number,
                    };
                    plots[key] = record;
                }

                if (record.WardSeenUtc == null || record.WardSeenUtc < updated)
                {
                    record.WardSeenUtc = updated;
                    record.Price = p.price;
                }

                record.Size = (byte)p.size;
                if (record.EntrySource != EntrySource.Placard)
                {
                    // purchase_system: 1=抽選, 2=FC可, 4=個人可
                    record.PurchaseType = (p.purchase_system & 1) != 0 ? PurchaseType.Lottery : PurchaseType.FirstCome;
                    record.TenantType = (p.purchase_system & 6) switch
                    {
                        2 => TenantType.FreeCompany,
                        4 => TenantType.Personal,
                        _ => TenantType.Unknown,
                    };
                    record.Entries = p.lotto_entries;
                    record.EntrySource = p.lotto_entries == null ? EntrySource.None : EntrySource.Paissa;
                    record.Phase = (LotteryPhase)(p.lotto_phase ?? 0);
                    record.PhaseEndsUtc = p.lotto_phase_until is { } until and > 0
                        ? DateTimeOffset.FromUnixTimeSeconds(until).UtcDateTime
                        : null;
                }
            }

            Changed();
        }
    }

    /// <summary>この時刻より前にしか確認していない記録（前の回の記録）を消します。消した数を返します。</summary>
    public int PruneBefore(DateTime utc)
    {
        lock (gate)
        {
            var old = plots.Values
                .Where(p => (p.WardSeenUtc ?? DateTime.MinValue) < utc && (p.EntriesSeenUtc ?? DateTime.MinValue) < utc)
                .Select(p => p.Key)
                .ToList();
            if (old.Count == 0)
                return 0;
            foreach (var key in old)
                plots.Remove(key);
            Changed();
            return old.Count;
        }
    }

    public void Remove(PlotRecord record)
    {
        lock (gate)
        {
            plots.Remove(record.Key);
            Changed();
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            plots.Clear();
            Changed();
        }
    }

    private void Changed()
    {
        Version++;
        try
        {
            File.WriteAllText(path, JsonConvert.SerializeObject(plots.Values.ToList(), Formatting.Indented));
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "plots.json の保存に失敗");
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(path))
                return;
            var list = JsonConvert.DeserializeObject<List<PlotRecord>>(File.ReadAllText(path)) ?? new();
            plots = list.ToDictionary(p => p.Key);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "plots.json の読み込みに失敗");
        }
    }
}
