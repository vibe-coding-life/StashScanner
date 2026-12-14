using System.Text.RegularExpressions;

namespace StashLens.Recognition;

/// <summary>Immutable lookup data for a fixed catalogue; contains no recognized screen results.</summary>
public sealed class ItemNameIndex
{
    internal IReadOnlyList<ItemQuote> Items {get;}
    internal Dictionary<string,(ItemQuote Item,bool Full)> Names {get;}
    internal Dictionary<string,ItemQuote> FullNames {get;}
    internal (string Id,HashSet<string> Words)[] WordSets {get;}
    internal (ItemQuote Item,string Key,string Digits,string[] Tokens)[] RecoveryNames {get;}
    internal static HashSet<string> Tokens(string name)=>Regex.Split(name,@"\s+").Select(ItemRecognition.Normalize).Where(t=>t.Length>0).ToHashSet(StringComparer.Ordinal);
    public bool IsFullNameOrNumberedLabel(string nativeText)
    {
        string key=ItemRecognition.Normalize(nativeText);
        return Names.TryGetValue(key,out var name)&&(name.Full||key.Any(char.IsDigit));
    }
    internal static Dictionary<string,(ItemQuote Item,bool Full)> BuildNames(IReadOnlyList<ItemQuote> items)=>items
        .SelectMany(i=>new[]{(Key:ItemRecognition.Normalize(i.Name),Item:i,Full:true),(Key:ItemRecognition.Normalize(i.ShortName),Item:i,Full:false)})
        .Where(v=>v.Key.Length>=3||v.Key.Length==2&&v.Key.Any(char.IsLetter)&&v.Key.Any(char.IsDigit)).GroupBy(v=>v.Key).Where(g=>g.Select(v=>v.Item.Id).Distinct().Count()==1)
        .ToDictionary(g=>g.Key,g=>(Item:g.First().Item,Full:g.Any(v=>v.Full)),StringComparer.Ordinal);
    public ItemNameIndex(IReadOnlyList<ItemQuote> items)
    {
        Items=items;
        Names=BuildNames(items);
        FullNames=items.GroupBy(i=>ItemRecognition.Normalize(i.Name)).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single(),StringComparer.Ordinal);
        WordSets=items.Select(i=>(i.Id,Tokens(i.Name))).ToArray();
        RecoveryNames=FullNames.Select(p=>(p.Value,p.Key,new string(p.Key.Where(char.IsDigit).ToArray()),Regex.Split(p.Value.Name,@"\s+").Select(ItemRecognition.Normalize).Where(t=>t.Length>0).ToArray())).ToArray();
    }
}
