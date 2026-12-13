using System.Runtime.InteropServices;
namespace GoPresenter.Helpers;

public sealed record MusicAudioDevice(string Id, string Name)
{
    public override string ToString() => Name;
}

public static class MusicAudioDevices
{
    public static IReadOnlyList<MusicAudioDevice> Enumerate()
    {
        var devices = new List<MusicAudioDevice> { new("", "Follow Windows default") };
        EnumerateCallback callback = (guid, description, _, _) =>
        {
            if (guid != IntPtr.Zero)
            {
                string id = Marshal.PtrToStructure<Guid>(guid).ToString("B");
                if (!devices.Any(d => Same(d.Id, id))) devices.Add(new(id, Marshal.PtrToStringUni(description) ?? "Audio output"));
            }
            return true;
        };
        Marshal.ThrowExceptionForHR(DirectSoundEnumerateW(callback, IntPtr.Zero));
        GC.KeepAlive(callback);
        return devices;
    }
    public static bool Same(string? a, string? b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
    public static bool IsAvailable(string id, IReadOnlyList<MusicAudioDevice> devices) => devices.Any(d => Same(d.Id, id));
    public static bool CanCue(string musicId, string cueId) => musicId.Length > 0 && cueId.Length > 0 && !Same(musicId, cueId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumerateCallback(IntPtr guid, IntPtr description, IntPtr module, IntPtr context);
    [DllImport("dsound.dll", ExactSpelling = true)]
    private static extern int DirectSoundEnumerateW(EnumerateCallback callback, IntPtr context);
}
