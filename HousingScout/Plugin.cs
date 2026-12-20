using System;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using ECommons;
using HousingScout.Automation;
using HousingScout.Data;
using HousingScout.Game;
using HousingScout.Windows;

namespace HousingScout;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static ITargetManager Targets { get; private set; } = null!;
    [PluginService] internal static ICondition Condition { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider Interop { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string CommandName = "/housingscout";
    private const string ShortCommandName = "/hscout";

    private readonly WindowSystem windowSystem = new("HousingScout");
    private readonly MainWindow mainWindow;

    internal Configuration Configuration { get; }
    internal PlotStore Store { get; }
    internal HousingObserver Observer { get; }
    internal PaissaReader Paissa { get; }
    internal Runner Runner { get; }
    internal Scout Scout { get; }

    internal (ushort Territory, int Ward, DateTime At)? LastWard { get; private set; }
    internal (ushort Territory, int Ward, int Plot, DateTime At)? LastPlacard { get; private set; }
    internal string PaissaStatus { get; private set; } = string.Empty;

    public Plugin()
    {
        ECommonsMain.Init(PluginInterface, this);
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        Store = new PlotStore(PluginInterface.GetPluginConfigDirectory());
        Paissa = new PaissaReader();
        Runner = new Runner();
        Scout = new Scout(this);

        Observer = new HousingObserver();
        Observer.WardReceived += OnWard;
        Observer.PlacardReceived += OnPlacard;

        mainWindow = new MainWindow(this);
        windowSystem.AddWindow(mainWindow);

        const string help = "ウィンドウを開閉します。sweep: 今いる住宅街をスイープ / sweepall: 全地区をスイープ / patrol: 看板を巡回 / stop: 停止 / paissa: PaissaDB から読み込み";
        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand) { HelpMessage = help });
        CommandManager.AddHandler(ShortCommandName, new CommandInfo(OnCommand) { HelpMessage = help });

        Framework.Update += OnUpdate;
        PluginInterface.UiBuilder.Draw += windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += mainWindow.Toggle;
    }

    public void Dispose()
    {
        Framework.Update -= OnUpdate;
        PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= mainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= mainWindow.Toggle;
        windowSystem.RemoveAllWindows();
        CommandManager.RemoveHandler(CommandName);
        CommandManager.RemoveHandler(ShortCommandName);
        Observer.WardReceived -= OnWard;
        Observer.PlacardReceived -= OnPlacard;
        Observer.Dispose();
        Runner.Dispose();
        Paissa.Dispose();
        ECommonsMain.Dispose();
    }

    private DateTime nextPrune = DateTime.MinValue;

    /// <summary>1分ごとに、前の回（結果発表期間が終わった回）の記録を消します。</summary>
    private void OnUpdate(IFramework framework)
    {
        if (DateTime.UtcNow < nextPrune)
            return;
        nextPrune = DateTime.UtcNow.AddMinutes(1);
        if (!Configuration.ClearOnNewCycle)
            return;
        var removed = Store.PruneBefore(LotteryCycle.CurrentStartUtc(Configuration));
        if (removed > 0)
            Log.Information($"前の抽選の回の記録を {removed} 件消しました");
    }

    /// <summary>一覧から選んだ区画へ Lifestream で移動します（別ワールドでも可）。</summary>
    internal void TravelTo(PlotRecord record)
    {
        if (Runner.Running)
        {
            Chat.Print("[HS] 実行中の処理を止めてから移動してください。");
            return;
        }

        var district = Districts.Get(record.Territory);
        if (district == null)
            return;
        if (!Ipc.Loaded("Lifestream"))
        {
            Chat.Print("[HS] Lifestream を有効にしてください。");
            return;
        }

        Chat.Print($"[HS] {Districts.WorldName(record.World)} {Districts.Name(record.Territory)} {record.Ward + 1}区{record.Plot + 1}番地へ移動します。");
        Ipc.GoToPlot(record.World, district.LifestreamCity, record.Ward + 1, record.Plot + 1);
    }

    private void OnWard(WardInfo info)
    {
        var open = Store.ApplyWard(info);
        LastWard = (info.Territory, info.Ward, DateTime.UtcNow);
        Log.Debug($"区画一覧: {Districts.Name(info.Territory)} {info.Ward + 1}区 空き{open}");
    }

    private void OnPlacard(ushort territory, byte ward, byte plot, PlacardInfo info)
    {
        var world = (ushort)GameUtil.CurrentWorld;
        if (world == 0)
            return;
        var record = Store.ApplyPlacard(world, territory, ward, plot, info);
        LastPlacard = (territory, ward, plot, DateTime.UtcNow);
        if (record.PhaseEndsUtc is { } end && info.Phase is LotteryPhase.Accepting or LotteryPhase.Results &&
            LotteryCycle.Calibrate(Configuration, info.Phase == LotteryPhase.Accepting, end))
        {
            Configuration.Save();
            Log.Information($"抽選の回の基準を {Configuration.CycleAnchorUtc:u} に補正しました");
        }
        if (Configuration.ChatOnPlacard && info.PurchaseType == PurchaseType.Lottery)
        {
            var phase = info.Phase switch
            {
                LotteryPhase.Accepting => "受付中",
                LotteryPhase.Results => "結果発表期間",
                _ => "受付なし",
            };
            Chat.Print($"[HS] {Districts.Name(territory)} {ward + 1}区{plot + 1}番地（{Districts.SizeName(record.Size)}）: {info.EntryCount}票・{phase}");
        }
    }

    /// <summary>PaissaDB から今いるワールドの空き区画を読み込みます（読み込みのみ）。</summary>
    internal void LoadFromPaissa()
    {
        if (!Configuration.UsePaissa)
        {
            PaissaStatus = "設定で PaissaDB の読み込みがオフになっています。";
            return;
        }

        var world = (ushort)GameUtil.CurrentWorld;
        if (world == 0)
            return;
        PaissaStatus = "読み込み中…";
        Task.Run(async () =>
        {
            try
            {
                var data = await Paissa.GetWorldAsync(world).ConfigureAwait(false);
                if (data?.districts == null)
                {
                    PaissaStatus = "PaissaDB から空のデータが返りました。";
                    return;
                }

                foreach (var district in data.districts.Where(d => Districts.IsResidential(d.id)))
                    Store.ApplyPaissa(world, district.id, district.open_plots ?? new());
                PaissaStatus = $"{DateTime.Now:HH:mm} に {Districts.WorldName(world)} の {data.districts.Sum(d => d.open_plots?.Count ?? 0)} 区画を読み込みました。";
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "PaissaDB");
                PaissaStatus = $"PaissaDB の読み込みに失敗しました: {ex.Message}";
            }
        });
    }

    private void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "sweep":
                Runner.Start("区画一覧のスイープ", Scout.Sweep());
                break;
            case "sweepall":
                Runner.Start("全地区のスイープ", Scout.SweepAll());
                break;
            case "patrol":
                Runner.Start("看板の巡回", Scout.Patrol());
                break;
            case "stop":
                Runner.Stop("停止しました。");
                break;
            case "paissa":
                LoadFromPaissa();
                break;
            default:
                mainWindow.Toggle();
                break;
        }
    }
}
