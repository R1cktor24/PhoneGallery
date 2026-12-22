using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media.Imaging;
using PhoneGallery.Wpd;

namespace PhoneGallery
{
    internal sealed class DeviceInfo
    {
        public string Id, Name;
        public override string ToString() => Name;
    }

    internal sealed class PhoneSource : ISource, IContentReader
    {
        const string ObjectFormat = "EF6B490D-5CD8-437A-AFFC-DA8B60EE4A3C";
        const string ClientFormat = "204D9F0C-2292-4080-9F42-40664E70F859";
        static Key DisplayName = new Key(ObjectFormat, 4), PersistentId = new Key(ObjectFormat, 5), FileName = new Key(ObjectFormat, 12),
            Hidden = new Key(ObjectFormat, 9), SystemFile = new Key(ObjectFormat, 10),
            Size = new Key(ObjectFormat, 11), ContentType = new Key(ObjectFormat, 7),
            Created = new Key(ObjectFormat, 18), Modified = new Key(ObjectFormat, 19), Authored = new Key(ObjectFormat, 20),
            ClientName = new Key(ClientFormat, 2), Access = new Key(ClientFormat, 9),
            DefaultResource = new Key("E81E79BE-34F0-41BF-B53F-F1A06AE87842", 0),
            Thumb = new Key("C7C407BA-98FA-46B5-9960-23FEC124CFDE", 0);
        static readonly Guid Folder = new Guid("27E2E392-A111-48E0-AB0C-E17705A05F85"),
            Functional = new Guid("99ED0160-17FF-4C44-9D98-1D7A6F941921"),
            Image = new Guid("EF2107D5-A52A-4243-A26B-62D4176D7603"),
            Video = new Guid("9261B03C-3D78-4519-85E3-02C5E1F50BB9");

        public string Root => "DEVICE";
        public string DeviceId { get; }
        IDevice device;
        IContent content;
        IProperties properties;
        IKeys keys;
        bool opened;
        public int Roots { get; private set; }

        static T Create<T>(string clsid) => (T)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(clsid), true));
        static void Release(object obj) { if (obj != null) Marshal.ReleaseComObject(obj); }

        // The caller must free each COM string as well as the pointer array.
        sealed class Strings : IDisposable
        {
            public readonly IntPtr Pointer;
            readonly int capacity;
            public Strings(uint count)
            {
                capacity = checked((int)count);
                Pointer = Marshal.AllocCoTaskMem(checked(capacity * IntPtr.Size));
                for (int i = 0; i < capacity; i++) Marshal.WriteIntPtr(Pointer, i * IntPtr.Size, IntPtr.Zero);
            }
            public IEnumerable<string> Read(uint count)
            {
                if (count > capacity) throw new IOException("Список пристроїв змінився. Онови його.");
                for (int i = 0; i < count; i++)
                {
                    var ptr = Marshal.ReadIntPtr(Pointer, i * IntPtr.Size);
                    if (ptr == IntPtr.Zero) throw new IOException("Порожній ідентифікатор WPD.");
                    yield return Marshal.PtrToStringUni(ptr);
                }
            }
            public void Dispose()
            {
                for (int i = 0; i < capacity; i++)
                    Marshal.FreeCoTaskMem(Marshal.ReadIntPtr(Pointer, i * IntPtr.Size));
                Marshal.FreeCoTaskMem(Pointer);
            }
        }

        static string DeviceName(IManager manager, string id)
        {
            uint length = 1024;
            var buffer = Marshal.AllocCoTaskMem(2048);
            try
            {
                try { manager.GetDeviceFriendlyName(id, buffer, ref length); }
                catch (COMException) { length = 1024; manager.GetDeviceDescription(id, buffer, ref length); }
                return length > 0 ? Marshal.PtrToStringUni(buffer, (int)Math.Min(length, 1024u)).TrimEnd('\0') : "";
            }
            catch (COMException) { return ""; }
            finally { Marshal.FreeCoTaskMem(buffer); }
        }

        public static List<DeviceInfo> Find()
        {
            var results = new List<DeviceInfo>();
            var manager = Create<IManager>("0af10cec-2ecd-4b92-9581-34f6ae0637f3");
            try
            {
                manager.RefreshDeviceList();
                uint count = 0;
                manager.GetDevices(IntPtr.Zero, ref count);
                if (count == 0) return results;
                using (var ids = new Strings(count))
                {
                    manager.GetDevices(ids.Pointer, ref count);
                    foreach (var id in ids.Read(count))
                    {
                        string name = DeviceName(manager, id);
                        if (name.Length <= 3 && name.Length >= 2 && name[1] == ':') continue;
                        if (string.IsNullOrWhiteSpace(name)) name = "Пристрій WPD " + (results.Count + 1);
                        results.Add(new DeviceInfo { Id = id, Name = name });
                    }
                }
                return results;
            }
            finally { Release(manager); }
        }

        internal static IValues Options()
        {
            var options = Create<IValues>("0c15d503-d017-47ce-9016-7b3f978721cc");
            options.SetString(ref ClientName, "Phone Gallery");
            options.SetUInt(ref Access, 0x80000000); // GENERIC_READ only
            return options;
        }

        public PhoneSource(string id)
        {
            DeviceId = id;
            try
            {
                device = Create<IDevice>("f7c0039a-4762-488a-b4b3-760ef9a1ba9b");
                var options = Options();
                try { device.Open(id, options); opened = true; }
                finally { Release(options); }
                device.Content(out content);
                content.Properties(out properties);
                keys = Create<IKeys>("de2d022d-2480-43be-97f0-d1fa2cf98f4f");
                keys.Add(ref FileName); keys.Add(ref DisplayName); keys.Add(ref PersistentId); keys.Add(ref ContentType); keys.Add(ref Size);
                keys.Add(ref Hidden); keys.Add(ref SystemFile);
                keys.Add(ref Created); keys.Add(ref Modified); keys.Add(ref Authored);
            }
            catch { Dispose(); throw; }
        }

        static DateTime? ReadDate(IValues data, ref Key key)
        {
            if (data.GetValue(ref key, out PropertyValue value) < 0) return null;
            try
            {
                // VT_DATE carries a wall clock without a time zone. VT_FILETIME is UTC.
                if (value.Type == (ushort)VarEnum.VT_DATE && value.Date != 0)
                    return MediaDates.Valid(DateTime.FromOADate(value.Date).ToUniversalTime());
                if (value.Type == (ushort)VarEnum.VT_FILETIME && value.FileTime > 0)
                    return MediaDates.Valid(DateTime.FromFileTimeUtc(value.FileTime));
                return null;
            }
            catch (ArgumentException) { return null; }
            finally { PropertyValue.PropVariantClear(ref value); }
        }

        internal static Entry Parse(string id, IValues data)
        {
            bool typed = data.GetGuid(ref ContentType, out Guid kind) >= 0 && kind != Guid.Empty;
            var entry = new Entry { Id = id, Container = kind == Folder || kind == Functional,
                Hint = kind == Image ? MediaKind.Image : kind == Video ? MediaKind.Video : MediaKind.Other };
            if (data.GetString(ref FileName, out string name) < 0 || string.IsNullOrEmpty(name))
                data.GetString(ref DisplayName, out name);
            if (string.IsNullOrWhiteSpace(name)) throw new IOException("Об’єкт без назви.");
            entry.Name = name;
            entry.Hidden = (data.GetBool(ref Hidden, out int hidden) >= 0 && hidden != 0) ||
                           (data.GetBool(ref SystemFile, out int system) >= 0 && system != 0);
            if (data.GetULong(ref Size, out ulong value) >= 0 && value <= long.MaxValue)
                entry.Bytes = (long)value;
            else if (data.GetUInt(ref Size, out uint small) >= 0) entry.Bytes = small;
            if (!typed && !entry.Bytes.HasValue && Formats.Identify(name, entry.Hint) == MediaKind.Other)
                entry.Container = true; // Some drivers omit the folder type.
            if (entry.Container)
            {
                if (data.GetString(ref PersistentId, out string persistentId) >= 0)
                    entry.PersistentId = persistentId;
            }
            else
                entry.Dates = new MediaDates(ReadDate(data, ref Created), ReadDate(data, ref Modified), ReadDate(data, ref Authored));
            return entry;
        }

        public IEnumerable<Entry> Children(string id, Action<string> warn, CancellationToken token)
        {
            content.EnumObjects(0, id, IntPtr.Zero, out IIds children);
            try
            {
                const uint batch = 48;
                int failures = 0;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    using (var names = new Strings(batch))
                    {
                        uint fetched = 0;
                        int status = children.Next(batch, names.Pointer, ref fetched);
                        if (status < 0) Marshal.ThrowExceptionForHR(status);
                        foreach (var child in names.Read(fetched))
                        {
                            token.ThrowIfCancellationRequested();
                            Entry entry;
                            try
                            {
                                properties.GetValues(child, keys, out IValues data);
                                try { entry = Parse(child, data); }
                                finally { Release(data); }
                                failures = 0;
                            }
                            catch (Exception ex) when (Catalog.Recoverable(ex))
                            {
                                warn("Не вдалося прочитати об’єкт · " + ex.Message);
                                if (++failures >= 8) throw new IOException("Перевір підключення телефона.", ex);
                                continue;
                            }
                            if (id == Root && entry.Container) Roots++;
                            yield return entry;
                        }
                        if (status == 1 || fetched == 0) break;
                    }
                }
            }
            finally { Release(children); }
        }

        public BitmapSource Preview(string id)
        {
            using (var stream = OpenResource(id, Thumb, 4 * 1024 * 1024))
                return FolderSource.Decode(stream);
        }

        public Comparison ReadReport(ExportFile report, Catalog catalog)
        {
            const int limit = 128 * 1024 * 1024;
            if (!catalog.Reports.Contains(report) || report.Bytes > limit)
                throw new InvalidDataException("Перевір вибраний список і його розмір.");
            using (var stream = OpenResource(report.Id, DefaultResource, limit))
            {
                if (report.Bytes.HasValue && stream.Length != report.Bytes.Value)
                    throw new InvalidDataException("Список змінився або передався не повністю. Повтори сканування.");
                return Comparison.Read(stream, catalog);
            }
        }

        private MemoryStream OpenResource(string id, Key key, int limit)
        {
            var memory = new MemoryStream();
            try
            {
                ReadResource(id, key, memory, limit, CancellationToken.None);
                memory.Position = 0;
                return memory;
            }
            catch { memory.Dispose(); throw; }
        }

        public long ReadContent(MediaItem item, Stream sink, CancellationToken token) =>
            ReadResource(item.Id, DefaultResource, sink, item.Bytes.Value, token);

        private long ReadResource(string id, Key key, Stream sink, long limit, CancellationToken token)
        {
            content.Transfer(out IResources resources);
            try
            {
                uint optimal = 0;
                resources.GetStream(id, ref key, 0, ref optimal, out var stream);
                var count = Marshal.AllocCoTaskMem(4);
                try
                {
                    long total = 0;
                    byte[] buffer = new byte[Math.Max(32768, Math.Min((long)optimal, 256 * 1024))];
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        stream.Read(buffer, buffer.Length, count);
                        int read = Marshal.ReadInt32(count);
                        if (read == 0) return total;
                        if (read < 0 || read > buffer.Length || read > limit - total)
                            throw new InvalidDataException("Перевищено допустимий розмір ресурсу.");
                        sink.Write(buffer, 0, read);
                        total += read;
                    }
                }
                finally { Marshal.FreeCoTaskMem(count); Release(stream); }
            }
            finally { Release(resources); }
        }

        public void Dispose()
        {
            Release(keys); Release(properties); Release(content);
            if (opened) { try { device.Close(); } catch (COMException) { } }
            Release(device);
            opened = false; keys = null; properties = null; content = null; device = null;
        }
    }
}
