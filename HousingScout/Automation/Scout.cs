using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HousingScout.Data;
using HousingScout.Game;
using Lumina.Excel.Sheets;

namespace HousingScout.Automation;

/// <summary>区画一覧のスイープと、看板の巡回。</summary>
internal sealed class Scout
{
    private readonly Plugin plugin;

    public Scout(Plugin plugin) => this.plugin = plugin;

    private Runner Runner => plugin.Runner;
    private Configuration Config => plugin.Configuration;

    private static string GoToWardText =>
        Plugin.DataManager.GetExcelSheet<Addon>().GetRowOrDefault(6349)?.Text.ToString().Trim() ?? "区画を指定して移動";

    // ------------------------------------------------------------------
    // 区画一覧のスイープ
    // ------------------------------------------------------------------

    /// <summary>
    /// 区画一覧（エーテライトの「区画を指定して移動」）で 1～30 区を順に表示し、空き区画を記録します。
    /// 一覧が開いていなければ、住宅街の近くのエーテライトから開きます。
    /// </summary>
    public IEnumerator Sweep()
    {
        if (!plugin.Observer.WardHookReady)
            throw new InvalidOperationException("区画一覧の読み取りが使えません（パッチで変わった可能性があります）。");

        if (!GameUtil.IsOpen("HousingSelectBlock"))
        {
            if (!Districts.IsResidential(GameUtil.Territory))
                throw new InvalidOperationException("住宅街の中で実行するか、エーテライトの「区画を指定して移動」を開いてから実行してください。");

            yield return GameUtil.WaitFor(() => !GameUtil.Busy, 60, "行動可能になるまでの待機");
            var aetheryte = GameUtil.NearestAetheryte()
                ?? throw new InvalidOperationException("近くにエーテライトが見つかりません。");
            if (GameUtil.Distance(aetheryte.Position) > 6f)
            {
                var reached = false;
                yield return GameUtil.WalkTo(Runner, aetheryte.Position, 3.5f, r => reached = r);
                if (!reached)
                    throw new InvalidOperationException("エーテライトまで移動できませんでした。");
            }

            GameUtil.Interact(aetheryte);
            yield return GameUtil.WaitFor(() => GameUtil.IsOpen("SelectString"), 10, "エーテライトのメニュー");
            yield return GameUtil.Delay(0.3);
            var label = GoToWardText;
            if (!GameUtil.SelectString(label))
            {
                GameUtil.Close("SelectString");
                throw new InvalidOperationException($"メニューに「{label}」が見つかりません。");
            }

            yield return GameUtil.WaitFor(() => GameUtil.IsOpen("HousingSelectBlock"), 10, "区画一覧");
        }

        Runner.OnExit(() => GameUtil.Close("HousingSelectBlock"));
        Runner.Status = "区画一覧をスイープ中";
        yield return GameUtil.Delay(0.5);

        var missed = new List<int>();
        for (var ward = 0; ward < 30; ward++)
        {
            Runner.Status = $"区画一覧をスイープ中（{ward + 1}/30 区）";
            var got = false;
            for (var attempt = 0; attempt < 2 && !got; attempt++)
            {
                var since = DateTime.UtcNow;
                if (!GameUtil.SelectWard(ward))
                    throw new InvalidOperationException("区画一覧が閉じられました。");
                var w = ward;
                yield return GameUtil.WaitSoft(
                    () => plugin.LastWard is { } last && last.Ward == w && last.At >= since,
                    5,
                    r => got = r);
            }

            if (!got)
                missed.Add(ward + 1);
            yield return GameUtil.Delay(0.4);
        }

        GameUtil.Close("HousingSelectBlock");
        var territory = plugin.LastWard?.Territory ?? GameUtil.Territory;
        var open = plugin.Store.Snapshot().Count(p => p.Territory == territory && p.World == GameUtil.CurrentWorld);
        Runner.Report($"{Districts.Name(territory)} のスイープ完了：空き {open} 区画" +
                      (missed.Count > 0 ? $"（取得できなかった区: {string.Join(",", missed)}）" : string.Empty));
    }

    // ------------------------------------------------------------------
    // 看板の巡回
    // ------------------------------------------------------------------

    /// <summary>巡回の対象（今いるワールドの、設定に合う抽選中の空き区画）。</summary>
    public List<PlotRecord> PatrolTargets()
    {
        var world = GameUtil.CurrentWorld;
        var skipAfter = DateTime.UtcNow.AddMinutes(-Math.Max(0, Config.SkipCheckedWithinMinutes));
        return plugin.Store.Snapshot()
            .Where(p => p.World == world)
            .Where(p => Config.PatrolDistricts.Count == 0 || Config.PatrolDistricts.Contains(p.Territory))
            .Where(p => p.PurchaseType != PurchaseType.FirstCome)
            .Where(p => p.Phase != LotteryPhase.Results && p.Phase != LotteryPhase.Unavailable || p.EntriesStale)
            .Where(p => p.TenantType switch
            {
                TenantType.FreeCompany => Config.PatrolFc,
                TenantType.Personal => Config.PatrolPersonal,
                _ => true,
            })
            .Where(p => p.Size switch
            {
                0 => Config.PatrolSmall,
                1 => Config.PatrolMedium,
                _ => Config.PatrolLarge,
            })
            .Where(p => !(p.EntrySource == EntrySource.Placard && p.EntriesSeenUtc >= skipAfter))
            .OrderBy(p => Array.FindIndex(Districts.All, d => d.Territory == p.Territory))
            .ThenBy(p => p.Ward)
            .ThenBy(p => p.Plot >= 30)
            .ThenBy(p => p.Plot)
            .ToList();
    }

    public IEnumerator Patrol()
    {
        if (!plugin.Observer.PlacardHookReady)
            throw new InvalidOperationException("看板の読み取りが使えません（パッチで変わった可能性があります）。");
        if (!Ipc.Loaded("Lifestream") || !Ipc.Loaded("vnavmesh"))
            throw new InvalidOperationException("Lifestream と vnavmesh を有効にしてください。");

        var targets = PatrolTargets();
        if (targets.Count == 0)
        {
            Runner.Report("巡回する区画がありません。先に区画一覧をスイープするか、PaissaDB から読み込んでください。");
            yield break;
        }

        Runner.Report($"{targets.Count} 区画の看板を巡回します。");
        Runner.OnExit(Ipc.AbortLifestream);
        Runner.OnExit(Ipc.StopMoving);

        var done = 0;
        var failed = new List<string>();
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            var label = $"{Districts.Name(target.Territory)} {target.Ward + 1}区{target.Plot + 1}番地";
            Runner.Status = $"巡回中 {i + 1}/{targets.Count}：{label}";

            var ok = false;
            yield return CheckPlacard(target, r => ok = r);
            if (ok)
                done++;
            else
                failed.Add(label);
        }

        var summary = plugin.Store.Snapshot()
            .Where(p => p.World == GameUtil.CurrentWorld && p.EntrySource == EntrySource.Placard && p.Entries != null && !p.EntriesStale)
            .OrderBy(p => p.Entries)
            .Take(5)
            .Select(p => $"{Districts.Name(p.Territory)} {p.Ward + 1}-{p.Plot + 1}（{Districts.SizeName(p.Size)}）{p.Entries}票");
        Runner.Report($"巡回完了：{done}/{targets.Count} 区画を確認。少ない順: {string.Join(" / ", summary)}");
        if (failed.Count > 0)
            Runner.Report($"確認できなかった区画: {string.Join("、", failed)}");
    }

    private IEnumerator CheckPlacard(PlotRecord target, Action<bool> result)
    {
        var district = Districts.Get(target.Territory);
        if (district == null)
        {
            result(false);
            yield break;
        }

        yield return GameUtil.WaitFor(() => !GameUtil.Busy && Plugin.Objects.LocalPlayer != null, 120, "行動可能になるまでの待機");

        var entrance = Ipc.PlotEntrance(target.Territory, target.Plot);
        var sameSide = GameUtil.Territory == target.Territory &&
                       GameUtil.CurrentWard == target.Ward &&
                       GameUtil.InSubdivision == target.Plot >= 30;

        // 同じ区の同じ側にいれば歩くだけ。そうでなければ Lifestream で区画まで移動
        var walked = false;
        if (sameSide && entrance is { } e)
            yield return GameUtil.WalkTo(Runner, e, 3f, r => walked = r);

        if (!walked)
        {
            Ipc.GoToPlot(target.World, district.LifestreamCity, target.Ward + 1, target.Plot + 1);
            var started = false;
            yield return GameUtil.WaitSoft(() => Ipc.LifestreamBusy() || GameUtil.Between, 5, r => started = r);
            yield return GameUtil.WaitFor(
                () => !Ipc.LifestreamBusy() && !GameUtil.Between && Plugin.Objects.LocalPlayer != null,
                300,
                "Lifestream での移動");
            yield return GameUtil.Delay(1.0);
            if (GameUtil.Territory != target.Territory || GameUtil.CurrentWard != target.Ward)
            {
                Runner.Report($"{target.Ward + 1}区{target.Plot + 1}番地へ移動できませんでした。");
                result(false);
                yield break;
            }
        }

        var anchor = entrance ?? Plugin.Objects.LocalPlayer!.Position;
        var placard = GameUtil.FindPlacard(anchor, Config.PlacardName);
        if (placard == null)
        {
            Runner.Report($"{target.Ward + 1}区{target.Plot + 1}番地の看板が見つかりません。");
            result(false);
            yield break;
        }

        var near = false;
        yield return GameUtil.WalkTo(Runner, placard.Position, 2.5f, r => near = r);
        if (!near)
        {
            Runner.Report($"{target.Ward + 1}区{target.Plot + 1}番地の看板まで移動できませんでした。");
            result(false);
            yield break;
        }

        var since = DateTime.UtcNow;
        GameUtil.Interact(placard);
        var got = false;
        yield return GameUtil.WaitSoft(() => plugin.LastPlacard is { } last && last.At >= since, 10, r => got = r);
        yield return GameUtil.Delay(0.5);
        GameUtil.Close("HousingSignBoard");
        GameUtil.Close("SelectString");
        GameUtil.Close("Talk");
        yield return GameUtil.Delay(0.5);

        if (!got)
        {
            Runner.Report($"{target.Ward + 1}区{target.Plot + 1}番地の看板から情報を読めませんでした（看板名: {placard.Name.TextValue}）。");
            result(false);
            yield break;
        }

        var last = plugin.LastPlacard!.Value;
        if (last.Ward != target.Ward || last.Plot != target.Plot)
            Runner.Report($"別の区画の看板でした（{last.Ward + 1}区{last.Plot + 1}番地）。記録はしました。");
        result(last.Ward == target.Ward && last.Plot == target.Plot);
    }
}
