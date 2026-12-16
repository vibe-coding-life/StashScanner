using StashLens.Models;
using StashLens.Recognition;
using Tesseract;
using System.Security.Cryptography;

namespace StashLens.Services;

public sealed class TesseractLabelReader : ILabelReader
{
    private readonly TesseractEngine _engine;
    private TesseractEngine? _accurate;
    private TesseractEngine? _components;
    private readonly bool _useAccurateFallback;
    private readonly float _fallbackBelow;
    private readonly IReadOnlySet<string> _knownNames;
    private readonly Dictionary<string, OcrReading> _cache = new();
    public TesseractLabelReader(string? tessdata = null,bool useAccurateFallback=false,float fallbackBelow=.68f,IEnumerable<string>? supportedNames=null)
    {
        _useAccurateFallback=useAccurateFallback;_fallbackBelow=fallbackBelow;_knownNames=(supportedNames??[]).Select(AmmoCatalog.Normalize).ToHashSet(StringComparer.Ordinal);
        ConfigureNativeLibraries();
        _engine = new(tessdata ?? Path.Combine(AppContext.BaseDirectory, "tessdata"), "eng", EngineMode.Default);
        _engine.SetVariable("tessedit_char_whitelist", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-. ");
    }

    internal static void ConfigureNativeLibraries()
    {
        // Explicit native path is required when the managed wrapper is bundled.
        TesseractEnviornment.CustomSearchPath=AppContext.BaseDirectory;
        if(OperatingSystem.IsWindows())
            foreach(string file in new[]{"tesseract50.dll","leptonica-1.82.0.dll"})
                if(!File.Exists(Path.Combine(AppContext.BaseDirectory,"x64",file)))
                    throw new DllNotFoundException("Missing native OCR library: x64/"+file+". Extract the complete package.");
    }
    public OcrReading Read(PixelImage label, string pass, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        byte[] pgm = label.Pgm();
        int layout=LabelOcrPasses.PageSegmentation(pass);
        string alphabet=LabelOcrPasses.Alphabet(pass);
        string key = alphabet+":"+layout+":"+Convert.ToHexString(SHA256.HashData(pgm));
        if (_cache.TryGetValue(key, out var cached)) return cached with { Pass = pass };
        using var pix = Pix.LoadFromMemory(pgm);
        string data=Path.Combine(AppContext.BaseDirectory,"tessdata","market");
        bool component=pass.StartsWith("component-",StringComparison.Ordinal)&&File.Exists(Path.Combine(data,"eng.traineddata"));
        if(component&&_components is null)
        {
            _components=new TesseractEngine(data,"eng",EngineMode.Default);
            _components.SetVariable("classify_enable_learning","0");
            _components.SetVariable("tessedit_enable_doc_dict","0");
        }
        var active=component?_components!:_engine;
        active.SetVariable("tessedit_char_whitelist",alphabet);
        using var page = active.Process(pix, (PageSegMode)layout);
        string raw=page.GetText().Trim();
        var reading = new OcrReading(AmmoCatalog.Normalize(raw), page.GetMeanConfidence(), pass,ReaderModel:component?"accurate-component":null,RawText:raw);
        if(!component&&_useAccurateFallback&&AmmoOcrFallbackPolicy.NeedsRetry(reading,_knownNames)&&File.Exists(Path.Combine(data,"eng.traineddata")))
        {
            _accurate??=new TesseractEngine(data,"eng",EngineMode.Default);
            _accurate.SetVariable("tessedit_char_whitelist",alphabet);
            using var retry=_accurate.Process(pix,(PageSegMode)layout);
            string retryRaw=retry.GetText().Trim();
            var alternative=new OcrReading(AmmoCatalog.Normalize(retryRaw),retry.GetMeanConfidence(),pass,RawText:retryRaw);
            if(AmmoOcrFallbackPolicy.UseRetry(reading,alternative,_knownNames,_fallbackBelow))reading=alternative with {ReaderModel="accurate",PriorText=reading.Text,PriorConfidence=reading.Confidence};
        }
        _cache[key] = reading;
        return reading;
    }
    public void Dispose() {_components?.Dispose();_accurate?.Dispose();_engine.Dispose();}
}
