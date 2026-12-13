using System.Collections.Concurrent;
using System.IO;
using NAudio.Wave;
namespace GoPresenter.Helpers;

public sealed record MusicBounds(double Start, double End, double Duration);
/// <summary>Non-destructive, conservative edge analysis. No internal pauses are removed.</summary>
public static class MusicSilence
{
    private static readonly ConcurrentDictionary<string,Task<MusicBounds?>> Cache = new();
    private static readonly ConcurrentDictionary<string,Task<MusicBounds?>> Current = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim Worker = new(1);
    public static Task<MusicBounds?> Request(string? path)
    {
        if(string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return Task.FromResult<MusicBounds?>(null);
        var file = new FileInfo(path); string key = path + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks;
        var task = Cache.GetOrAdd(key,_=>Task.Run(async()=> {
            await Worker.WaitAsync();
            try { return Analyze(path); } catch(Exception ex) { AppLog.Write("music","Silence analysis unavailable for " + Path.GetFileName(path),ex); return null; }
            finally { Worker.Release(); }
        }));
        Current[path] = task; return task;
    }
    public static MusicBounds? Get(string? path)
    {
        return path!=null && Current.TryGetValue(path,out var task) && task.IsCompletedSuccessfully ? task.Result : null;
    }
    public static MusicBounds Analyze(string path)
    {
        using var reader = new MediaFoundationReader(path,new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput=false });
        if(reader.WaveFormat.BitsPerSample != 16) throw new NotSupportedException("Edge analysis requires PCM16.");
        int rate = reader.WaveFormat.AverageBytesPerSecond, align = reader.WaveFormat.BlockAlign;
        double duration = reader.TotalTime.TotalSeconds;
        var buffer = new byte[Math.Max(align,rate/100/align*align)]; // 10 ms windows
        (double first,double last) Edge(double offset,double length)
        {
            reader.Position = (long)(offset*rate)/align*align;
            double first=-1,last=-1,position=offset; int read;
            while(position < offset+length && (read=reader.Read(buffer,0,buffer.Length))>0)
            {
                int peak=0;
                for(int i=0;i+1<read;i+=2) peak=Math.Max(peak,Math.Abs((int)(short)(buffer[i]|buffer[i+1]<<8)));
                if(peak>33) { if(first<0) first=position; last=position+(double)read/rate; } // about -60 dBFS
                position+=(double)read/rate;
            }
            return(first,last);
        }
        var head = Edge(0,Math.Min(60,duration));
        var tail = duration<=60 ? head : Edge(Math.Max(0,duration-60),60);
        if(head.first<0 || tail.last<0) return new(0,duration,duration); // silent/unresolved edges: preserve the file
        double start = head.first>=.3 ? Math.Max(0,head.first-.08) : 0;
        double end = duration-tail.last>=.3 ? Math.Min(duration,tail.last+.08) : duration;
        return end>start+.2 ? new(start,end,duration) : new(0,duration,duration);
    }
}
