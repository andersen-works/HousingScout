using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using HousingScout.Automation;
using HousingScout.Data;
using HousingScout.Game;

namespace HousingScout.Windows;

internal sealed class MainWindow : Window
{
    private readonly Plugin plugin;
    private bool currentWorldOnly = true;
    private bool lotteryOnly = true;
    private bool showFc = true;
    private bool showPersonal = true;
    private readonly bool[] showSize = [true, true, true];

    private Configuration Config => plugin.Configuration;

    public MainWindow(Plugin plugin) : base("Housing Scout##HousingScout")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(620, 420),
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
    }

    public override void Draw()
    {
        if (!Plugin.ClientState.IsLoggedIn)
        {
            ImGui.Text("ログインしてください。");
            return;
        }

        DrawRunner();
        ImGui.Separator();

        using var tabs = ImRaii.TabBar("tabs");
        if (!tabs)
            return;

        Tab("空き区画", DrawPlots);
        Tab("スイープ", DrawSweep);
        Tab("巡回", DrawPatrol);
        Tab("設定", DrawSettings);
    }

    private static void Tab(string label, Action draw)
    {
        using var tab = ImRaii.TabItem(label);
        if (tab)
            draw();
    }

    private void DrawRunner()
    {
        var runner = plugin.Runner;
        if (runner.Running)
        {
            ImGui.Text($"実行中: {runner.TaskName} — {runner.Status}");
            ImGui.SameLine();
            if (ImGui.Button("停止"))
                runner.Stop("停止しました。");
        }
        else
        {
            using (ImRaii.Disabled(!plugin.Observer.WardHookReady))
            {
                if (ImGui.Button("全地区をスイープ"))
                    runner.Start("全地区のスイープ", plugin.Scout.SweepAll());
                ImGui.SameLine();
                if (ImGui.Button("この住宅街をスイープ"))
                    runner.Start("区画一覧のスイープ", plugin.Scout.Sweep());
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(!plugin.Observer.PlacardHookReady))
            {
                if (ImGui.Button("看板を巡回"))
                    runner.Start("看板の巡回", plugin.Scout.Patrol());
            }

            ImGui.SameLine();
            using (ImRaii.Disabled(!Config.UsePaissa))
            {
                if (ImGui.Button("PaissaDB から読み込み"))
                    plugin.LoadFromPaissa();
            }
        }

        if (!plugin.Observer.WardHookReady || !plugin.Observer.PlacardHookReady)
            ImGui.TextColored(new Vector4(1, 0.4f, 0.4f, 1), "ゲームの読み取り箇所が見つかりません（パッチ後は更新が必要です）。");
        if (plugin.PaissaStatus.Length > 0)
            ImGui.TextDisabled(plugin.PaissaStatus);
        if (runner.Messages.Count > 0)
            ImGui.TextWrapped(runner.Messages[^1]);
    }

    private IEnumerable<PlotRecord> Filtered()
    {
        var world = GameUtil.CurrentWorld;
        return plugin.Store.Snapshot()
            .Where(p => !currentWorldOnly || p.World == world)
            .Where(p => !lotteryOnly || p.PurchaseType != PurchaseType.FirstCome)
            .Where(p => p.TenantType switch
            {
                TenantType.FreeCompany => showFc,
                TenantType.Personal => showPersonal,
                _ => true,
            })
            .Where(p => p.Size > 2 || showSize[p.Size])
            .OrderBy(p => p.Entries == null || p.EntriesStale ? 1 : 0)
            .ThenBy(p => p.Entries ?? uint.MaxValue)
            .ThenBy(p => p.World)
            .ThenBy(p => p.Territory)
            .ThenBy(p => p.Ward)
            .ThenBy(p => p.Plot);
    }

    private void DrawPlots()
    {
        ImGui.Checkbox("今いるワールドだけ", ref currentWorldOnly);
        ImGui.SameLine();
        ImGui.Checkbox("抽選のみ", ref lotteryOnly);
        ImGui.SameLine();
        ImGui.Checkbox("FC", ref showFc);
        ImGui.SameLine();
        ImGui.Checkbox("個人", ref showPersonal);
        ImGui.SameLine();
        ImGui.Checkbox("S", ref showSize[0]);
        ImGui.SameLine();
        ImGui.Checkbox("M", ref showSize[1]);
        ImGui.SameLine();
        ImGui.Checkbox("L", ref showSize[2]);

        var cycleStart = LotteryCycle.CurrentStartUtc(Config);
        var entryEnd = LotteryCycle.EntryEndUtc(Config);
        var cycleEnd = LotteryCycle.CycleEndUtc(Config);
        ImGui.TextDisabled(DateTime.UtcNow < entryEnd
            ? $"抽選: 受付中（締切 {entryEnd.ToLocalTime():MM/dd HH:mm}）／ 結果発表 {cycleEnd.ToLocalTime():MM/dd HH:mm} まで"
            : $"抽選: 結果発表期間（{cycleEnd.ToLocalTime():MM/dd HH:mm} に次の回、記録は消えます）");

        var rows = Filtered().ToList();
        ImGui.Text($"{rows.Count} 区画（入札数の少ない順）");
        ImGui.SameLine();
        if (ImGui.SmallButton("コピー"))
            ImGui.SetClipboardText(ToText(rows));

        using var table = ImRaii.Table("plots", 9, ImGuiTableFlags.RowBg | ImGuiTableFlags.Borders | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable);
        if (!table)
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("ワールド");
        ImGui.TableSetupColumn("地区");
        ImGui.TableSetupColumn("区-番地");
        ImGui.TableSetupColumn("サイズ");
        ImGui.TableSetupColumn("価格");
        ImGui.TableSetupColumn("種別");
        ImGui.TableSetupColumn("入札数");
        ImGui.TableSetupColumn("確認");
        ImGui.TableSetupColumn("締切");
        ImGui.TableHeadersRow();

        foreach (var p in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            if (ImGui.Selectable($"{Districts.WorldName(p.World)}##{p.Key}", false, ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap))
                plugin.TravelTo(p);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("クリックで Lifestream で移動");
            Cell(Districts.Name(p.Territory));
            Cell($"{p.Ward + 1}-{p.Plot + 1}");
            Cell(Districts.SizeName(p.Size));
            Cell($"{p.Price:N0}");
            Cell(Kind(p));
            ImGui.TableNextColumn();
            if (p.Entries is { } entries && !p.EntriesStale)
            {
                ImGui.Text(entries.ToString());
                if (p.EntrySource == EntrySource.Paissa)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled("(Paissa)");
                }
            }
            else
            {
                ImGui.TextDisabled(p.EntriesStale ? "前回分" : "-");
            }

            Cell(p.EntrySource == EntrySource.Placard && p.EntriesSeenUtc is { } seen ? Ago(seen) :
                 p.WardSeenUtc is { } ward ? $"空き {Ago(ward)}" : "-");
            Cell(p.PhaseEndsUtc is { } end ? end.ToLocalTime().ToString("MM/dd HH:mm") : "-");
        }
    }

    private static void Cell(string text)
    {
        ImGui.TableNextColumn();
        ImGui.Text(text);
    }

    private static string Kind(PlotRecord p)
    {
        var tenant = p.TenantType switch
        {
            TenantType.FreeCompany => "FC",
            TenantType.Personal => "個人",
            _ => "FC/個人",
        };
        return p.PurchaseType == PurchaseType.FirstCome ? $"{tenant}・先着" : tenant;
    }

    private static string Ago(DateTime utc)
    {
        var span = DateTime.UtcNow - utc;
        if (span.TotalMinutes < 1)
            return "たった今";
        if (span.TotalHours < 1)
            return $"{(int)span.TotalMinutes}分前";
        if (span.TotalDays < 1)
            return $"{(int)span.TotalHours}時間前";
        return $"{(int)span.TotalDays}日前";
    }

    private static string ToText(IEnumerable<PlotRecord> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine("ワールド\t地区\t区\t番地\tサイズ\t価格\t種別\t入札数\t情報源");
        foreach (var p in rows)
        {
            var entries = p.Entries is { } e && !p.EntriesStale ? e.ToString() : string.Empty;
            sb.AppendLine($"{Districts.WorldName(p.World)}\t{Districts.Name(p.Territory)}\t{p.Ward + 1}\t{p.Plot + 1}\t{Districts.SizeName(p.Size)}\t{p.Price}\t{Kind(p)}\t{entries}\t{p.EntrySource}");
        }

        return sb.ToString();
    }

    private void DrawSweep()
    {
        ImGui.TextWrapped("「全地区をスイープ」は、選んだ地区の国（リムサ・グリダニア・ウルダハ・クガネ・イシュガルド）へ Lifestream でテレポし、エーテライトの「住宅街へ移動」→「区画を指定して移動」で区画一覧を開いて、1～30区を順に記録します。今いるワールドが対象です。");
        ImGui.Spacing();
        ImGui.Text("スイープする地区（何も選ばなければ全地区）");
        foreach (var district in Districts.All)
        {
            var on = Config.SweepDistricts.Contains(district.Territory);
            if (ImGui.Checkbox($"{Districts.Name(district.Territory)}##s", ref on))
            {
                if (on)
                    Config.SweepDistricts.Add(district.Territory);
                else
                    Config.SweepDistricts.Remove(district.Territory);
                Config.Save();
            }

            ImGui.SameLine();
        }

        ImGui.NewLine();
    }

    private void DrawPatrol()
    {
        ImGui.TextWrapped("今いるワールドの抽選区画を、Lifestream で区画まで移動し、vnavmesh で看板の前まで歩いて調べます。対象は先に「区画一覧をスイープ」か「PaissaDB から読み込み」で集めてください。");
        ImGui.Spacing();

        ImGui.Text("巡回する地区（何も選ばなければ全地区）");
        foreach (var district in Districts.All)
        {
            var on = Config.PatrolDistricts.Contains(district.Territory);
            if (ImGui.Checkbox(Districts.Name(district.Territory), ref on))
            {
                if (on)
                    Config.PatrolDistricts.Add(district.Territory);
                else
                    Config.PatrolDistricts.Remove(district.Territory);
                Config.Save();
            }

            ImGui.SameLine();
        }

        ImGui.NewLine();
        var changed = false;
        var fc = Config.PatrolFc;
        var personal = Config.PatrolPersonal;
        var small = Config.PatrolSmall;
        var medium = Config.PatrolMedium;
        var large = Config.PatrolLarge;
        changed |= ImGui.Checkbox("FC##p", ref fc);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("個人##p", ref personal);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("S##p", ref small);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("M##p", ref medium);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("L##p", ref large);
        if (changed)
        {
            Config.PatrolFc = fc;
            Config.PatrolPersonal = personal;
            Config.PatrolSmall = small;
            Config.PatrolMedium = medium;
            Config.PatrolLarge = large;
            Config.Save();
        }

        var targets = plugin.Scout.PatrolTargets();
        ImGui.Text($"巡回対象: {targets.Count} 区画");
        using var child = ImRaii.Child("targets", new Vector2(-1, -1), true);
        foreach (var p in targets)
            ImGui.Text($"{Districts.Name(p.Territory)} {p.Ward + 1}区{p.Plot + 1}番地（{Districts.SizeName(p.Size)}・{Kind(p)}）");
    }

    private void DrawSettings()
    {
        var usePaissa = Config.UsePaissa;
        if (ImGui.Checkbox("PaissaDB から空き区画と入札数を読み込む（読み込みのみ）", ref usePaissa))
        {
            Config.UsePaissa = usePaissa;
            Config.Save();
        }

        ImGui.TextDisabled("このプラグインは外部サーバーへ区画やキャラクターの情報を送信しません。");

        var skip = Config.SkipCheckedWithinMinutes;
        ImGui.SetNextItemWidth(120);
        if (ImGui.InputInt("分以内に確認した区画は巡回で飛ばす", ref skip))
        {
            Config.SkipCheckedWithinMinutes = Math.Clamp(skip, 0, 60 * 24 * 9);
            Config.Save();
        }

        var clear = Config.ClearOnNewCycle;
        if (ImGui.Checkbox("結果発表期間が終わったら、その回の記録を消す", ref clear))
        {
            Config.ClearOnNewCycle = clear;
            Config.Save();
        }

        ImGui.TextDisabled("記録はキャラクター共通です（どのキャラでログインしても同じ一覧を使います）。");

        var chat = Config.ChatOnPlacard;
        if (ImGui.Checkbox("看板を調べたらチャットに入札数を出す", ref chat))
        {
            Config.ChatOnPlacard = chat;
            Config.Save();
        }

        var name = Config.PlacardName;
        ImGui.SetNextItemWidth(200);
        if (ImGui.InputText("看板の名前（空欄なら区画の近くで一番近いもの）", ref name, 64))
        {
            Config.PlacardName = name;
            Config.Save();
        }

        ImGui.Spacing();
        if (ImGui.Button("記録をすべて消す") && ImGui.GetIO().KeyCtrl)
            plugin.Store.Clear();
        ImGui.SameLine();
        ImGui.TextDisabled("Ctrl を押しながらクリック");
    }
}
