using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace GoPresenter.Helpers;

internal static class SpotifyWindowsOutput
{
    public static void OpenDesktop()
    {
        Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true });
    }

    public static string ApplyMusicOutput(string musicOutputId)
    {
        var output = ResolveOutput(musicOutputId, VideoAudioRouting.Enumerate());
        uint[] sessions = FindSessions(IsSpotifyDesktop);
        if (sessions.Length == 0)
            throw new InvalidOperationException("Open Spotify for Windows and start a track before applying the output.");
        if (sessions.Length != 1)
            throw new InvalidOperationException("Windows found multiple Spotify desktop audio sessions. Choose Spotify’s output in Windows Volume mixer.");
        ApplyPolicy(sessions[0], output);
        return output.Name;
    }

    public static (string Name, Action Restore) ApplyWebOutput(string musicOutputId, IReadOnlySet<uint> browserProcesses)
    {
        var output = ResolveOutput(musicOutputId, VideoAudioRouting.Enumerate());
        uint[] sessions = FindSessions(browserProcesses.Contains);
        if (sessions.Length == 0)
            throw new InvalidOperationException("Start a track in the Spotify tab, then choose Use music output.");
        if (sessions.Length != 1)
            throw new InvalidOperationException("Windows found multiple Spotify web audio sessions. Choose the output in Volume mixer.");
        return (output.Name, ApplyPolicy(sessions[0], output));
    }

    private static uint[] FindSessions(Func<uint, bool> belongsToPlayer)
    {
        using var enumerator = new MMDeviceEnumerator();
        var sessions = new HashSet<uint>();
        foreach (var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using var ownedEndpoint = endpoint;
            var endpointSessions = endpoint.AudioSessionManager.Sessions;
            for (int index = 0; index < endpointSessions.Count; index++)
            {
                using var session = endpointSessions[index];
                if (belongsToPlayer(session.GetProcessID)) sessions.Add(session.GetProcessID);
            }
        }
        return sessions.ToArray();
    }

    private static Action ApplyPolicy(uint pid, VideoAudioDevice output)
    {
        int[] roles = [0, 1];
        var previous = roles.Select(role => ProcessAudioPolicy.Get(pid, role) ?? "").ToArray();
        var changed = new List<int>(roles.Length);
        try
        {
            foreach (int role in roles)
            {
                ProcessAudioPolicy.Set(pid, role, output.Id);
                changed.Add(role);
                string? applied = ProcessAudioPolicy.Get(pid, role);
                if (!MatchesPolicy(applied, output.Id))
                    throw new InvalidOperationException("Windows did not confirm the Spotify output.");
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            bool restored = true;
            foreach (int role in changed)
            {
                try { ProcessAudioPolicy.Set(pid, role, previous[role]); }
                catch { restored = false; }
            }
            string message = restored
                ? $"Windows could not apply {output.Name} to Spotify. Choose an output in Windows Volume mixer."
                : "Windows could not finish applying or restoring Spotify’s output. Check the Spotify output in Windows Volume mixer.";
            throw new InvalidOperationException(message, exception);
        }
        return () =>
        {
            foreach (int role in roles)
            {
                try
                {
                    // Preserve any route the operator set later in Volume mixer.
                    if (MatchesPolicy(ProcessAudioPolicy.Get(pid, role), output.Id))
                        ProcessAudioPolicy.Set(pid, role, previous[role]);
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
            }
        };
    }

    internal static VideoAudioDevice ResolveOutput(string musicOutputId, IReadOnlyList<VideoAudioDevice> endpoints) =>
        endpoints.FirstOrDefault(endpoint => (endpoint.Id.Length == 0) == (musicOutputId.Length == 0) &&
            MusicAudioDevices.Same(endpoint.DirectSoundId, musicOutputId))
        ?? throw new InvalidOperationException("The selected music output is disconnected or unavailable to Windows.");

    internal static bool MatchesPolicy(string? actual, string expected) => expected.Length == 0
        ? string.IsNullOrEmpty(actual)
        : string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(actual, @"\\?\SWD#MMDEVAPI#" + expected + "#{e6327cad-dcec-4949-ae8a-991e976a79d2}", StringComparison.OrdinalIgnoreCase);

    private static bool IsSpotifyDesktop(uint pid)
    {
        if (pid == 0 || pid > int.MaxValue) return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.Equals("Spotify", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
