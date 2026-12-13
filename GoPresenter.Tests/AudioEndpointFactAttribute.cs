using GoPresenter.Helpers;
using NAudio.CoreAudioApi;
using Xunit;

namespace GoPresenter.Tests;

// xUnit v2 discovers these as skipped only when the required Windows endpoint is absent.
public sealed class AudioEndpointFactAttribute : FactAttribute
{
    public enum Requirement { Default, NamedMusic, NamedVideo, DefaultAndNamedMusic }

    public AudioEndpointFactAttribute(Requirement requirement = Requirement.Default)
    {
        bool available = requirement switch
        {
            Requirement.NamedMusic => HasNamedMusicOutput(),
            Requirement.NamedVideo => VideoAudioRouting.Enumerate().Any(device => Guid.TryParse(device.DirectSoundId, out _)),
            Requirement.DefaultAndNamedMusic => HasDefaultOutput() && HasNamedMusicOutput(),
            _ => HasDefaultOutput()
        };
        if (!available)
            Skip = $"Requires a Windows render endpoint ({requirement}).";
    }

    private static bool HasDefaultOutput()
    {
        using var devices = new MMDeviceEnumerator();
        return devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    }

    private static bool HasNamedMusicOutput() =>
        MusicAudioDevices.Enumerate().Any(device => device.Id.Length != 0);
}
