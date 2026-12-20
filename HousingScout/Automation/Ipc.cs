using System;
using System.Linq;
using System.Numerics;
using Dalamud.Plugin;

namespace HousingScout.Automation;

internal static class Ipc
{
    private static IDalamudPluginInterface Pi => Plugin.PluginInterface;

    public static bool Loaded(string internalName) =>
        Pi.InstalledPlugins.Any(p => p.InternalName == internalName && p.IsLoaded);

    // ---- vnavmesh ----
    // vnavmesh はエリア移動直後などナビメッシュを作り直している間に例外を投げることがあるため、
    // すべて例外を握りつぶして「準備できていない／動いていない」として扱う
    public static bool NavReady() => Safe(() => Pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc());

    public static bool MoveCloseTo(Vector3 destination, float range) => Safe(() =>
        Pi.GetIpcSubscriber<Vector3, bool, float, bool>("vnavmesh.SimpleMove.PathfindAndMoveCloseTo")
            .InvokeFunc(destination, false, range));

    public static bool Moving() => Safe(() =>
        Pi.GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress").InvokeFunc() ||
        Pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").InvokeFunc());

    private static bool Safe(Func<bool> call)
    {
        try
        {
            return call();
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "IPC call failed");
            return false;
        }
    }

    public static void StopMoving() => Quietly(() => Pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop").InvokeAction());

    // ---- Lifestream ----

    /// <summary>
    /// Lifestream の AddressBookEntryTuple と同じ並び:
    /// (Name, World, City, Ward, PropertyType, Plot, Apartment, ApartmentSubdivision, AliasEnabled, Alias)。
    /// City は ResidentialAetheryteKind、PropertyType は 0=House。Ward と Plot は 1 始まり。
    /// </summary>
    public static void GoToPlot(uint world, int city, int ward1, int plot1)
    {
        (string, int, int, int, int, int, int, bool, bool, string) entry =
            ("HousingScout", (int)world, city, ward1, 0, plot1, 1, false, false, string.Empty);
        try
        {
            Pi.GetIpcSubscriber<(string, int, int, int, int, int, int, bool, bool, string), object>("Lifestream.GoToHousingAddress")
                .InvokeAction(entry);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Lifestream.GoToHousingAddress");
        }
    }

    public static bool Teleport(uint aetheryte) =>
        Safe(() => Pi.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport").InvokeFunc(aetheryte, 0));

    /// <summary>住宅街の簡易エーテライトで移動します（近くのエーテライトまでは Lifestream が近づきます）。</summary>
    public static bool HousingAethernetTeleport(uint housingAethernetRow)
    {
        try
        {
            return Pi.GetIpcSubscriber<uint, bool>("Lifestream.HousingAethernetTeleportById").InvokeFunc(housingAethernetRow);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Lifestream.HousingAethernetTeleportById");
            return false;
        }
    }

    public static bool LifestreamBusy() => Safe(() => Pi.GetIpcSubscriber<bool>("Lifestream.IsBusy").InvokeFunc());

    public static void AbortLifestream() => Quietly(() => Pi.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction());

    /// <summary>区画の入口の位置（plot は 0 始まり）。Lifestream にデータが無ければ null。</summary>
    public static Vector3? PlotEntrance(uint territory, int plot0)
    {
        try
        {
            return Pi.GetIpcSubscriber<uint, int, Vector3?>("Lifestream.GetPlotEntrance").InvokeFunc(territory, plot0);
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "GetPlotEntrance");
            return null;
        }
    }

    private static void Quietly(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "IPC call failed");
        }
    }
}
