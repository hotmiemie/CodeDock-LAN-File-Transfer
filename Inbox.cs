using System.Buffers;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace CodeDock;

// One instance per receiving session. Only the desktop chooses a directory.
internal sealed class Inbox
{
    const long Reserve=256L*1024*1024;
    public readonly string Folder;
    readonly DriveInfo volume;
    readonly object gate=new();
    readonly CancellationTokenSource stop=new();
    int active,received;
    string status="等待手机发送文件";
    public bool Busy => Volatile.Read(ref active)!=0;
    public int Received => Volatile.Read(ref received);
    public string Status => Volatile.Read(ref status);

    public static void CheckPath(string folder)
    {
        if(!Path.IsPathFullyQualified(folder) || folder.Length<4 || folder[1]!=':' ||
           folder.AsSpan(2).Contains(':') || new DriveInfo(folder[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("请选择本地磁盘上的文件夹。");
        for(var cur=new DirectoryInfo(folder);cur!=null;cur=cur.Parent)
            if(cur.Exists && (cur.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("接收目录不能经过符号链接或重解析点。");
    }
    public Inbox(string folder)
    {
        Folder=Path.GetFullPath(folder);
        CheckPath(Folder);
        Directory.CreateDirectory(Folder);
        CheckPath(Folder);
        volume=new DriveInfo(Folder[..3]);
        using var probe=new FileStream(Path.Combine(Folder,".dock-test-"+Guid.NewGuid().ToString("N")),
            FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
    }
    public void Disable()
    {
        lock(gate) stop.Cancel();
    }
    static bool Valid(string s)
    {
        if(s.Length is 0 or >240 || s!=s.Trim() || s.StartsWith('.') || s.EndsWith('.') ||
            s.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || s.Any(ch=>char.IsControl(ch) ||
            ch is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069')) return false;
        string stem=s.Split('.')[0].TrimEnd().ToUpperInvariant();
        if(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length==4 && (stem.StartsWith("COM")||stem.StartsWith("LPT")) &&
             "0123456789¹²³".Contains(stem[3]))) return false;
        if (s.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase)||s.Equals("autorun.inf",StringComparison.OrdinalIgnoreCase)) return false;
        return Path.GetExtension(s).ToLowerInvariant() is not (".lnk" or ".scf" or ".url" or ".search-ms" or ".library-ms");
    }
    string Finish(string temp,string name,CancellationToken ct)
    {
        string ext=Path.GetExtension(name), stem=Path.GetFileNameWithoutExtension(name);
        lock(gate)
        {
            CheckPath(Folder);
            for(int n=1;n<=10000;n++)
            {
                ct.ThrowIfCancellationRequested();
                string final=n==1?name:$"{stem} ({n}){ext}";
                string path=Path.Combine(Folder,final);
                if(File.Exists(path)||Directory.Exists(path)) continue;
                try { File.Move(temp,path,false); return final; }
                catch(IOException) when(File.Exists(path)||Directory.Exists(path)) { }
            }
        }
        throw new IOException();
    }
    public static Task Reply(HttpContext c,int code,string message)
    {
        c.Response.StatusCode=code;
        c.Response.ContentType="text/plain; charset=utf-8";
        return c.Response.WriteAsync(message,c.RequestAborted);
    }

    public async Task Accept(HttpContext c)
    {
        var req=c.Request;
        if(stop.IsCancellationRequested) { await Reply(c,403,"电脑已关闭接收。"); return; }
        if(req.ContentLength is not long length || req.ContentType!="application/octet-stream" ||
            !req.Headers.TryGetValue("X-Dock-Name",out var values) || values.Count!=1)
        { await Reply(c,400,"请重新选择文件再发送。"); return; }
        string name=Uri.UnescapeDataString(values.ToString());
        if(!Valid(name)) { await Reply(c,400,"文件名不适用于 Windows，或属于不支持的快捷方式。");return; }
        if(Interlocked.CompareExchange(ref active,1,0)!=0)
        { await Reply(c,409,"另一台设备正在发送，请稍后重试。");return; }
        string? temp=null;
        bool committed=false;
        using var cancel=CancellationTokenSource.CreateLinkedTokenSource(c.RequestAborted,stop.Token);
        var ct=cancel.Token;
        try
        {
            ct.ThrowIfCancellationRequested();
            CheckPath(Folder);
            if (length>volume.AvailableFreeSpace-Reserve)
            { status="接收目录空间不足"; await Reply(c,507,"电脑磁盘空间不足，请更换接收目录。"); return; }
            // Keep the global 512-byte limit on all other requests, including PIN login.
            var limit=c.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if(limit is {IsReadOnly:false}) limit.MaxRequestBodySize=length;
            string staging=Path.Combine(Folder,".dock-"+Guid.NewGuid().ToString("N")+".part");
            long copied=0;
            status="正在接收  ·  "+name;
            await using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                65536,FileOptions.Asynchronous|FileOptions.SequentialScan))
            {
                temp=staging;
                var buffer=ArrayPool<byte>.Shared.Rent(131072);
                long next=0,check=67108864;
                try
                {
                    while(copied<length)
                    {
                        int n=await req.Body.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,length-copied)),ct);
                        if(n==0) throw new EndOfStreamException();
                        await output.WriteAsync(buffer.AsMemory(0,n),ct);
                        copied+=n;
                        if(Environment.TickCount64>=next)
                        {
                            status=$"正在接收 {100.0*copied/length:0}%  ·  {name}";
                            next=Environment.TickCount64+180;
                        }
                        if(copied>=check)
                        {
                            check=copied+67108864;
                            if(volume.AvailableFreeSpace<Reserve) throw new IOException();
                        }
                    }
                    await output.FlushAsync(ct);
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            ct.ThrowIfCancellationRequested();
            if(volume.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
                File.WriteAllText(staging+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n",Encoding.ASCII);
            string saved=Finish(staging,name,ct);
            committed=true;
            temp=null;
            int number=Interlocked.Increment(ref received);
            status=$"已收到 {number} 个  ·  {saved}";
            await Reply(c,201,saved);
        }
        catch(OperationCanceledException)
        {
            if(!committed) status="传输已取消";
            if(!c.RequestAborted.IsCancellationRequested && !c.Response.HasStarted)
                await Reply(c,403,"电脑已停止接收。");
        }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            if(!committed) status="接收中断，请检查磁盘空间和目录权限";
            if(!c.RequestAborted.IsCancellationRequested && !c.Response.HasStarted)
                await Reply(c,500,"保存失败，请检查电脑磁盘空间和接收目录。");
        }
        finally
        {
            if(temp!=null) { try { File.Delete(temp); } catch(IOException){} catch(UnauthorizedAccessException){} }
            Volatile.Write(ref active,0);
        }
    }
}
