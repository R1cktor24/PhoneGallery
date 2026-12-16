using System;
using System.IO;
using System.Linq;
using System.Threading;
using PhoneGallery;

internal static class DuplicateChecks
{
    static MediaItem FileItem(string folder, string id, long? bytes, MediaKind kind = MediaKind.Image)
        => new MediaItem { Folder = folder, Id = id, Bytes = bytes, Kind = kind };

    sealed class SampleReader : IContentReader
    {
        public long ReadContent(MediaItem item, Stream sink, CancellationToken token)
        {
            if (item.Id == "unreadable") throw new IOException();
            byte[] data = new byte[] { 1, 2, (byte)(item.Id == "different" ? 9 : 3) };
            int length = item.Id == "truncated" ? 2 : 3;
            sink.Write(data, 0, length);
            return length;
        }
    }

    internal static void Run(Action<bool,string> check)
    {
        var items = new[] {
            FileItem("A","one",3),FileItem("A","two",3),FileItem("A","three",3),
            FileItem("A","different",3),FileItem("A","unreadable",3),FileItem("A","truncated",3),
            FileItem("A","unknown",null),FileItem("A","empty",0),FileItem("A","video",3,MediaKind.Video),
            FileItem("B","other",3),FileItem("A","unique",9)
        };
        var scan = new DuplicateCheck(items);
        check(scan.Count==6 && scan.Bytes==18 && scan.Uncheckable==2,
            "Hash only matching type and length within one folder, omitting empty or unknown sizes");
        var reader = new SampleReader();
        scan.Run(reader,CancellationToken.None,_=>{});
        check(scan.Read==4 && scan.Failed==2 && scan.Copies==2 && scan.Groups.Count==1 &&
            scan.Groups[0].Length==3 && scan.Groups[0].All(f=>f.Id!="different") && items.Length==11,
            "SHA-256 separates equal lengths, counts copies once, rejects short reads and retains all paths");
        bool cancelled=false;
        try { scan.Run(reader,new CancellationToken(true),_=>{}); }
        catch (OperationCanceledException) { cancelled=true; }
        check(cancelled && scan.Copies==0 && scan.Groups.Count==0,"Cancellation clears the previous duplicate check");
    }
}
