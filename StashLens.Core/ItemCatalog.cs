using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StashLens.Recognition;

public sealed record ItemQuote(string Id,string Name,string ShortName,int Width,int Height,int? Market24h,
    int? TraderRubles,string Trader,DateTimeOffset Updated,bool NoFlea)
{
    [JsonIgnore] public int Slots=>checked(Width*Height);
    [JsonIgnore] public int? MarketPerSlot=>Market24h is int value?value/Slots:null;
    [JsonIgnore] public string MarketText=>Market24h is int price?$"{price:N0} ₽":"Unavailable";
    [JsonIgnore] public string TraderText=>TraderRubles is int price?$"{price:N0} ₽ · {Trader}":"Unavailable";
}

public sealed record ItemSnapshot(DateTimeOffset RetrievedAt,IReadOnlyList<ItemQuote> Items)
{
    public static ItemSnapshot Load(string path)
    {
        try
        {
            var data=JsonSerializer.Deserialize<ItemSnapshot>(File.ReadAllText(path));
            if(data?.Items is null||data.Items.Count==0||data.Items.Count>20000
                ||data.Items.Any(i=>i is null||i.Id is null||!Regex.IsMatch(i.Id,"^[a-f0-9]{24}$")||string.IsNullOrWhiteSpace(i.Name)
                    ||i.ShortName is null||i.Width is <1 or >20||i.Height is <1 or >20||i.Market24h is <=0||i.TraderRubles is <=0||i.NoFlea&&i.Market24h is not null)
                ||data.Items.Select(i=>i.Id).Distinct().Count()!=data.Items.Count) return new(default,[]);
            return data;
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException){return new(default,[]);}
    }
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(this));File.Move(path+".tmp",path,true);
    }
}

/// <summary>Canonical item IDs and dated PvP estimates, independently implemented from public data.</summary>
public static class ItemCatalog
{
    public const string ItemsUrl="https://json.tarkov.dev/regular/items";
    public const string NamesUrl="https://json.tarkov.dev/regular/items_en";
    private static readonly Dictionary<string,string> Traders=new()
    {
        ["54cb50c76803fa8b248b4571"]="Prapor",["54cb57776803fa99248b456e"]="Therapist",
        ["579dc571d53a0658a154fbec"]="Fence",["58330581ace78e27b8b10cee"]="Skier",
        ["5935c25fb3acc3127c3d8cd9"]="Peacekeeper",["5a7c2eca46aef81a7ca2145d"]="Mechanic",
        ["5ac3b934156ae10c4430e83c"]="Ragman",["5c0647fdd443bc2504c2d371"]="Jaeger",
        ["6617beeaa9cfa777ca915b7c"]="Ref"
    };
    public static async Task<ItemSnapshot> FetchAsync(HttpClient client,CancellationToken token)
    {
        var items=await client.GetStringAsync(ItemsUrl,token);
        var names=await client.GetStringAsync(NamesUrl,token);
        return Parse(items,names,DateTimeOffset.UtcNow);
    }
    public static ItemSnapshot Parse(string itemsJson,string namesJson,DateTimeOffset retrieved)
    {
        using var raw=JsonDocument.Parse(itemsJson);using var locale=JsonDocument.Parse(namesJson);
        var items=raw.RootElement.GetProperty("data").GetProperty("items");
        var names=locale.RootElement.GetProperty("data");var output=new List<ItemQuote>();var ids=new HashSet<string>();
        int? Positive(JsonElement node,string key)=>node.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.Number&&v.TryGetInt32(out int n)&&n>0?n:null;
        string Text(JsonElement node,string key)=>node.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
        string Name(string key)=>names.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
        foreach(var property in items.EnumerateObject())
        {
            var item=property.Value;string id=Text(item,"id");
            if(!ids.Add(property.Name)) throw new InvalidDataException("Duplicate item ID");
            if(id!=property.Name||!Regex.IsMatch(id,"^[a-f0-9]{24}$")) continue;
            string name=Name(Text(item,"name")),shortName=Name(Text(item,"shortName"));
            int width=Positive(item,"width")??0,height=Positive(item,"height")??0;
            if(name.Length is <2 or >250||width is <1 or >20||height is <1 or >20) continue;
            bool blocked=item.TryGetProperty("types",out var types)&&types.ValueKind==JsonValueKind.Array&&types.EnumerateArray().Any(v=>v.GetString()=="noFlea");
            int? trader=null;string vendor="";
            if(item.TryGetProperty("sellToTrader",out var offers)&&offers.ValueKind==JsonValueKind.Array)
                foreach(var offer in offers.EnumerateArray())
                    if(Positive(offer,"priceRUB") is int price && (trader is null||price>trader))
                    {trader=price;vendor=Traders.GetValueOrDefault(Text(offer,"trader"),"Trader");}
            DateTimeOffset.TryParse(Text(item,"updated"),System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal,out var updated);
            output.Add(new(id,name,shortName,width,height,blocked?null:Positive(item,"avg24hPrice"),trader,vendor,updated,blocked));
        }
        if(output.Count==0) throw new InvalidDataException("No usable item data returned");
        return new(retrieved,output);
    }
}
