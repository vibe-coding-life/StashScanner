using System.Security.Cryptography;
using StashLens.Recognition;
using Tesseract;

namespace StashLens.Services;

public sealed partial class MarketScanner
{
    private const string FullAlphabet="ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-.() /×";

    internal IReadOnlyList<MarketWord> ComponentAttempts(PixelImage image,IReadOnlyList<MarketWord> pageWords,
        IReadOnlyList<VerifiedAmmoItem> registry,CancellationToken cancellation)
    {
        TesseractEnviornment.CustomSearchPath=AppContext.BaseDirectory;
        using var engine=new TesseractEngine(Path.Combine(AppContext.BaseDirectory,"tessdata"),"eng",EngineMode.Default);
        var output=new List<MarketWord>();
        foreach(var region in MarketRecognition.TitleRegions(pageWords,registry,new(image.Width,image.Height)))
        {
            var parts=MarketTitleParts.Locate(region,pageWords,new(image.Width,image.Height),registry);
            if(parts is null) continue;
            for(int variant=0;variant<4;variant++)
            {var read=ReadComponents(engine,image,parts,pageWords,registry,variant,cancellation);if(read is not null) output.Add(read);}
        }
        return output;
    }

    private static MarketWord? ReadComponents(TesseractEngine engine,PixelImage image,MarketTitleParts parts,
        IReadOnlyList<MarketWord> pageWords,IReadOnlyList<VerifiedAmmoItem> registry,int variant,CancellationToken cancellation,string scope="components")
    {
        (string Text,double Confidence,string Hash) Read(System.Drawing.Rectangle bounds,string alphabet,int mode=7)
        {
            cancellation.ThrowIfCancellationRequested();
            engine.SetVariable("tessedit_char_whitelist",alphabet);
            var prepared=Prepare(image.Crop(bounds),variant is 0 or 3?4:3,variant is 1 or 3,cancellation,140);
            byte[] pgm=Pad(prepared,variant==2?30:12).Pgm();
            using var pix=Pix.LoadFromMemory(pgm);using var page=engine.Process(pix,(PageSegMode)mode);
            using var iterator=page.GetIterator();iterator.Begin();var confidences=new List<double>();
            do
            {
                if(!string.IsNullOrWhiteSpace(iterator.GetText(PageIteratorLevel.Word)))
                    confidences.Add(iterator.GetConfidence(PageIteratorLevel.Word)/100d);
            }while(iterator.Next(PageIteratorLevel.Word));
            return (page.GetText().Trim(),confidences.DefaultIfEmpty(0).Min(),Convert.ToHexString(SHA256.HashData(pgm))+":"+mode);
        }
        try
        {
            var inputs=pageWords.Where(w=>w.Scope=="page").Select(w=>w.InputIdentity).Distinct().Order(StringComparer.Ordinal).ToArray();
            string? preferred=inputs.ElementAtOrDefault(variant);
            MarketWord? Source(System.Drawing.Rectangle bounds)=>preferred is null?null:pageWords.FirstOrDefault(w=>w.Scope=="page"
                && w.InputIdentity==preferred && w.Confidence>=.80 && Math.Abs(w.Bounds.Left-bounds.Left)<=3
                && Math.Abs(w.Bounds.Top-bounds.Top)<=3 && Math.Abs(w.Bounds.Width-bounds.Width)<=Math.Max(4,bounds.Height*.5));
            var prefixes=registry.Select(i=>MarketRecognition.Normalize(i.FullName.Split(' ')[0])).ToHashSet(StringComparer.Ordinal);
            var calSource=Source(parts.Calibre);
            var calibre=calSource is not null && prefixes.Contains(MarketRecognition.Normalize(calSource.Text))
                ?(Text:calSource.Text,Confidence:calSource.Confidence,Hash:calSource.InputIdentity)
                :Read(parts.Calibre,parts.Calibre.Width<parts.Calibre.Height*3?FullAlphabet:"0123456789xX.,/mMrR×");
            if(string.IsNullOrWhiteSpace(calibre.Text)) return null;
            var words=new List<string>{calibre.Text};var hashes=new List<string>{calibre.Hash};double confidence=calibre.Confidence;
            var evidence=new List<MarketPiece>{new("calibre",calibre.Text,calibre.Confidence,calibre.Hash,parts.Calibre)};
            int index=0;
            foreach(var word in parts.Words)
            {
                string role="word-"+index++;
                string? format=MarketTitleParts.CodeAlphabet(word.Text,calibre.Text,registry);
                bool numeric=format is not null && format.Contains('0');
                var source=Source(word.Bounds);
                var split=numeric?MarketGlyphRuns.SplitNumeric(image,word.Bounds,
                    word.Text.Count(c=>char.IsAsciiLetterOrDigit(c) || c=='@'),format!.TakeWhile(char.IsAsciiLetter).Count()):null;
                (string Text,double Confidence,string Hash) read;
                if(source is not null && (!numeric || source.Text[format!.TakeWhile(char.IsAsciiLetter).Count()..].All(char.IsAsciiDigit)))
                {
                    read=(source.Text,source.Confidence,source.InputIdentity);
                    evidence.Add(new(role,read.Text,read.Confidence,read.Hash,source.Bounds));
                }
                else if(split is not null)
                {
                    int stem=format!.TakeWhile(char.IsAsciiLetter).Count();
                    var origin=source??word;
                    var prefix=origin.Confidence>=.80 && origin.Text.Length>=stem
                        ?(Text:origin.Text[..stem],Confidence:origin.Confidence,Hash:origin.InputIdentity)
                        :Read(split.Value.Prefix,"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz",7);
                    var digits=Read(split.Value.Digits,"0123456789",7);
                    read=(prefix.Text+digits.Text,Math.Min(prefix.Confidence,digits.Confidence),prefix.Hash+"|"+digits.Hash);
                    evidence.Add(new(role+"-prefix",prefix.Text,prefix.Confidence,prefix.Hash,split.Value.Prefix));
                    evidence.Add(new(role+"-digits",digits.Text,digits.Confidence,digits.Hash,split.Value.Digits));
                }
                else
                {
                    read=Read(word.Bounds,numeric?FullAlphabet:format??FullAlphabet,7);
                    evidence.Add(new(role,read.Text,read.Confidence,read.Hash,word.Bounds));
                }
                if(format is not null)
                {
                    int Count(string text)=>text.Count(c=>char.IsAsciiLetterOrDigit(c) || c=='@');
                    if(Count(read.Text)!=Count(word.Text)) return null;
                }
                if(string.IsNullOrWhiteSpace(read.Text)) return null;
                words.Add(read.Text);hashes.Add(read.Hash);confidence=Math.Min(confidence,read.Confidence);
            }
            return new(parts.Band,string.Join(" ",words),confidence,
                Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(string.Join("|",hashes)))),scope,evidence);
        }
        finally {engine.SetVariable("tessedit_char_whitelist",FullAlphabet);}
    }
}
