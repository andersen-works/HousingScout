using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Lumina.Excel.Sheets;

namespace HousingScout.Game;

/// <summary>住宅街の簡易エーテライト（HousingAethernet）とメインのエーテライトの位置。</summary>
internal sealed record Shard(uint Row, string Name, Vector3 Position);

internal static class HousingNav
{
    /// <summary>走る速さ（m/秒）と、簡易エーテライトでの移動にかかる秒数の目安。</summary>
    public const float RunSpeed = 6.0f;
    public const float AethernetSeconds = 10f;

    /// <summary>テレポで区画まで行くときの秒数の目安（詠唱・ロード・区画移動）。</summary>
    public const float TeleportSeconds = 35f;

    /// <summary>区画移動（エーテライトの「区画を指定して移動」）の秒数の目安（メニュー操作・ロード）。</summary>
    public const float WardChangeSeconds = 15f;

    private static readonly Dictionary<ushort, List<Shard>> ShardCache = new();
    private static readonly Dictionary<ushort, (uint Id, Vector3 Pos)?> MainCache = new();

    public static List<Shard> Shards(ushort territory)
    {
        if (ShardCache.TryGetValue(territory, out var list))
            return list;
        list = new List<Shard>();
        try
        {
            foreach (var h in Plugin.DataManager.GetExcelSheet<HousingAethernet>())
            {
                if (h.TerritoryType.RowId != territory || h.Level.ValueNullable is not { } level)
                    continue;
                var name = h.PlaceName.ValueNullable?.Name.ExtractText();
                list.Add(new Shard(h.RowId, string.IsNullOrEmpty(name) ? h.RowId.ToString() : name, new Vector3(level.X, level.Y, level.Z)));
            }
        }
        catch (System.Exception ex)
        {
            Plugin.Log.Warning(ex, "簡易エーテライトのデータを読めませんでした");
        }

        ShardCache[territory] = list;
        return list;
    }

    /// <summary>住宅街のメインのエーテライト（区画移動のメニューがある方）の位置。</summary>
    public static Vector3? MainAetheryte(ushort territory) => MainAetheryteInfo(territory)?.Pos;

    public static uint MainAetheryteId(ushort territory) => MainAetheryteInfo(territory)?.Id ?? 0;

    private static (uint Id, Vector3 Pos)? MainAetheryteInfo(ushort territory)
    {
        if (MainCache.TryGetValue(territory, out var pos))
            return pos;
        pos = null;
        try
        {
            foreach (var a in Plugin.DataManager.GetExcelSheet<Aetheryte>())
            {
                if (!a.IsAetheryte || a.Territory.RowId != territory || a.Level.Count == 0)
                    continue;
                if (a.Level[0].ValueNullable is not { } level)
                    continue;
                pos = (a.RowId, new Vector3(level.X, level.Y, level.Z));
                break;
            }
        }
        catch (System.Exception ex)
        {
            Plugin.Log.Warning(ex, "エーテライトのデータを読めませんでした");
        }

        MainCache[territory] = pos;
        return pos;
    }

    public static Shard? Nearest(ushort territory, Vector3 point) =>
        Shards(territory).OrderBy(s => Vector3.Distance(s.Position, point)).FirstOrDefault();

    public static float WalkSeconds(Vector3 a, Vector3 b) => Vector3.Distance(a, b) / RunSpeed;
}
