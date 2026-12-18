using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using HousingScout.Data;
using HousingScout.Game;
using ECommons.ExcelServices.Sheets;
using Lumina.Excel.Sheets;

namespace HousingScout.Automation;

/// <summary>区画一覧のスイープと、看板の巡回。</summary>
internal sealed partial class Scout
{
    private readonly Plugin plugin;

    public Scout(Plugin plugin) => this.plugin = plugin;

    private Runner Runner => plugin.Runner;
    private Configuration Config => plugin.Configuration;

    private static string GoToWardText =>
        Plugin.DataManager.GetExcelSheet<Addon>().GetRowOrDefault(6349)?.Text.ExtractText().Trim() is { Length: > 0 } t
            ? t
            : "区画を指定して移動";

    /// <summary>エーテライトのメニューの「住宅街へ移動」。</summary>
    private static string[] ResidentialDistrictTexts
    {
        get
        {
            var list = new List<string>();
            try
            {
                var row = Plugin.DataManager.GetExcelSheet<QuestDialogueText>(name: "transport/Aetheryte")?.GetRowOrDefault(2);
                if (row?.Value.ExtractText().Trim() is { Length: > 0 } text)
                    list.Add(text);
            }
            catch (Exception ex)
            {
                Plugin.Log.Debug(ex, "transport/Aetheryte");
            }

            list.AddRange(["住宅街", "Residential District"]);
            return list.ToArray();
        }
    }

    // ------------------------------------------------------------------
    // 区画一覧のスイープ
    // ------------------------------------------------------------------

    /// <summary>
    /// 今いる場所で区画一覧を開いてスイープします。一覧が開いていなければ、住宅街の中の近くのエーテライトから開きます。
    /// </summary>
    public IEnumerator Sweep()
    {
        CheckWardHook();
        if (!GameUtil.IsOpen("HousingSelectBlock"))
        {
            if (!Districts.IsResidential(GameUtil.Territory))
                throw new InvalidOperationException("住宅街の中で実行するか、「全地区をスイープ」を使ってください。");
            yield return OpenWardListHere();
        }

        yield return SweepWards();
    }

    /// <summary>選んだ地区を順に、各国のエーテライトへテレポして区画一覧を開き、スイープします。</summary>
    public IEnumerator SweepAll()
    {
        CheckWardHook();
        if (!Ipc.Loaded("Lifestream") || !Ipc.Loaded("vnavmesh"))
            throw new InvalidOperationException("Lifestream と vnavmesh を有効にしてください。");

        var districts = Districts.All
            .Where(d => Config.SweepDistricts.Count == 0 || Config.SweepDistricts.Contains(d.Territory))
            .ToList();
        // 今いる地区（またはその国）から始めると移動が減る
        districts = districts
            .OrderBy(d => d.Territory == GameUtil.Territory || CityTerritory(d) == GameUtil.Territory ? 0 : 1)
            .ToList();

        Runner.Report($"{districts.Count} 地区をスイープします。");
        foreach (var district in districts)
        {
            Runner.Status = $"{Districts.Name(district.Territory)} へ移動中";
            if (GameUtil.Territory == district.Territory)
            {
                yield return OpenWardListHere();
            }
            else
            {
                yield return TravelToCity(district);
                yield return OpenWardListHere((uint)district.LifestreamCity);
            }

            yield return SweepWards();
            yield return GameUtil.Delay(1.0);
        }

        Runner.Report("全地区のスイープが終わりました。");
    }

    private void CheckWardHook()
    {
        if (!plugin.Observer.WardHookReady)
            throw new InvalidOperationException("区画一覧の読み取りが使えません（パッチで変わった可能性があります）。");
    }

    /// <summary>地区に対応する国のエーテライト（Lifestream の値はエーテライトの行IDと同じ）があるエリア。</summary>
    private static ushort CityTerritory(District district) =>
        (ushort)(Plugin.DataManager.GetExcelSheet<Aetheryte>().GetRowOrDefault((uint)district.LifestreamCity)?.Territory.RowId ?? 0);

    private IEnumerator TravelToCity(District district)
    {
        var city = CityTerritory(district);
        if (city == 0)
            throw new InvalidOperationException($"{Districts.Name(district.Territory)} のエーテライトが見つかりません。");
        if (GameUtil.Territory == city)
            yield break;

        yield return GameUtil.WaitFor(() => !GameUtil.Busy && !Ipc.LifestreamBusy(), 120, "行動可能になるまでの待機");
        Runner.OnExit(Ipc.AbortLifestream);
        if (!Ipc.Teleport((uint)district.LifestreamCity))
            throw new InvalidOperationException("テレポできませんでした（ギル不足など）。");
        yield return GameUtil.WaitFor(
            () => GameUtil.Territory == city && !GameUtil.Between && Plugin.Objects.LocalPlayer != null,
            90,
            "テレポ");
        yield return GameUtil.WaitFor(() => !GameUtil.Busy, 30, "テレポ後の待機");
        yield return GameUtil.Delay(1.5);
    }

    /// <summary>近くのエーテライトを調べ、「住宅街へ移動」→「区画を指定して移動」で区画一覧を開きます。</summary>
    private IEnumerator OpenWardListHere(uint preferredAetheryte = 0)
    {
        if (GameUtil.IsOpen("HousingSelectBlock"))
            yield break;

        yield return GameUtil.WaitFor(() => !GameUtil.Busy, 60, "行動可能になるまでの待機");
        var aetheryte = GameUtil.NearestAetheryte(preferredAetheryte, Districts.IsResidential(GameUtil.Territory) ? HousingNav.MainAetheryte(GameUtil.Territory) : null)
            ?? throw new InvalidOperationException("近くにエーテライトが見つかりません。");
        // 調べられる距離は、住宅街のエーテライトが約4.6、国のエーテライトが約11
        var inResidential = Districts.IsResidential(GameUtil.Territory);
        // （クガネのように台の上にあるものは近くまで歩けないので、届く距離ならその場で調べる）
        var maxDistance = inResidential ? 4.4f : 10.5f;
        if (GameUtil.Distance(aetheryte.Position) > maxDistance)
        {
            yield return GameUtil.WalkTo(Runner, aetheryte.Position, inResidential ? 2.5f : 6f, _ => { }, 60);
            if (GameUtil.Distance(aetheryte.Position) > maxDistance + 0.5f)
                throw new InvalidOperationException($"エーテライトまで移動できませんでした（残り {GameUtil.Distance(aetheryte.Position):0.0}m）。");
        }

        if (GameUtil.Mounted)
        {
            GameUtil.Dismount();
            yield return GameUtil.WaitFor(() => !GameUtil.Mounted, 10, "マウントから降りる");
            yield return GameUtil.Delay(0.5);
        }

        var goToWard = GoToWardText;
        var residential = ResidentialDistrictTexts;
        var until = DateTime.UtcNow.AddSeconds(20);
        var nextClick = DateTime.MinValue;
        var nextInteract = DateTime.MinValue;
        var interacts = 0;
        while (!GameUtil.IsOpen("HousingSelectBlock"))
        {
            if (DateTime.UtcNow > until)
            {
                GameUtil.Close("SelectString");
                throw new InvalidOperationException(interacts > 0 && !GameUtil.IsOpen("SelectString")
                    ? $"エーテライトを調べられませんでした（距離 {GameUtil.Distance(aetheryte.Position):0.0}m、名前 {aetheryte.Name.TextValue}）。"
                    : $"エーテライトのメニューから「{goToWard}」を開けませんでした。");
            }

            // メニューがまだ出ていなければ、ターゲットしてから調べる（1.5秒ごとに再試行）
            if (!GameUtil.IsOpen("SelectString") && !GameUtil.Busy && DateTime.UtcNow >= nextInteract && interacts < 5)
            {
                Plugin.Targets.Target = aetheryte;
                GameUtil.Interact(aetheryte);
                interacts++;
                nextInteract = DateTime.UtcNow.AddSeconds(1.5);
            }

            if (DateTime.UtcNow >= nextClick && GameUtil.IsOpen("SelectString"))
            {
                // 「区画を指定して移動」があれば選び、無ければ「住宅街へ移動」を選ぶ
                if (GameUtil.SelectString(goToWard) || residential.Any(GameUtil.SelectString))
                    nextClick = DateTime.UtcNow.AddSeconds(1.0);
            }

            yield return null;
        }
    }

    /// <summary>開いている区画一覧で 1～30 区を順に表示し、空き区画を記録します。</summary>
    private IEnumerator SweepWards()
    {
        Runner.OnExit(() => GameUtil.Close("HousingSelectBlock"));
        yield return GameUtil.Delay(0.5);

        var missed = new List<int>();
        ushort territory = 0;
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

            if (got)
                territory = plugin.LastWard!.Value.Territory;
            else
                missed.Add(ward + 1);
            yield return GameUtil.Delay(0.4);
        }

        GameUtil.Close("HousingSelectBlock");
        yield return GameUtil.WaitFor(() => !GameUtil.IsOpen("HousingSelectBlock"), 5, "区画一覧を閉じる");
        var world = GameUtil.CurrentWorld;
        var open = plugin.Store.Snapshot().Count(p => p.Territory == territory && p.World == world);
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
        // 同じワールド・同じ地区なら、テレポせずに区画移動・簡易エーテライト・徒歩で移動する
        var walked = false;
        var sameArea = entrance != null && GameUtil.Territory == target.Territory && GameUtil.CurrentWorld == target.World;
        if (sameArea && GameUtil.CurrentWard != target.Ward)
            yield return ChangeWard(target.Territory, target.Ward, _ => { });
        if (sameArea && GameUtil.Territory == target.Territory && GameUtil.CurrentWard == target.Ward)
        {
            var sameSide = GameUtil.InSubdivision == target.Plot >= 30;
            yield return MoveWithinWard(target.Territory, entrance!.Value, sameSide, 3f, r => walked = r);
        }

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

        // 看板の前は階段や柵で塞がっていることがあるので、道側（区画の入口の方向）から近づく。
        // 進めなくなったら止まり、届く距離ならそこから調べる。だめなら看板そのものへ向かって再挑戦
        var approaches = new List<(Vector3 Point, float Range)>();
        if (entrance is { } ent)
        {
            var dir = new Vector3(ent.X - placard.Position.X, 0, ent.Z - placard.Position.Z);
            if (dir.LengthSquared() > 0.01f)
                approaches.Add((placard.Position + Vector3.Normalize(dir) * 2.0f, 1.0f));
        }

        approaches.Add((placard.Position, 2.0f));

        var got = false;
        foreach (var (point, range) in approaches)
        {
            yield return GameUtil.WalkTo(Runner, point, range, _ => { }, 45);
            if (GameUtil.Distance(placard.Position) > 6f)
                continue;

            var since = DateTime.UtcNow;
            Plugin.Targets.Target = placard;
            GameUtil.Interact(placard);
            yield return GameUtil.WaitSoft(() => plugin.LastPlacard is { } last && last.At >= since, 5, r => got = r);
            if (got)
                break;
            GameUtil.Close("SelectString");
            GameUtil.Close("Talk");
        }

        if (!got && GameUtil.Distance(placard.Position) > 6f)
        {
            Runner.Report($"{target.Ward + 1}区{target.Plot + 1}番地の看板まで移動できませんでした（残り {GameUtil.Distance(placard.Position):0.0}m）。");
            result(false);
            yield break;
        }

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
