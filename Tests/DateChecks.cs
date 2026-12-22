using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhoneGallery;
using PhoneGallery.Wpd;

internal static class DateChecks
{
    static void CheckDeviceDates(Action<bool,string> check)
    {
        const string format = "EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C";
        var name = new Key(format,12);
        var created = new Key(format,18);
        var modified = new Key(format,19);
        var authored = new Key(format,20);
        var values = PhoneSource.Options();
        try
        {
            values.SetString(ref name, "sample.jpg");
            check(!PhoneSource.Parse("1",values).Dates.GalleryUtc.HasValue, "Missing WPD dates remain unknown");
            var wall = new DateTime(2021, 7, 17, 15, 23, 49);
            var utc = new DateTime(2023, 5, 6, 9, 15, 23, DateTimeKind.Utc);
            var date = new PropertyValue { Type = (ushort)VarEnum.VT_DATE, Date = wall.ToOADate() };
            var fileTime = new PropertyValue { Type = (ushort)VarEnum.VT_FILETIME, FileTime = utc.ToFileTimeUtc() };
            values.SetValue(ref created, ref date);
            values.SetValue(ref modified, ref fileTime);
            var parsed = PhoneSource.Parse("1",values).Dates;
            check(parsed.CreatedUtc == wall.ToUniversalTime() && parsed.ModifiedUtc == utc,
                "Native WPD values preserve a local VT_DATE and a UTC VT_FILETIME");
            date.Date = wall.AddDays(-2).ToOADate();
            values.SetValue(ref authored, ref date);
            check(PhoneSource.Parse("1",values).Dates.GalleryUtc == wall.AddDays(-2).ToUniversalTime(),
                "WPD date authored takes precedence over file dates");
            date.Date = 0;
            values.SetValue(ref authored, ref date);
            check(PhoneSource.Parse("1",values).Dates.GalleryUtc == wall.ToUniversalTime(),
                "An empty WPD date falls back to the original creation time");
        }
        finally { Marshal.ReleaseComObject(values); }
    }

    static void MakeJpeg(string path)
    {
        var image = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr24, null, new byte[12], 6);
        var meta = new BitmapMetadata("jpg");
        meta.SetQuery("/app1/ifd/exif/{ushort=36867}", "2020:06:14 18:07:08");
        meta.SetQuery("/app1/ifd/exif/{ushort=36881}", "+03:00");
        meta.SetQuery("/app1/ifd/exif/{ushort=37521}", "321");
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image,null,meta,null));
        using (var file = File.Open(path,FileMode.CreateNew)) encoder.Save(file);
    }

    static void MakeMovieHeader(string path, DateTime timestamp, bool extended)
    {
        long seconds = (long)(timestamp - new DateTime(1904,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;
        using (var writer = new BinaryWriter(File.Open(path, FileMode.CreateNew)))
        {
            void Atom(int size, string name)
            {
                writer.Write(System.Net.IPAddress.HostToNetworkOrder(size));
                writer.Write(System.Text.Encoding.ASCII.GetBytes(name));
            }
            Atom(24,"mdat");
            writer.Write(new byte[16]);
            Atom(extended ? 28 : 24,"moov");
            Atom(extended ? 20 : 16,"mvhd");
            writer.Write(extended ? 1 : 0);
            if (extended) writer.Write(System.Net.IPAddress.HostToNetworkOrder(seconds));
            else writer.Write(System.Net.IPAddress.HostToNetworkOrder(unchecked((int)seconds)));
        }
    }

    internal static void Run(string root, Action<bool,string> check)
    {
        CheckDeviceDates(check);
        var token = CancellationToken.None;
        var source = Directory.CreateDirectory(Path.Combine(root,"dates")).FullName;
        var dest = Directory.CreateDirectory(Path.Combine(root,"dated-copies")).FullName;
        var created = new DateTime(2024,1,2,3,4,5, DateTimeKind.Utc);
        var modified = created.AddDays(10);
        var taken = new DateTime(2020,6,14,15,7,8,321,DateTimeKind.Utc);
        var recorded = new DateTime(2019,7,3,12,23,14,DateTimeKind.Utc);
        MakeJpeg(Path.Combine(source,"camera.jpg"));
        MakeMovieHeader(Path.Combine(source,"video.mp4"),recorded,false);
        MakeMovieHeader(Path.Combine(source,"movie.mov"),recorded.AddDays(1),true);
        File.WriteAllBytes(Path.Combine(source, "screen.png"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(source, "other.mp4"), new byte[] { 0, 0, 0, 1, 0, 0, 0, 0 });
        foreach (var path in Directory.GetFiles(source))
        {
            File.SetCreationTimeUtc(path, created);
            File.SetLastWriteTimeUtc(path, modified);
        }
        var data = new Catalog();
        using (var reader = new FolderSource(source))
        {
            data.Scan(reader,token,(a,b)=>{});
            var plan = new BatchPlan(data.Items.ToArray(), dest, token);
            Task.Run(() => plan.Run(reader,token,(i,row,stage,n,total)=>{})).GetAwaiter().GetResult();
            check(plan.Copied == 5 && plan.Rows.All(r=>!r.DateWarning),
                "All dated test copies are verified and have no timestamp warnings");
            DateTime Created(string name) => File.GetCreationTimeUtc(Path.Combine(dest,name));
            check(Created("camera.jpg") == taken, "EXIF capture time retains subsecond precision and the explicit UTC offset");
            check(Created("video.mp4") == recorded && Created("movie.mov") == recorded.AddDays(1),
                "MP4 and MOV creation dates come from 32-bit and 64-bit movie headers");
            check(Created("screen.png") == created && Created("other.mp4") == created,
                "Use source file dates for screenshots and malformed video headers");
            check(Directory.GetFiles(dest).All(path => File.GetLastWriteTimeUtc(path) == modified &&
                File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.Combine(source,Path.GetFileName(path))))) &&
                Directory.GetFiles(source).All(path=>File.GetCreationTimeUtc(path) == created && File.GetLastWriteTimeUtc(path) == modified),
                "Final files retain original modification times and bytes, source dates stay unchanged");
            string existing = Path.Combine(dest,"screen.png");
            File.SetCreationTimeUtc(existing, modified);
            var repeat = new BatchPlan(data.Items.ToArray(), dest, token);
            repeat.Run(reader,token,(i,row,stage,n,total)=>{});
            check(repeat.Matched == 5 && Created("screen.png") == modified, "A retry never redates existing files");
            var item = data.Items.Single(f => f.Name == "screen.png");
            item.Dates = new MediaDates(null,modified);
            var fallback = VerifiedCopy.Run(reader,item,dest,token,(s,n)=>{},"fallback.png");
            check(fallback.DateWarning == null && Created("fallback.png") == modified, "Modification time alone supplies a usable gallery date");
            item.Dates = default;
            var missing = VerifiedCopy.Run(reader,item,dest,token,(s,n)=>{},"missing.png");
            check(missing.DateWarning != null && missing.SourceHash == missing.CopyHash && missing.GalleryUtc == null,
                "Report an unknown date separately from successful byte verification");
        }
    }
}
