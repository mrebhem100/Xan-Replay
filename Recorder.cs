using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Buffers.Binary;
using System.Linq;

namespace Replay;

sealed class Recorder : IDisposable
{
    readonly object gate = new();
    readonly Queue<byte[]> parts = new();
    byte[] init = [];
    long bytes;
    TaskCompletionSource tick = new(TaskCreationOptions.RunContinuationsAsynchronously);
    Process? encoder;
    volatile bool closed;
    int keep=120;                      // half-second parts to hold in memory

    // Names shown in the app, best first. CPU works on every PC.
    static readonly (string name,string args,string pixels)[] encoders=[
        ("NVIDIA","h264_nvenc -preset p3 -tune ll -rc cbr","yuv420p"),
        ("AMD","h264_amf -usage lowlatency -quality speed -rc cbr","nv12"),
        ("Intel","h264_qsv -preset veryfast","nv12"),
        ("CPU","libx264 -preset veryfast -tune zerolatency -sc_threshold 0","yuv420p")];

    /// <summary>Tries a tiny recording with each encoder and returns the ones this PC can use.</summary>
    public static async Task<string[]> FindEncoders(){
        var tries=encoders.Select(async e=>{
            if(e.name=="CPU")return true;
            try{
                using var p=Run($"-nostdin -f lavfi -i color=size=1280x720:rate=30 -frames:v 15 -vf format={e.pixels} -c:v {e.args} -b:v 2M -g 15 -bf 0 -f null -");
                _=p.StandardOutput.ReadToEndAsync();_=p.StandardError.ReadToEndAsync();
                using var limit=new System.Threading.CancellationTokenSource(8000);
                try{await p.WaitForExitAsync(limit.Token);}
                catch(OperationCanceledException){p.Kill();return false;}
                return p.ExitCode==0;
            }catch(Exception){return false;}
        });
        var works=await Task.WhenAll(tries);
        return encoders.Where((_,i)=>works[i]).Select(e=>e.name).ToArray();
    }
    public (int count,long bytes) Stats { get { lock(gate) return (parts.Count,bytes); } }
    static Process Run(string args, bool input=false)
    {
        var file=Path.Combine(AppContext.BaseDirectory,"tools","ffmpeg.exe");
        return Process.Start(new ProcessStartInfo(file,"-hide_banner -loglevel error "+args){
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=input,
            RedirectStandardOutput=true, RedirectStandardError=true
        }) ?? throw new IOException("Cannot start FFmpeg.");
    }

    public async Task Record(string source,int height,int fps,int mbps,string encoderName,int seconds,int testSeconds=0)
    {
        keep=seconds*2;
        var (_,codec,pixels)=encoders.First(e=>e.name==encoderName);
        int width=height==480?854:height*16/9;
        string capture=testSeconds>0
            ? $"-f lavfi -i testsrc2=size={width}x{height}:rate={fps} -t {testSeconds} -vf format={pixels}"
            : $"-filter_complex \"gfxcapture={source}:display_border=0:max_framerate={fps}:width={width}:height={height}:resize_mode=scale_aspect,hwdownload,format=bgra,fps={fps},format={pixels}\"";
        using var p=Run($"-nostdin {capture} -an -c:v {codec} -b:v {mbps}M -maxrate {mbps}M -bufsize {mbps*2}M -g {fps/2} -bf 0 -movflags +empty_moov+default_base_moof+frag_keyframe -flush_packets 1 -f mp4 pipe:1");
        encoder=p;
        if(closed){p.Kill();return;}
        var error=p.StandardError.ReadToEndAsync();
        try {
            await Task.Run(()=>Read(p.StandardOutput.BaseStream));
            await p.WaitForExitAsync();
            string msg=(await error).Trim();
            if(!closed && (p.ExitCode!=0 || testSeconds==0))
                throw new IOException(msg.Length==0?"Capture source closed.":msg[..Math.Min(280,msg.Length)]);
        } finally {
            if(!p.HasExited) p.Kill();
            encoder=null;
        }
    }

    // FFmpeg produces one independently decodable fragment every half second.
    void Read(Stream stream)
    {
        using var block=new MemoryStream();
        byte[] header=new byte[8];
        while(!closed && stream.ReadAtLeast(header,8,false)==8){
            int size=BinaryPrimitives.ReadInt32BigEndian(header);
            if(size<8 || size>16*1024*1024) throw new IOException("Unexpected video packet size.");
            string type=Encoding.ASCII.GetString(header,4,4);
            block.Write(header);
            int offset=(int)block.Position;
            block.SetLength(offset+size-8);
            stream.ReadExactly(block.GetBuffer(),offset,size-8);
            block.Position=block.Length;
            if(type=="moov") init=block.ToArray();
            else if(type=="mdat"){
                byte[] data=block.ToArray();
                lock(gate){
                    parts.Enqueue(data);
                    bytes+=data.Length;
                    while(parts.Count>keep || bytes>300_000_000) bytes-=parts.Dequeue().Length;
                    tick.TrySetResult();
                    tick=new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            } else continue;
            block.SetLength(0);
        }
    }

    public async Task<double> Export(string path,int seconds,bool wait=true)
    {
        Task next;
        lock(gate) next=tick.Task;
        if(wait) await Task.WhenAny(next,Task.Delay(1100));
        byte[][] snapshot;
        lock(gate) snapshot=parts.TakeLast(seconds*2).ToArray();
        if(snapshot.Length==0) throw new IOException("No frames yet. Check the selected source.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+".partial.mp4";
        try {
            using var mux=Run($"-n -f mp4 -i pipe:0 -map 0:v -c:v copy -movflags +faststart \"{temp}\"",true);
            var error=mux.StandardError.ReadToEndAsync();
            await using(var pipe=mux.StandardInput.BaseStream){
                await pipe.WriteAsync(init);
                foreach(var chunk in snapshot) await pipe.WriteAsync(chunk);
            }
            await mux.WaitForExitAsync();
            if(mux.ExitCode!=0) throw new IOException(await error);
            File.Move(temp,path);
            return snapshot.Length/2.0;
        } finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    public void Dispose(){
        closed=true;
        try {encoder?.Kill();}catch(InvalidOperationException){}
        lock(gate){parts.Clear();bytes=0;}
    }
}
