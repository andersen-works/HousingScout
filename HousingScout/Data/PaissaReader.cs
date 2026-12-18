using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace HousingScout.Data;

#pragma warning disable IDE1006, CS8618 // PaissaDB の JSON の名前に合わせる
public sealed class PaissaPlot
{
    public ushort ward_number { get; set; }
    public ushort plot_number { get; set; }
    public ushort size { get; set; }
    public uint price { get; set; }
    public double last_updated_time { get; set; }
    public int purchase_system { get; set; }
    public uint? lotto_entries { get; set; }
    public byte? lotto_phase { get; set; }
    public long? lotto_phase_until { get; set; }
}

public sealed class PaissaDistrict
{
    public ushort id { get; set; }
    public List<PaissaPlot> open_plots { get; set; }
}

public sealed class PaissaWorld
{
    public ushort id { get; set; }
    public List<PaissaDistrict> districts { get; set; }
}
#pragma warning restore IDE1006, CS8618

/// <summary>
/// PaissaDB から空き区画と入札数を「読むだけ」のクライアント。GET 以外は送りません。
/// 送るのはワールドID（URL）だけで、キャラクターや区画の情報は送信しません。
/// </summary>
internal sealed class PaissaReader : IDisposable
{
    private const string ApiBase = "https://paissadb.zhu.codes";
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public PaissaReader() => http.DefaultRequestHeaders.UserAgent.ParseAdd("HousingScout/0.1");

    public async Task<PaissaWorld?> GetWorldAsync(ushort worldId)
    {
        var text = await http.GetStringAsync($"{ApiBase}/worlds/{worldId}").ConfigureAwait(false);
        return JsonConvert.DeserializeObject<PaissaWorld>(text);
    }

    public void Dispose() => http.Dispose();
}
