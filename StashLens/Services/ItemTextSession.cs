using System.Drawing;
using System.Security.Cryptography;
using StashLens.Recognition;
using Tesseract;

namespace StashLens.Services;

/// <summary>One bounded, serialized OCR session per item reader. Never caches by cursor position alone.</summary>
internal sealed class ItemTextSession:IDisposable
{
    private readonly Dictionary<string,TesseractEngine> _engines=new(StringComparer.Ordinal);
    private readonly Dictionary<string,(ItemMatch Match,IReadOnlyList<MarketWord> Words)> _results=new(StringComparer.Ordinal);
    private readonly Queue<string> _order=new();
    private IReadOnlyList<ItemQuote>? _catalogue;
    private ItemNameIndex? _index;
    internal ItemNameIndex Index(IReadOnlyList<ItemQuote> items)
    {
        if(!ReferenceEquals(items,_catalogue))
        {_catalogue=items;_index=new ItemNameIndex(items);_results.Clear();_order.Clear();}
        return _index!;
    }
    internal int EnginesLoaded=>_engines.Count;
    internal int CacheHits {get;private set;}
    internal TesseractEngine Engine(string directory)
    {
        if(_engines.TryGetValue(directory,out var engine))return engine;
        TesseractLabelReader.ConfigureNativeLibraries();
        engine=new TesseractEngine(directory,"eng",EngineMode.LstmOnly);
        // Each frame must stand on its own pixels, not a document dictionary learned from another item.
        engine.SetVariable("classify_enable_learning",false);engine.SetVariable("classify_enable_adaptive_matcher",false);
        engine.SetVariable("tessedit_enable_doc_dict",false);_engines.Add(directory,engine);return engine;
    }
    internal static string Key(IReadOnlyList<(Rectangle Bounds,PixelImage Pixels)> crops,bool full)
    {
        using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData([full?(byte)1:(byte)0]);
        foreach(var crop in crops)
        {
            foreach(int value in new[]{crop.Bounds.X,crop.Bounds.Y,crop.Bounds.Width,crop.Bounds.Height})digest.AppendData(BitConverter.GetBytes(value));
            digest.AppendData(crop.Pixels.Rgb);
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }
    internal bool TryGet(string key,out (ItemMatch Match,IReadOnlyList<MarketWord> Words) result)
    {bool found=_results.TryGetValue(key,out result);if(found)CacheHits++;return found;}
    internal void Store(string key,(ItemMatch Match,IReadOnlyList<MarketWord> Words) result)
    {
        if(_results.ContainsKey(key))return;
        if(_order.Count==16)_results.Remove(_order.Dequeue());
        _results.Add(key,(result.Match,result.Words.ToArray()));_order.Enqueue(key);
    }
    public void Dispose(){lock(this){foreach(var engine in _engines.Values)engine.Dispose();_engines.Clear();_results.Clear();_order.Clear();_index=null;_catalogue=null;}}
}
