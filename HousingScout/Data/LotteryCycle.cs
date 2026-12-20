using System;

namespace HousingScout.Data;

/// <summary>
/// 土地抽選の周期（受付5日＋結果発表4日＝9日）。基準日は看板で見た締切から自動で補正します。
/// </summary>
internal static class LotteryCycle
{
    public static readonly TimeSpan EntryLength = TimeSpan.FromDays(5);
    public static readonly TimeSpan CycleLength = TimeSpan.FromDays(9);

    /// <summary>既定の基準（2026-12-17 0:00 JST に受付開始した回）。</summary>
    public static readonly DateTime DefaultAnchorUtc = new(2026, 12, 16, 15, 0, 0, DateTimeKind.Utc);

    public static DateTime AnchorUtc(Configuration config) =>
        config.CycleAnchorUtc is { } a ? DateTime.SpecifyKind(a, DateTimeKind.Utc) : DefaultAnchorUtc;

    /// <summary>今の回の受付開始時刻（UTC）。</summary>
    public static DateTime CurrentStartUtc(Configuration config, DateTime? nowUtc = null)
    {
        var anchor = AnchorUtc(config);
        var now = nowUtc ?? DateTime.UtcNow;
        var cycles = Math.Floor((now - anchor).TotalSeconds / CycleLength.TotalSeconds);
        return anchor.AddSeconds(cycles * CycleLength.TotalSeconds);
    }

    public static DateTime EntryEndUtc(Configuration config) => CurrentStartUtc(config) + EntryLength;

    public static DateTime CycleEndUtc(Configuration config) => CurrentStartUtc(config) + CycleLength;

    public static bool InEntryPeriod(Configuration config) => DateTime.UtcNow < EntryEndUtc(config);

    /// <summary>看板で見た締切から、回の開始時刻を割り出して基準を更新します。変わったら true。</summary>
    public static bool Calibrate(Configuration config, bool accepting, DateTime phaseEndUtc)
    {
        var start = accepting ? phaseEndUtc - EntryLength : phaseEndUtc - CycleLength;
        var current = AnchorUtc(config);
        // 周期の倍数ずれは同じ基準とみなす
        var offset = (start - current).TotalSeconds % CycleLength.TotalSeconds;
        if (Math.Abs(offset) < 60 || Math.Abs(Math.Abs(offset) - CycleLength.TotalSeconds) < 60)
            return false;
        config.CycleAnchorUtc = start;
        return true;
    }
}
