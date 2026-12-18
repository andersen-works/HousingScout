// シグネチャは PaissaHouse（MIT License, Copyright (c) 2021 Andrew Zhu）から。
// ゲームが受け取った情報を読むだけで、どこへも送信しません。
using System;
using Dalamud.Hooking;
using Dalamud.Utility.Signatures;

namespace HousingScout.Game;

internal sealed unsafe class HousingObserver : IDisposable
{
    private delegate void WardInfoDelegate(void* agent, IntPtr data);

    private delegate void PlacardDelegate(
        void* agent,
        PlacardHousingType housingType,
        ushort territory,
        byte ward,
        byte plot,
        short apartment,
        IntPtr data,
        long a8);

    [Signature("40 55 53 41 54 41 55 41 57 48 8D AC 24 ?? ?? ?? ?? B8", DetourName = nameof(OnWardInfo))]
    private Hook<WardInfoDelegate>? wardInfoHook;

    [Signature("41 0F 10 06 0F 11 43 48 41 0F 10 4E 10 0F 11 4B 58")]
    private IntPtr placardMovups;

    private readonly Hook<PlacardDelegate>? placardHook;

    /// <summary>区画一覧を受け取ったとき。</summary>
    public event Action<WardInfo>? WardReceived;

    /// <summary>空き区画の看板を調べたとき（地区, 区(0始まり), 番地(0始まり), 内容）。</summary>
    public event Action<ushort, byte, byte, PlacardInfo>? PlacardReceived;

    public bool WardHookReady => wardInfoHook != null;
    public bool PlacardHookReady => placardHook != null;

    public HousingObserver()
    {
        try
        {
            Plugin.Interop.InitializeFromAttributes(this);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "シグネチャが見つかりません（パッチで変わった可能性があります）");
        }

        wardInfoHook?.Enable();
        if (placardMovups != IntPtr.Zero)
        {
            placardHook = Plugin.Interop.HookFromAddress<PlacardDelegate>(placardMovups - 0xA8, OnPlacard);
            placardHook.Enable();
        }

        Plugin.Log.Information($"HousingObserver: 区画一覧={WardHookReady}, 看板={PlacardHookReady}");
    }

    private void OnWardInfo(void* agent, IntPtr data)
    {
        wardInfoHook!.Original(agent, data);
        try
        {
            if (data != IntPtr.Zero)
                WardReceived?.Invoke(WardInfo.Read(data));
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "区画一覧の読み取りに失敗");
        }
    }

    private void OnPlacard(
        void* agent,
        PlacardHousingType housingType,
        ushort territory,
        byte ward,
        byte plot,
        short apartment,
        IntPtr data,
        long a8)
    {
        placardHook!.Original(agent, housingType, territory, ward, plot, apartment, data, a8);
        try
        {
            if (housingType == PlacardHousingType.UnownedHouse && data != IntPtr.Zero)
                PlacardReceived?.Invoke(territory, ward, plot, PlacardInfo.Read(data));
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "看板の読み取りに失敗");
        }
    }

    public void Dispose()
    {
        wardInfoHook?.Dispose();
        placardHook?.Dispose();
    }
}
