using System;
using System.Collections;
using System.Numerics;
using ECommons.Automation.UIInput;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Component.GUI;
using HousingScout.Game;

namespace HousingScout.Automation;

/// <summary>
/// 住宅街の中での移動。同じ区なら簡易エーテライト／徒歩、同じ地区の別の区ならエーテライトの区画移動を使い、
/// テレポの方が早そうなときだけ Lifestream（テレポ）に任せます。
/// </summary>
internal sealed partial class Scout
{
    private static Vector3 PlayerPos => Plugin.Objects.LocalPlayer?.Position ?? Vector3.Zero;

    /// <summary>簡易エーテライトを使った場合の秒数の見積もり（使えなければ null）。</summary>
    private static (float Seconds, Shard From, Shard To)? ShardRoute(ushort territory, Vector3 from, Vector3 to)
    {
        var s1 = HousingNav.Nearest(territory, from);
        var s2 = HousingNav.Nearest(territory, to);
        if (s1 == null || s2 == null || s1.Row == s2.Row)
            return null;
        var seconds = HousingNav.WalkSeconds(from, s1.Position) + HousingNav.AethernetSeconds + HousingNav.WalkSeconds(s2.Position, to);
        return (seconds, s1, s2);
    }

    /// <summary>同じ区の中で、歩きと簡易エーテライトのうち早い方で target まで移動します。</summary>
    private IEnumerator MoveWithinWard(ushort territory, Vector3 target, bool sameSide, float range, Action<bool> result)
    {
        var direct = sameSide ? HousingNav.WalkSeconds(PlayerPos, target) : float.MaxValue;
        var shard = ShardRoute(territory, PlayerPos, target);

        if (shard is { } route && route.Seconds + 3f < direct)
        {
            Runner.Status += $"（簡易エーテライト: {route.To.Name}）";
            yield return GameUtil.WaitFor(() => !GameUtil.Busy && !Ipc.LifestreamBusy(), 60, "行動可能になるまでの待機");
            if (Ipc.HousingAethernetTeleport(route.To.Row))
            {
                // Lifestream が簡易エーテライトまで近づいて移動する
                var moved = false;
                yield return GameUtil.WaitSoft(() => GameUtil.Between, 60, r => moved = r);
                yield return GameUtil.WaitFor(
                    () => !GameUtil.Between && !Ipc.LifestreamBusy() && Plugin.Objects.LocalPlayer != null,
                    90,
                    "簡易エーテライトでの移動");
                yield return GameUtil.Delay(1.0);
                if (!moved)
                    Plugin.Log.Information("簡易エーテライトで移動できなかったため歩きます");
            }
        }

        var arrived = false;
        yield return GameUtil.WalkTo(Runner, target, range, r => arrived = r, 120);
        result(arrived);
    }

    /// <summary>
    /// 同じ地区の別の区へ、メインのエーテライトの「区画を指定して移動」で移ります。
    /// エーテライトまで遠すぎてテレポの方が早そうなら false を返して何もしません。
    /// </summary>
    private IEnumerator ChangeWard(ushort territory, int ward0, Action<bool> result)
    {
        var main = HousingNav.MainAetheryte(territory);
        if (main == null)
        {
            result(false);
            yield break;
        }

        var walk = GameUtil.InSubdivision ? float.MaxValue : HousingNav.WalkSeconds(PlayerPos, main.Value);
        var shard = ShardRoute(territory, PlayerPos, main.Value);
        var toMain = Math.Min(walk, shard?.Seconds ?? float.MaxValue);
        if (toMain + HousingNav.WardChangeSeconds > HousingNav.TeleportSeconds)
        {
            Plugin.Log.Information($"区画移動よりテレポが早そう（エーテライトまで約{toMain:0}秒）");
            result(false);
            yield break;
        }

        // メインのエーテライトの近くまで
        var near = false;
        yield return MoveWithinWard(territory, main.Value, !GameUtil.InSubdivision, 3.5f, r => near = r);
        if (GameUtil.Distance(main.Value) > 8f)
        {
            result(false);
            yield break;
        }

        // 区画一覧を開いて区を選び、移動
        yield return OpenWardListHere(HousingNav.MainAetheryteId(territory));
        yield return GameUtil.Delay(0.5);
        GameUtil.SelectWard(ward0);
        yield return GameUtil.Delay(1.0);
        if (!ClickGoToWard())
        {
            GameUtil.Close("HousingSelectBlock");
            result(false);
            yield break;
        }

        var confirmed = false;
        yield return GameUtil.WaitSoft(ConfirmYesno, 10, r => confirmed = r);
        yield return GameUtil.WaitSoft(() => GameUtil.Between, 15, _ => { });
        yield return GameUtil.WaitFor(
            () => !GameUtil.Between && Plugin.Objects.LocalPlayer != null && GameUtil.CurrentWard >= 0,
            90,
            "区画移動");
        yield return GameUtil.WaitFor(() => !GameUtil.Busy, 30, "区画移動後の待機");
        yield return GameUtil.Delay(1.0);
        result(GameUtil.CurrentWard == ward0);
    }

    private static unsafe bool ClickGoToWard()
    {
        if (!GameUtil.TryAddon("HousingSelectBlock", out var addon))
            return false;
        var button = addon->GetComponentButtonById(34);
        if (button == null || !button->IsEnabled)
            return false;
        button->ClickAddonButton(addon);
        return true;
    }

    private static unsafe bool ConfirmYesno()
    {
        if (GameUtil.Between)
            return true;
        if (!GameUtil.TryAddon("SelectYesno", out var addon))
            return false;
        new AddonMaster.SelectYesno(addon).Yes();
        return true;
    }
}
