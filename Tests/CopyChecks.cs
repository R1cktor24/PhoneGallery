using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using PhoneGallery;

internal static class CopyChecks
{
    sealed class Reader : IContentReader
    {
        readonly Func<Stream,long> read;
        public int Calls;
        public Reader(Func<Stream,long> read) { this.read = read; }
        public long ReadContent(MediaItem item, Stream sink, CancellationToken token)
        {
            Calls++;
            return read(sink);
        }
    }

    static bool Fails<T>(Action action, string message = null) where T : Exception
    {
        try { action(); return false; }
        catch (T ex) { return message == null || ex.Message.Contains(message); }
    }

    internal static void Run(string root, Action<bool,string> check)
    {
        string output = Directory.CreateDirectory(Path.Combine(root, "destination")).FullName;
        string source = Directory.CreateDirectory(Path.Combine(root, "source")).FullName;
        string folder = "DCIM/Camera/Літо/";
        string name = "clip.mp4";
        string path = Path.Combine(source, folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var bytes = new byte[1024 * 1024 + 17];
        new Random(42).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        var catalog = new Catalog();
        using (var files = new FolderSource(source))
        {
            catalog.Scan(files, CancellationToken.None, (a,b) => { });
            var item = catalog.Items.Single();
            string target = Path.Combine(output, name);
            var writes = new List<long>();
            var reads = new List<long>();
            bool hidden = true;
            var result = VerifiedCopy.Run(files, item, output, CancellationToken.None, (stage, n) => {
                hidden &= !File.Exists(target);
                (stage == CopyStage.Writing ? writes : reads).Add(n);
            });
            check(result.FilePath == target && File.ReadAllBytes(target).SequenceEqual(bytes) &&
                File.ReadAllBytes(path).SequenceEqual(bytes), "Copy nested media directly into the chosen folder and retain the original");
            check(Directory.GetFileSystemEntries(output).SequenceEqual(new[] { target }),
                "Do not create DCIM or any other subdirectory");
            using (var hash = SHA256.Create())
                check(result.SourceHash == BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "") &&
                    result.CopyHash == result.SourceHash, "Both digests match an independent SHA-256 calculation");
            bool Streamed(List<long> values) => values.Count > 3 && values.First() == 0 &&
                values.Last() == bytes.Length && values.SequenceEqual(values.OrderBy(v => v));
            check(hidden && Streamed(writes) && Streamed(reads), "Stream both passes and hide the final path until verified");
            check(Fails<CopyException>(() => VerifiedCopy.Run(files, item, Path.GetDirectoryName(path), CancellationToken.None, (s,n) => { })) &&
                File.ReadAllBytes(path).SequenceEqual(bytes), "Reject copying onto the source itself");

            var download = Directory.CreateDirectory(Path.Combine(source, "Download")).FullName;
            string other = Path.Combine(download, name);
            File.WriteAllBytes(other, new byte[] { 1, 2, 3 });
            string photo = Path.Combine(download, "літо.jpg");
            File.WriteAllBytes(photo, new byte[] { 4, 5, 6 });
            var refreshed = new Catalog();
            refreshed.Scan(files, CancellationToken.None, (a,b) => { });
            var duplicate = refreshed.Items.Single(i => i.Id == other);
            check(Fails<CopyException>(() => VerifiedCopy.Run(files, duplicate, output, CancellationToken.None, (s,n) => { }), "зайняте") &&
                File.ReadAllBytes(target).SequenceEqual(bytes) && Directory.GetFileSystemEntries(output).Length == 1,
                "A Download file cannot replace or rename a same-named copy from DCIM");
            var picture = refreshed.Items.Single(i => i.Id == photo);
            var saved = VerifiedCopy.Run(files, picture, output, CancellationToken.None, (s,n) => { });
            check(saved.FilePath == Path.Combine(output, "літо.jpg") && !Directory.EnumerateDirectories(output).Any() &&
                File.ReadAllBytes(saved.FilePath).SequenceEqual(File.ReadAllBytes(photo)),
                "Save Download and DCIM media side by side using their original file names");
        }

        string empty = Directory.CreateDirectory(Path.Combine(root, "failures")).FullName;
        var sample = new MediaItem { Name = "image.jpg", RelativeFolder = "", Bytes = 3, Kind = MediaKind.Image };
        var data = new byte[] { 0x61, 0x62, 0x63 };
        var normal = new Reader(s => { s.Write(data, 0, 3); return 3; });
        string final = Path.Combine(empty, sample.Name);
        string sentinel = Path.Combine(empty, ".phonegallery-unrelated.part");
        File.WriteAllText(sentinel, "keep");
        bool Clean() => Directory.GetFiles(empty).SingleOrDefault() == sentinel && File.ReadAllText(sentinel) == "keep";
        string Temporary() => Directory.GetFiles(empty, "*.part").Single(p => p != sentinel);
        VerifiedCopy Copy(IContentReader reader, Action<CopyStage,long> progress = null, CancellationToken token = default)
            => VerifiedCopy.Run(reader, sample, empty, token, progress ?? ((s,n) => { }));

        check(Fails<IOException>(() => Copy(new Reader(s => { s.WriteByte(9); throw new IOException("USB"); })), "USB")
            && Clean(), "Disconnect after partial data cleans only this transfer");
        check(Fails<CopyException>(() => Copy(new Reader(s => { s.Write(data, 0, 2); return 2; }))) && Clean(),
            "Reject a truncated source");
        check(Fails<CopyException>(() => Copy(new Reader(s => { s.Write(data, 0, 2); return 3; }))) && Clean(),
            "Count actual bytes independently of the source's return value");
        check(Fails<CopyException>(() => Copy(new Reader(s => { s.Write(data, 0, 3); s.WriteByte(1); return 4; }))) && Clean(),
            "Abort when the source exceeds its scanned length");
        foreach (var phase in new[] { CopyStage.Writing, CopyStage.Verifying })
        using (var stop = new CancellationTokenSource())
        {
            check(Fails<OperationCanceledException>(() => Copy(normal, (stage,n) => {
                if (stage == phase && n > 0) stop.Cancel();
            }, stop.Token)) && Clean(), "Cancellation before publication during " + phase);
        }
        check(Fails<CopyException>(() => Copy(normal, (stage,n) => {
            if (stage == CopyStage.Verifying && n == 0) File.WriteAllBytes(Temporary(), new byte[] { 0, 0, 0 });
        }), "SHA-256") && Clean(), "Reopen the saved file and detect same-length corruption");
        check(Fails<CopyException>(() => Copy(normal, (stage,n) => {
            if (stage == CopyStage.Verifying && n == 0) File.WriteAllBytes(Temporary(), new byte[] { 1 });
        }), "Розмір") && Clean(), "Detect a truncated copy before publishing");

        foreach (long at in new long[] { 0, 3 })
        using (var stop = new CancellationTokenSource())
        {
            bool blocked = false;
            check(Fails<OperationCanceledException>(() => Copy(normal, (stage,n) => {
                if (stage != CopyStage.Verifying || n != at) return;
                var temp = Temporary();
                try { File.Move(temp, Path.Combine(empty, "moved.part")); }
                catch (IOException) { blocked = true; }
                stop.Cancel();
            }, stop.Token)) && blocked && Clean(), "Block renaming the temporary copy at verification byte " + at);
        }

        int calls = normal.Calls;
        foreach (long? size in new long?[] { null, 0, -1, long.MaxValue })
        {
            sample.Bytes = size;
            check(Fails<CopyException>(() => Copy(normal), size == long.MaxValue ? "місця" : "розмір") &&
                normal.Calls == calls && Clean(), "Check invalid size or insufficient space before reading " + (size?.ToString() ?? "unknown"));
        }
        sample.Bytes = 3;
        bool Invalid(string leaf)
        {
            sample.Name = leaf;
            return Fails<CopyException>(() => Copy(normal)) && normal.Calls == calls && Clean();
        }
        check(new[] { @"..\out.jpg", "/out.jpg", @"D:\out.jpg", @"dir\out.jpg", "DCIM/out.jpg", "Download/../out.jpg" }
            .All(Invalid), "Reject directory components and absolute paths embedded in a file name");
        check(new[] { "a:b.png", "CON.jpg", "LPT¹.png", "bad?.jpg", "photo.jpg.exe", "name.jpg ", "name.jpg.", null }
            .All(Invalid), "Reject unsafe or unrecognized file names before opening the source");
        sample.Name = "image.jpg";
        check(Fails<IOException>(() => Copy(normal, (stage,n) => {
            if (stage == CopyStage.Verifying && n > 0) File.WriteAllText(final, "existing");
        })) && File.ReadAllText(final) == "existing" && Directory.GetFiles(empty).Length == 2,
            "Keep a file that appears during verification");
        calls = normal.Calls;
        check(Fails<CopyException>(() => Copy(normal)) && normal.Calls == calls && File.ReadAllText(final) == "existing",
            "An existing destination prevents even starting the transfer");
    }
}
