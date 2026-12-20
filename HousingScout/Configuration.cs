using System;
using System.Collections.Generic;
using Dalamud.Configuration;

namespace HousingScout;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 0;

    /// <summary>PaissaDB から空き区画と入札数を読み込むか（読み込みのみ。送信は一切しません）。</summary>
    public bool UsePaissa { get; set; } = true;

    /// <summary>巡回で、この分数以内に自分で看板を確認した区画は飛ばす。</summary>
    public int SkipCheckedWithinMinutes { get; set; } = 60;

    /// <summary>「全地区をスイープ」で回る地区（TerritoryType）。空なら全地区。</summary>
    public List<ushort> SweepDistricts { get; set; } = new();

    /// <summary>巡回する地区（TerritoryType）。空なら全地区。</summary>
    public List<ushort> PatrolDistricts { get; set; } = new();

    /// <summary>巡回で対象にする区画の種類。</summary>
    public bool PatrolFc { get; set; } = true;
    public bool PatrolPersonal { get; set; } = true;
    public bool PatrolSmall { get; set; } = true;
    public bool PatrolMedium { get; set; } = true;
    public bool PatrolLarge { get; set; } = true;

    /// <summary>看板の名前（空なら、区画の近くで一番近いイベントオブジェクトを看板とみなす）。</summary>
    public string PlacardName { get; set; } = string.Empty;

    /// <summary>看板を調べたらチャットに入札数を出す。</summary>
    public bool ChatOnPlacard { get; set; } = true;

    /// <summary>抽選の回の基準（受付開始時刻, UTC）。看板の締切から自動で補正します。</summary>
    public DateTime? CycleAnchorUtc { get; set; }

    /// <summary>抽選の回（結果発表期間）が終わったら、その回に集めた記録を消す。</summary>
    public bool ClearOnNewCycle { get; set; } = true;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
