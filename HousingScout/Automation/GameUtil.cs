using System;
using System.Collections;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using ECommons;
using ECommons.UIHelpers.AddonMasterImplementations;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace HousingScout.Automation;

/// <summary>ゲーム内の基本操作。</summary>
internal static class GameUtil
{
    public static bool Between =>
        Plugin.Condition[ConditionFlag.BetweenAreas] || Plugin.Condition[ConditionFlag.BetweenAreas51];

    public static bool Busy =>
        Between ||
        Plugin.Condition[ConditionFlag.Occupied] ||
        Plugin.Condition[ConditionFlag.OccupiedInQuestEvent] ||
        Plugin.Condition[ConditionFlag.OccupiedInEvent] ||
        Plugin.Condition[ConditionFlag.Casting] ||
        Plugin.Condition[ConditionFlag.InCombat];

    public static bool Mounted => Plugin.Condition[ConditionFlag.Mounted];

    /// <summary>マウントから降ります（一般アクション「降りる」）。</summary>
    public static unsafe void Dismount() =>
        ActionManager.Instance()->UseAction(ActionType.GeneralAction, 23);

    public static uint CurrentWorld => Plugin.Objects.LocalPlayer?.CurrentWorld.RowId ?? 0;

    public static ushort Territory => (ushort)Plugin.ClientState.TerritoryType;

    /// <summary>今いる区（0 始まり）。住宅街の外なら -1。</summary>
    public static unsafe int CurrentWard
    {
        get
        {
            var manager = HousingManager.Instance();
            return manager == null ? -1 : manager->GetCurrentWard();
        }
    }

    /// <summary>今いる側が拡張区画（番地31～60）なら true。</summary>
    public static unsafe bool InSubdivision
    {
        get
        {
            var manager = HousingManager.Instance();
            return manager != null && manager->GetCurrentDivision() == 2;
        }
    }

    public static IEnumerator Delay(double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
            yield return null;
    }

    public static IEnumerator WaitFor(Func<bool> condition, double timeoutSeconds, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition())
        {
            if (DateTime.UtcNow > until)
                throw new TimeoutException($"{what} がタイムアウトしました。");
            yield return null;
        }
    }

    /// <summary>条件が成立するまで待ち、成立したかどうかを結果に入れます（時間切れでも止めません）。</summary>
    public static IEnumerator WaitSoft(Func<bool> condition, double timeoutSeconds, Action<bool> result)
    {
        var until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition())
        {
            if (DateTime.UtcNow > until)
            {
                result(false);
                yield break;
            }

            yield return null;
        }

        result(true);
    }

    public static float Distance(Vector3 point) =>
        Plugin.Objects.LocalPlayer is { } player ? Vector3.Distance(player.Position, point) : float.MaxValue;

    /// <summary>vnavmesh で近くまで歩きます。届かなければ false。</summary>
    public static IEnumerator WalkTo(Runner runner, Vector3 destination, float range, Action<bool> result, double timeoutSeconds = 90)
    {
        runner.OnExit(Ipc.StopMoving);
        if (Distance(destination) <= range + 0.5f)
        {
            result(true);
            yield break;
        }

        yield return WaitFor(() => Ipc.NavReady() && !Busy, 300, "ナビメッシュの準備");
        if (!Ipc.MoveCloseTo(destination, range))
        {
            result(false);
            yield break;
        }

        // 段差・柵などで進めなくなったら（2.5秒で0.4m未満しか動かない）止める。全体でも timeout 秒まで
        yield return Delay(0.5);
        var until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var checkAt = DateTime.UtcNow.AddSeconds(2.5);
        var lastPos = Plugin.Objects.LocalPlayer?.Position ?? Vector3.Zero;
        while (Ipc.Moving())
        {
            if (DateTime.UtcNow > until)
            {
                Plugin.Log.Information($"移動を打ち切り（時間切れ、残り {Distance(destination):0.0}m）");
                break;
            }

            if (DateTime.UtcNow >= checkAt)
            {
                var pos = Plugin.Objects.LocalPlayer?.Position ?? lastPos;
                if (Vector3.Distance(pos, lastPos) < 0.4f)
                {
                    Plugin.Log.Information($"移動を打ち切り（進めない、残り {Distance(destination):0.0}m）");
                    break;
                }

                lastPos = pos;
                checkAt = DateTime.UtcNow.AddSeconds(2.5);
            }

            yield return null;
        }

        Ipc.StopMoving();
        yield return Delay(0.3);
        result(Distance(destination) <= range + 3f);
    }

    /// <summary>近くのエーテライト。国ではエーテライト本体（行IDが一致するもの）を優先します。</summary>
    public static IGameObject? NearestAetheryte(uint preferredId = 0, Vector3? preferredPosition = null)
    {
        var candidates = Plugin.Objects
            .Where(o => o.ObjectKind == ObjectKind.Aetheryte && o.IsTargetable)
            .OrderBy(o => Distance(o.Position))
            .ToList();
        return candidates.FirstOrDefault(o => preferredId != 0 && o.BaseId == preferredId)
               ?? (preferredPosition is { } p
                   ? candidates.Where(o => Vector3.Distance(o.Position, p) < 15f).OrderBy(o => Vector3.Distance(o.Position, p)).FirstOrDefault()
                   : null)
               ?? candidates.FirstOrDefault();
    }

    /// <summary>anchor の近くにある看板（イベントオブジェクト）。</summary>
    public static IGameObject? FindPlacard(Vector3 anchor, string nameFilter, float radius = 20f) => Plugin.Objects
        .Where(o => o.ObjectKind == ObjectKind.EventObj && o.IsTargetable)
        .Where(o => string.IsNullOrWhiteSpace(nameFilter) || o.Name.TextValue.Contains(nameFilter.Trim(), StringComparison.Ordinal))
        .Where(o => Vector3.Distance(o.Position, anchor) <= radius)
        .OrderBy(o => Vector3.Distance(o.Position, anchor))
        .FirstOrDefault();

    public static unsafe void Interact(IGameObject target) =>
        TargetSystem.Instance()->InteractWithObject((GameObjectStruct*)target.Address, false);

    public static unsafe bool TryAddon(string name, out AtkUnitBase* addon) =>
        GenericHelpers.TryGetAddonByName(name, out addon) && GenericHelpers.IsAddonReady(addon);

    public static unsafe bool IsOpen(string name) => TryAddon(name, out _);

    public static unsafe void Close(string name)
    {
        if (TryAddon(name, out var addon))
            addon->Close(true);
    }

    /// <summary>SelectString で、文字列を含む項目を選びます。</summary>
    public static unsafe bool SelectString(string text)
    {
        if (!TryAddon("SelectString", out var addon))
            return false;
        foreach (var entry in new AddonMaster.SelectString(addon).Entries)
        {
            if (!entry.Text.Contains(text, StringComparison.Ordinal))
                continue;
            entry.Select();
            return true;
        }

        return false;
    }

    /// <summary>区画一覧（HousingSelectBlock）で区を選びます（0 始まり）。</summary>
    public static unsafe bool SelectWard(int ward0)
    {
        if (!TryAddon("HousingSelectBlock", out var addon))
            return false;
        ECommons.Automation.Callback.Fire(addon, true, 1, ward0);
        return true;
    }
}
