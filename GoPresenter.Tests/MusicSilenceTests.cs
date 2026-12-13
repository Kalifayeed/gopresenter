using System.IO;
using System.Text;
using GoPresenter.Helpers;
using Xunit;
namespace GoPresenter.Tests;

[Collection("DesktopMedia")]
public sealed class MusicSilenceTests
{
    [Fact]
    public void EdgeAnalysisTrimsOnlyRecordedSilenceAndPreservesSilentTracks()
    {
        string path=Wave(1,3,2);
        try { var bounds=MusicSilence.Analyze(path); Assert.InRange(bounds.Start,.85,1.1); Assert.InRange(bounds.End,3.9,4.2); }
        finally { File.Delete(path); }
        path=Wave(0,0,3);
        try { var bounds=MusicSilence.Analyze(path); Assert.Equal(0,bounds.Start); Assert.InRange(bounds.End,2.99,3.01); }
        finally { File.Delete(path); }
    }
    [AudioEndpointFact]
    public async Task RepeatEnablesAutomaticMixingAndOverlapsAudibleParts()
    {
        string a=Wave(.5,6,2), b=Wave(1,6,2);
        try {
            await Task.WhenAll(MusicSilence.Request(a),MusicSilence.Request(b));
            using var session=new MusicSession { AutoAdvance=false,CrossfadeSeconds=0,Volume=0 };
            session.Repeat=MusicRepeatMode.One;
            Assert.True(session.AutoAdvance);Assert.Equal(10,session.CrossfadeSeconds);
            session.CrossfadeSeconds=1;session.SetPlaylist(new[]{a,b});session.PlayAt(0);session.QueueNext(1);
            Assert.True(SpinWait.SpinUntil(()=>session.IsMixing,TimeSpan.FromSeconds(12)),"Audible end did not trigger mixing.");
            Assert.True(session.Position.TotalSeconds<7);
            Assert.True(SpinWait.SpinUntil(()=>session.NextPosition.TotalSeconds>=.85,TimeSpan.FromSeconds(2)),"Incoming leading silence was not skipped.");
        } finally { File.Delete(a);File.Delete(b); }
    }
    private static string Wave(double head,double sound,double tail)
    {
        string path=Path.Combine(Path.GetTempPath(),"GoPresenter-edge-"+Guid.NewGuid()+".wav"); const int rate=48000;int samples=(int)((head+sound+tail)*rate);
        using var writer=new BinaryWriter(File.Create(path));writer.Write(Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+samples*2);writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(rate);writer.Write(rate*2);writer.Write((short)2);writer.Write((short)16);writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(samples*2);
        for(int i=0;i<samples;i++) writer.Write((short)(i>=head*rate && i<(head+sound)*rate?Math.Sin(i*2*Math.PI*440/rate)*1500:0));return path;
    }
}
