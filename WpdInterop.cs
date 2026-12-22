using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace PhoneGallery.Wpd
{
    // Keep unused methods in place to preserve the COM vtable layout.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct Key
    {
        public Guid Format;
        public uint Id;
        public Key(string format, uint id) { Format = new Guid(format); Id = id; }
    }

    // One PROPVARIANT needs 24 bytes on x64, including its largest union member.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropertyValue
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public double Date;
        [FieldOffset(8)] public long FileTime;

        [DllImport("ole32.dll")]
        internal static extern int PropVariantClear(ref PropertyValue value);
    }

    [ComImport, Guid("a1567595-4c2f-4574-a6fa-ecef917b9a40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IManager
    {
        void GetDevices(IntPtr ids, ref uint count);
        void RefreshDeviceList();
        void GetDeviceFriendlyName([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr buffer, ref uint count);
        void GetDeviceDescription([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr buffer, ref uint count);
    }

    [ComImport, Guid("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDevice
    {
        void Open([MarshalAs(UnmanagedType.LPWStr)] string id, IValues options);
        void UnusedSendCommand();
        void Content(out IContent content);
        void UnusedCapabilities();
        void UnusedCancel();
        void Close();
    }

    [ComImport, Guid("6a96ed84-7c73-4480-9938-bf5af477d426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IContent
    {
        void EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parent, IntPtr filter, out IIds ids);
        void Properties(out IProperties properties);
        void Transfer(out IResources resources);
    }

    [ComImport, Guid("10ece955-cf41-4728-bfa0-41eedf1bbf19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IIds
    {
        [PreserveSig] int Next(uint requested, IntPtr buffer, ref uint fetched);
    }

    [ComImport, Guid("7f6d695c-03df-4439-a809-59266beee3a6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IProperties
    {
        void UnusedSupported();
        void UnusedAttributes();
        void GetValues([MarshalAs(UnmanagedType.LPWStr)] string id, IKeys keys, out IValues values);
    }

    [ComImport, Guid("fd8878ac-d841-4d17-891c-e6829cdb6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IResources
    {
        void UnusedSupported();
        void UnusedAttributes();
        void GetStream([MarshalAs(UnmanagedType.LPWStr)] string id, ref Key key, uint mode, ref uint size, out IStream stream);
    }

    [ComImport, Guid("dada2357-e0ad-492e-98db-dd61c53ba353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IKeys
    {
        void UnusedCount();
        void UnusedAt();
        void Add(ref Key key);
    }

    [ComImport, Guid("6848f6f2-3155-4f86-b6f5-263eeeab3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IValues
    {
        void UnusedCount(); void UnusedAt();
        void SetValue(ref Key key, ref PropertyValue value);
        [PreserveSig] int GetValue(ref Key key, out PropertyValue value);
        void SetString(ref Key key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int GetString(ref Key key, [MarshalAs(UnmanagedType.LPWStr)] out string value);
        void SetUInt(ref Key key, uint value);
        [PreserveSig] int GetUInt(ref Key key, out uint value);
        void UnusedSetInt(); void UnusedGetInt();
        void SetULong(ref Key key, ulong value);
        [PreserveSig] int GetULong(ref Key key, out ulong value);
        void UnusedSetLong(); void UnusedGetLong();
        void UnusedSetFloat(); void UnusedGetFloat();
        void UnusedSetError(); void UnusedGetError();
        void UnusedSetKey(); void UnusedGetKey();
        void SetBool(ref Key key, int value);
        [PreserveSig] int GetBool(ref Key key, out int value);
        void UnusedSetObject(); void UnusedGetObject();
        void SetGuid(ref Key key, ref Guid value);
        [PreserveSig] int GetGuid(ref Key key, out Guid value);
    }
}
