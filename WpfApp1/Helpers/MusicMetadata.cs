using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace GoPresenter.Helpers;

internal sealed record MusicMetadata(string Title, string Artist, string Album, string Genre,
    string Format, TimeSpan Duration, string AudioDetails)
{
    public static MusicMetadata FromPath(string path) => new(
        Path.GetFileNameWithoutExtension(path), "", "", "", Path.GetExtension(path).TrimStart('.').ToUpperInvariant(), TimeSpan.Zero, "");

    public static MusicMetadata Read(string path)
    {
        var fallback = FromPath(path);
        if (!File.Exists(path)) return fallback;
        try
        {
            Guid iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreFromParsingName(path, IntPtr.Zero, 0, ref iid, out var store) < 0) return fallback;
            try
            {
                string ReadValue(string name)
                {
                    if (PSGetPropertyKeyFromName("System." + name, out var key) < 0 ||
                        store.GetValue(ref key, out var value) < 0) return "";
                    try
                    {
                        if (PropVariantToStringAlloc(ref value, out var pointer) < 0) return "";
                        try { return Marshal.PtrToStringUni(pointer) ?? ""; }
                        finally { Marshal.FreeCoTaskMem(pointer); }
                    }
                    finally { PropVariantClear(ref value); }
                }

                var title = ReadValue("Title");
                var duration = ReadNumber(store, "Media.Duration");
                var details = new List<string>();
                long bitrate = ReadNumber(store, "Audio.EncodingBitrate");
                long rate = ReadNumber(store, "Audio.SampleRate");
                long channels = ReadNumber(store, "Audio.ChannelCount");
                if (bitrate > 0) details.Add($"{bitrate / 1000} kbps");
                if (rate > 0) details.Add($"{rate / 1000.0:0.##} kHz");
                if (channels > 0) details.Add(channels == 1 ? "Mono" : channels == 2 ? "Stereo" : $"{channels} channels");
                return fallback with
                {
                    Title = string.IsNullOrWhiteSpace(title) ? fallback.Title : title,
                    Artist = ReadValue("Music.Artist"),
                    Album = ReadValue("Music.AlbumTitle"),
                    Genre = ReadValue("Music.Genre"),
                    Duration = TimeSpan.FromTicks(Math.Max(0, duration)),
                    AudioDetails = string.Join(" · ", details)
                };
            }
            finally { Marshal.ReleaseComObject(store); }
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidCastException) { return fallback; }
    }

    private static long ReadNumber(IPropertyStore store, string name)
    {
        if (PSGetPropertyKeyFromName("System." + name, out var key) < 0 || store.GetValue(ref key, out var value) < 0) return 0;
        try { return value.Type is 19 or 21 ? value.Number : 0; }
        finally { PropVariantClear(ref value); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey { public Guid Format; public uint Id; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropertyVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public long Number;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropertyVariant value);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr context, uint flags, ref Guid iid, out IPropertyStore store);
    [DllImport("propsys.dll", CharSet = CharSet.Unicode)]
    private static extern int PSGetPropertyKeyFromName(string name, out PropertyKey key);
    [DllImport("propsys.dll")] private static extern int PropVariantToStringAlloc(ref PropertyVariant value, out IntPtr text);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropertyVariant value);
}
