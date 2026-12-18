// 構造体の読み方とシグネチャは PaissaHouse（MIT License, Copyright (c) 2021 Andrew Zhu）
// https://github.com/zhudotexe/FFXIV_PaissaHouse を参考にしています。
using System;
using System.IO;

namespace HousingScout.Game;

[Flags]
public enum HousingFlags : byte
{
    PlotOwned = 1 << 0,
    VisitorsAllowed = 1 << 1,
    HasSearchComment = 1 << 2,
    HouseBuilt = 1 << 3,
    OwnedByFc = 1 << 4,
}

public enum PurchaseType : byte
{
    Unavailable = 0,
    FirstCome = 1,
    Lottery = 2,
}

public enum TenantType : byte
{
    Unknown = 0,
    FreeCompany = 1,
    Personal = 2,
}

public enum LotteryPhase : byte
{
    Unknown = 0,
    Accepting = 1,
    Results = 2,
    Unavailable = 3,
}

public enum PlacardHousingType : byte
{
    OwnedHouse = 0,
    UnownedHouse = 1,
    FreeCompanyApartment = 2,
    Apartment = 3,
}

/// <summary>区画一覧（エーテライトの「区画を指定して移動」）で届く、1つの区の全60区画の情報。</summary>
public sealed class WardInfo
{
    public const int PlotsPerWard = 60;

    public ushort Territory;
    public ushort Ward; // 0 始まり
    public ushort World;
    public PurchaseType PurchaseType;
    public TenantType TenantType;
    public readonly uint[] Prices = new uint[PlotsPerWard];
    public readonly HousingFlags[] Flags = new HousingFlags[PlotsPerWard];

    public static unsafe WardInfo Read(IntPtr ptr)
    {
        var info = new WardInfo();
        using var stream = new UnmanagedMemoryStream((byte*)ptr.ToPointer(), 2664L);
        using var reader = new BinaryReader(stream);
        reader.ReadInt16(); // LandId
        info.Ward = (ushort)reader.ReadInt16();
        info.Territory = (ushort)reader.ReadInt16();
        info.World = (ushort)reader.ReadInt16();
        for (var i = 0; i < PlotsPerWard; i++)
        {
            info.Prices[i] = reader.ReadUInt32();
            info.Flags[i] = (HousingFlags)reader.ReadByte();
            reader.ReadBytes(3 + 32); // アピール3つ + 所有者名
        }

        info.PurchaseType = (PurchaseType)reader.ReadByte();
        reader.ReadByte();
        info.TenantType = (TenantType)reader.ReadByte();
        return info;
    }
}

/// <summary>空き区画の看板を調べたときに届く、抽選の情報。</summary>
public sealed class PlacardInfo
{
    public PurchaseType PurchaseType;
    public TenantType TenantType;
    public LotteryPhase Phase;
    public uint PhaseEndsAt; // Unix 秒
    public uint EntryCount;

    public static unsafe PlacardInfo Read(IntPtr ptr)
    {
        var info = new PlacardInfo();
        using var stream = new UnmanagedMemoryStream((byte*)ptr.ToPointer(), 32);
        using var reader = new BinaryReader(stream);
        info.PurchaseType = (PurchaseType)reader.ReadByte();
        info.TenantType = (TenantType)reader.ReadByte();
        info.Phase = (LotteryPhase)reader.ReadByte();
        reader.ReadByte();
        reader.ReadUInt32();
        info.PhaseEndsAt = reader.ReadUInt32();
        reader.ReadUInt32();
        info.EntryCount = reader.ReadUInt32();
        return info;
    }
}
