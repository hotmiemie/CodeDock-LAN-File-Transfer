using System.Net;
using System.Reflection;
using System.Text;

namespace CodeDock;

internal static class Mobile
{
    public static string Resource(string name)
    {
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;
        using var r=new StreamReader(stream);
        return r.ReadToEnd();
    }
    static readonly string Template=Resource("Mobile.html");
    static string E(string raw)=>WebUtility.HtmlEncode(raw);
    static string Layout(string html,string badge="局域网连接")=>Template.Replace("<!--badge-->",badge).Replace("<!--body-->",html);
    const string Download="""<svg viewBox="0 0 24 24"><path d="M12 3v12m-5-5 5 5 5-5M4 15v5h16v-5"/></svg>""";
    const string Refresh="""<svg viewBox="0 0 24 24"><path d="M20 10a8.3 8.3 0 1 0-1 7M20 4v6h-6"/></svg>""";
    const string Next="""<svg viewBox="0 0 24 24"><path d="m9 6 6 6-6 6"/></svg>""";
    const string Back="""<svg viewBox="0 0 24 24"><path d="m15 6-6 6 6 6"/></svg>""";
    const string Folder="""<svg viewBox="0 0 24 24"><path d="M3 19V5h7l2.4 3H21v11zM3 11h18"/></svg>""";
    public static string Join(string message)=> Layout($"""
        <section class="panel join">
        <div class="lock"><svg viewBox="0 0 24 24"><rect x="4.5" y="10" width="15" height="11" rx="3"/><path d="M8 10V7a4 4 0 0 1 8 0v3M12 14v3"/></svg></div>
        <h1>输入访问码</h1>
        <p>请查看电脑上「码头」显示的 6 位数字</p>
        <form action="/join" method="post" autocomplete="off">
        <input name="code" autocapitalize="off" inputmode="numeric" type="text" maxlength="6" pattern="[0-9]+" minlength="6" required aria-label="6 位访问码" placeholder="••••••">
        <div role="alert">{E(message)}</div>
        <button class="main" type="submit">连接电脑 {Next}</button>
        </form></section>
        <footer>也可以用手机相机扫描电脑上的二维码</footer>
        """);
    public static string Error(string home,string message)=>Layout($"""
        <section class="panel join"><h1>暂时无法下载</h1><p>{E(message)}</p>
        <a class="main" href="{home}">返回首页</a></section>
        """);
    static string UploadPanel(string prefix)=>$"""
        <section class="panel send" data-endpoint="{prefix}upload">
          <div class="sendhead">
            <span class="uploadico"><svg viewBox="0 0 24 24"><path d="M12 16V3m-5 5 5-5 5 5M4 15v5h16v-5"/></svg></span>
            <div class="desc"><strong>发到电脑</strong><small id="summary">照片、视频、文档均可多选</small></div>
            <button type="button" id="pick">选择文件</button>
            <input hidden type="file" multiple id="files" aria-label="选择手机文件">
          </div>
          <div id="batch" hidden>
            <div id="queue"></div>
            <div aria-live="polite" id="report"></div>
            <div id="buttons">
              <button type="button" id="cancel">清空</button>
              <button type="button" id="send">开始发送</button>
            </div>
          </div>
        </section>
        """;
    public static string Files(string prefix,Entry dir,Entry? parent,bool accepting)
    {
        var links = new StringBuilder();
        foreach(var item in dir.Children!)
        {
            string link=prefix+(item.Folder?"dir/":"get/")+item.Id;
            string label=item.Folder?Folder:E(item.Kind);
            string name=E(item.Name);
            string extra=item.Folder?"":"download";
            links.Append($"""
            <li><a href="{link}" {extra}>
            <span class="kind" style="background:{item.Tint};color:{item.Color}">{label}</span>
            <span class="desc"><bdi>{name}</bdi><small>{item.Details}</small></span>
            <span class="go" aria-label="{(item.Folder?"打开文件夹":"下载")}">{(item.Folder?Next:Download)}</span>
            </a></li>
            """);
        }
        string up=parent==null?"":$"""<a class="up" href="{prefix}dir/{parent.Id}">{Back} 上一级</a>""";
        string title=parent==null?(accepting?"从电脑下载":"共享文件"):E(dir.Name);
        string bundle=dir.Files>1 || (dir.Files==1 && dir.Children!.Any(e=>e.Folder))
          ? $"""<a class="main zip" download href="{prefix}zip/{dir.Id}">{Download} 打包下载全部</a>""" : "";
        string search=dir.Children!.Length<2?"":"""
            <div class="search"><svg viewBox="0 0 24 24"><circle cx="10" cy="10" r="6.5"/><path d="m15 15 6 6"/></svg>
            <input id="q" type="search" placeholder="搜索当前列表" aria-label="搜索当前列表" autocomplete="off"></div>
            """;
        bool empty=dir.Children.Length==0;
        return Layout($"""
            {(accepting && parent==null?UploadPanel(prefix):"")}
            {up}
            <div class="heading">
            <div><h1>{title}</h1><p>{dir.Details}</p></div>
            <a class="refresh" href="{prefix}dir/{dir.Id}" aria-label="刷新列表">{Refresh} 刷新</a>
            </div>
            {search}
            <section class="panel">
            <ul>{links}</ul>
            <div id="empty" {(empty?"":"hidden")}>{(empty?(parent==null?"电脑暂未分享可下载的文件":"这个文件夹是空的。"):"没有找到匹配的文件")}</div>
            </section>
            {bundle}
            <footer>{(accepting && parent==null?"发送时请保持页面打开，完成后可在电脑上查看":"点击文件下载 · 添加新文件后请刷新")}</footer>
            """,accepting?"双向传输":"只读共享");
    }
}
