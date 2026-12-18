using System.Collections.Generic;
using System.Linq;
using Lumina.Excel.Sheets;

namespace HousingScout.Game;

internal sealed record District(ushort Territory, uint LandSetRow, int LifestreamCity, string Fallback);

internal static class Districts
{
    // LifestreamCity は Lifestream の ResidentialAetheryteKind の値
    public static readonly District[] All =
    [
        new(339, 0, 8, "ミスト・ヴィレッジ"),
        new(340, 1, 2, "ラベンダーベッド"),
        new(341, 2, 9, "ゴブレットビュート"),
        new(641, 3, 111, "シロガネ"),
        new(979, 4, 70, "エンピレアム"),
    ];

    private static readonly Dictionary<ushort, string> Names = new();
    private static readonly Dictionary<(ushort, int), byte> Sizes = new();

    public static District? Get(ushort territory) => All.FirstOrDefault(d => d.Territory == territory);

    public static bool IsResidential(ushort territory) => Get(territory) != null;

    public static string Name(ushort territory)
    {
        if (Names.TryGetValue(territory, out var name))
            return name;
        var row = Plugin.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(territory);
        name = row?.PlaceName.ValueNullable?.Name.ToString() is { Length: > 0 } n ? n : Get(territory)?.Fallback ?? territory.ToString();
        Names[territory] = name;
        return name;
    }

    /// <summary>0=S, 1=M, 2=L。plot は 0 始まり。</summary>
    public static byte Size(ushort territory, int plot)
    {
        if (Sizes.TryGetValue((territory, plot), out var size))
            return size;
        var district = Get(territory);
        size = 0;
        if (district != null)
        {
            var landSet = Plugin.DataManager.GetExcelSheet<HousingLandSet>().GetRowOrDefault(district.LandSetRow);
            if (landSet != null && plot < landSet.Value.LandSet.Count)
                size = landSet.Value.LandSet[plot].PlotSize;
        }

        Sizes[(territory, plot)] = size;
        return size;
    }

    public static string SizeName(byte size) => size switch
    {
        0 => "S",
        1 => "M",
        2 => "L",
        _ => "?",
    };

    public static string WorldName(uint world) =>
        Plugin.DataManager.GetExcelSheet<World>().GetRowOrDefault(world)?.Name.ToString() ?? world.ToString();
}
