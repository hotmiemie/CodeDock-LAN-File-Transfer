using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace CodeDock;

internal sealed record Link(string Adapter, IPAddress IP, IPAddress Mask, int Score=0)
{
    public override string ToString() => $"{Adapter}  ·  {IP}";
    public static bool Local(IPAddress ip) => ip.GetAddressBytes() is [10,_,_,_]
        or [172,>=16 and <=31,_,_] or [192,168,_,_];
    public bool Allows(IPAddress? ip)
    {
        if (ip is null || ip.AddressFamily!=AddressFamily.InterNetwork) return false;
        if (IPAddress.IsLoopback(IP)) return IP.Equals(ip);
        if (!Local(ip)) return false;
        var a=IP.GetAddressBytes(); var b=ip.GetAddressBytes(); var m=Mask.GetAddressBytes();
        return Enumerable.Range(0,4).All(i=>(a[i]&m[i])==(b[i]&m[i]));
    }
    public static Link[] All()
    {
        var links=new List<Link>();
        foreach(var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if(ni.OperationalStatus!=OperationalStatus.Up || ni.NetworkInterfaceType==NetworkInterfaceType.Loopback) continue;
            try
            {
                var prop=ni.GetIPProperties();
                int priority=(ni.NetworkInterfaceType==NetworkInterfaceType.Wireless80211?4:0)
                    +(prop.GatewayAddresses.Any(x=>x.Address.AddressFamily==AddressFamily.InterNetwork)?8:0);
                foreach(var a in prop.UnicastAddresses)
                    if (a.Address.AddressFamily==AddressFamily.InterNetwork && Local(a.Address) && a.PrefixLength>0)
                        links.Add(new Link(ni.Name,a.Address,a.IPv4Mask,priority));
            }
            catch(NetworkInformationException) { }
        }
        return links.OrderByDescending(l=>l.Score).ToArray();
    }
}

internal sealed class Server : IAsyncDisposable
{
    readonly WebApplication app;
    readonly Link link;
    readonly string secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
    public readonly string Code = RandomNumberGenerator.GetInt32(1000000).ToString("D6");
    readonly Queue<long> failures = new();
    readonly SemaphoreSlim zips = new(2,2);
    readonly CancellationTokenSource shutdown = new();
    public volatile Catalog List;
    Inbox? receiver;
    public Inbox? Receiver => Volatile.Read(ref receiver);
    public void SetReceiver(Inbox? next) => Interlocked.Exchange(ref receiver,next)?.Disable();
    public int Transfers;
    public int Visits;
    public string Address { get; private set; } = "";
    public string Direct => Address+"/"+secret+"/";
    public bool Matches(Link candidate) => candidate.IP.Equals(link.IP) && candidate.Mask.Equals(link.Mask) && candidate.Adapter==link.Adapter;
    public int Port { get; private set; }
    public Server(Link network, int port, Catalog catalog)
    {
        link=network; List=catalog; Port=port;
        var b = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
            { Args=[], ContentRootPath=AppContext.BaseDirectory });
        b.Logging.ClearProviders();
        b.WebHost.UseKestrel(k=>
        {
            k.AddServerHeader=false;
            k.Limits.MaxRequestBodySize=512;
            k.Limits.MaxRequestHeadersTotalSize=16384;
            k.Limits.MaxConcurrentConnections=48;
            k.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(25);
            k.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(10);
            k.Listen(network.IP,port,o=>o.Protocols=HttpProtocols.Http1);
        });
        app=b.Build();
        app.Run(Handle);
    }
    public async Task Start()
    {
        await app.StartAsync();
        Address=app.Urls.Single().TrimEnd('/');
        Port=new Uri(Address).Port;
    }
    public async ValueTask DisposeAsync()
    {
        SetReceiver(null);
        await shutdown.CancelAsync();
        using var stop=new CancellationTokenSource(1500);
        try { await app.StopAsync(stop.Token); }
        catch (OperationCanceledException) { }
        finally { await app.DisposeAsync(); shutdown.Dispose(); }
    }
    static Task Page(HttpContext c, string html, int status=200)
    {
        c.Response.StatusCode=status;
        c.Response.ContentType="text/html; charset=utf-8";
        return c.Response.WriteAsync(html,c.RequestAborted);
    }
    async Task Handle(HttpContext c)
    {
        var req=c.Request;
        var res=c.Response;
        res.Headers.CacheControl="private, no-store";
        res.Headers["Referrer-Policy"]="same-origin";
        res.Headers["X-Content-Type-Options"]="nosniff";
        res.Headers["X-Frame-Options"]="DENY";
        res.Headers["Cross-Origin-Resource-Policy"]="same-origin";
        res.Headers.ContentSecurityPolicy="default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; script-src 'unsafe-inline'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
        if (!link.Allows(c.Connection.RemoteIpAddress) ||
            !string.Equals(req.Host.Value, $"{link.IP}:{Port}", StringComparison.Ordinal) ||
            (req.Headers.Origin.Count>0 && req.Headers.Origin.ToString()!=Address))
        { res.StatusCode=403; return; }
        using var cancel=shutdown.Token.Register(c.Abort);
        try
        {
            string path=req.Path.Value??"";
            if (path=="/join" && HttpMethods.IsPost(req.Method))
            {
                if(!req.HasFormContentType || req.ContentType?.StartsWith("application/x-www-form-urlencoded",StringComparison.OrdinalIgnoreCase)!=true)
                { res.StatusCode=415; return; }
                var code=(await req.ReadFormAsync(c.RequestAborted))["code"].ToString();
                bool locked,match=false;
                lock(failures)
                {
                    long now=Environment.TickCount64;
                    while(failures.TryPeek(out var time) && now-time>=60000) failures.Dequeue();
                    locked=failures.Count>=10;
                    if(!locked)
                    {
                        match=code==Code;
                        if(!match) failures.Enqueue(now);
                    }
                }
                if(locked) { res.Headers.RetryAfter="60"; await Page(c,Mobile.Join("尝试次数过多，请稍后再试或直接扫码。"),429); }
                else if(!match) await Page(c,Mobile.Join("访问码不正确，请查看电脑上的 6 位数字。"),403);
                else { res.StatusCode=303; res.Headers.Location="/"+secret+"/"; }
                return;
            }
            if(HttpMethods.IsPost(req.Method) && path=="/"+secret+"/upload")
            {
                if(Receiver is { } inbox) await inbox.Accept(c);
                else await Inbox.Reply(c,403,"请在电脑上开启「接收手机文件」，再刷新页面。");
                return;
            }
            if(!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method))
            { res.StatusCode=405; return; }
            if(path=="/") { await Page(c,Mobile.Join("")); return; }
            if(path is "/favicon.ico" or "/dock.png")
            {
                bool ico=path=="/favicon.ico";
                using var asset=typeof(Server).Assembly.GetManifestResourceStream(ico?"CodeDock.ico":"Dock.png")!;
                res.ContentType=ico?"image/x-icon":"image/png";
                res.ContentLength=asset.Length;
                if(!HttpMethods.IsHead(req.Method)) await asset.CopyToAsync(res.Body,c.RequestAborted);
                return;
            }
            string prefix="/"+secret+"/";
            if(!path.StartsWith(prefix,StringComparison.Ordinal))
            { await Page(c,Mobile.Join("链接已失效，请重新扫码或输入当前访问码。"),404); return; }
            var catalog=List;
            string[] parts=path[prefix.Length..].Split('/');
            if(parts.Length>2) { res.StatusCode=404; return; }
            string action=parts[0], id=parts.Length==2?parts[1]:"home";
            var (item,parent)=catalog.Find(id);
            if(item!=null)
            {
                if (item.Folder && (action=="" || action=="dir"))
                {
                    Interlocked.Increment(ref Visits);
                    await Page(c,Mobile.Files(prefix,item,parent,Receiver!=null)); return;
                }
                if(!item.Folder && action=="get")
                {
                    Interlocked.Increment(ref Transfers);
                    try
                    {
                        await using var f=item.Open();
                        await Results.File(f,"application/octet-stream",item.Name,item.Modified,
                            enableRangeProcessing:true).ExecuteAsync(c);
                    }
                    finally { Interlocked.Decrement(ref Transfers); }
                    return;
                }
                if(item.Folder && action=="zip" && item.Files>0)
                {
                    if(!zips.Wait(0)) { await Page(c,Mobile.Error(prefix,"有其他文件正在打包，请稍后再试。"),503); return; }
                    Interlocked.Increment(ref Transfers);
                    try { await Zip(c,item); }
                    finally { zips.Release(); Interlocked.Decrement(ref Transfers); }
                    return;
                }
            }
            await Page(c,Mobile.Error(prefix,"找不到此文件，可能已从共享清单移除。"),404);
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException ex) { if(!res.HasStarted) res.StatusCode=ex.StatusCode; else c.Abort(); }
        catch (OperationCanceledException) { c.Abort(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if(res.HasStarted || c.RequestAborted.IsCancellationRequested) { c.Abort(); return; }
            res.Headers.Remove("Content-Disposition");
            await Page(c,Mobile.Error("/","文件已变更或暂时无法读取，请在电脑上重新添加。"),409);
        }
    }

    static async Task Zip(HttpContext c, Entry dir)
    {
        var res=c.Response;
        var ct=c.RequestAborted;
        var header=new ContentDispositionHeaderValue("attachment");
        header.SetHttpFileName((dir.Id=="home"?"码头文件":dir.Name)+".zip");
        res.Headers.ContentDisposition=header.ToString();
        res.ContentType="application/zip";
        if(HttpMethods.IsHead(c.Request.Method)) return;
        // ZipArchive can write metadata synchronously when closing zero-byte entries.
        // Permit that only for these two bounded archive workers.
        var sync=c.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>();
        if(sync!=null) sync.AllowSynchronousIO=true;
        void CheckContents(Entry folder)
        {
            foreach(var f in folder.Children!)
            {
                ct.ThrowIfCancellationRequested();
                if (f.Folder) CheckContents(f);
                else
                {
                    var info=new FileInfo(f.LocalPath);
                    if (!info.Exists || info.Length!=f.Length || info.LastWriteTimeUtc!=f.Modified)
                        throw new IOException("文件已变更。");
                }
            }
        }
        CheckContents(dir);
        await using var archive=await ZipArchive.CreateAsync(res.Body,ZipArchiveMode.Create,true,Encoding.UTF8,ct);
        async Task Add(Entry folder,string path)
        {
            var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var e in folder.Children!)
            {
                ct.ThrowIfCancellationRequested();
                string name=e.Name;
                for(int i=2;!used.Add(name);i++)
                {
                    string ext=e.Folder?"":Path.GetExtension(e.Name);
                    name=e.Name[..(e.Name.Length-ext.Length)]+" ("+i+")"+ext;
                }
                string zipName=path+name;
                if (e.Folder)
                {
                    if(e.Children!.Length==0)
                    {
                        var empty=archive.CreateEntry(zipName+"/",CompressionLevel.NoCompression);
                        await using var placeholder=await empty.OpenAsync(ct);
                    }
                    else await Add(e,zipName+"/");
                }
                else
                {
                    await using var file=e.Open();
                    var dst=archive.CreateEntry(zipName,CompressionLevel.NoCompression);
                    var date=new DateTimeOffset(e.Modified).ToLocalTime();
                    if(date.Year is >=1980 and <=2107) dst.LastWriteTime=date;
                    await using var output=await dst.OpenAsync(ct);
                    await file.CopyToAsync(output,131072,ct);
                }
            }
        }
        try { await Add(dir,""); }
        catch { if(res.HasStarted) c.Abort(); throw; }
    }
}
