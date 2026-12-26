<p align="center"><img src="Dock.png" width="84" alt="码头"></p>
<h1 align="center">码头 CodeDock · 手机与电脑局域网文件互传</h1>
<p align="center">在同一个局域网里，用手机浏览器和 Windows 电脑互传文件。</p>
<p align="center"><a href="https://github.com/hotmiemie/CodeDock-LAN-File-Transfer/releases/latest"><strong>下载 Windows 版</strong></a>　·　<a href="使用说明.txt">使用说明</a>　·　<a href="#从源码构建">从源码构建</a></p>

## 选择版本

| Windows x64 | 适用场景 |
| --- | --- |
| [便携版 · Portable](https://github.com/hotmiemie/CodeDock-LAN-File-Transfer/releases/latest/download/CodeDock-win-x64-portable.zip) | 自带 .NET 运行环境。第一次用建议选这个版本。 |
| [轻量版 · Lite](https://github.com/hotmiemie/CodeDock-LAN-File-Transfer/releases/latest/download/CodeDock-win-x64-lite.zip) | 电脑已安装 [.NET 10 桌面运行时和 ASP.NET Core 10 运行时](https://dotnet.microsoft.com/download/dotnet/10.0) 时选用。 |

两个版本功能相同。解压到有写入权限的文件夹，双击 **码头.exe**。手机端直接使用浏览器。

## 三步传文件

1. **选择方向。** 电脑发给手机时，把文件或文件夹拖进窗口。手机发给电脑时，勾选「接收手机文件」。两种方式可以同时用。
2. **连接手机。** 点击「开始共享」。手机连到同一局域网，扫码直达，或在浏览器输入窗口里的网址和 6 位访问码。
3. **传输文件。** 点文件下载，或打包下载整个目录。手机发给电脑时，点「选择文件」，确认清单后点「发送」。用完点「停止共享」。

<p align="center"><img src="docs/desktop.png" width="70%" alt="电脑端的共享清单与接收开关"> <img src="docs/mobile.png" width="26%" alt="手机端的上传操作和下载清单"></p>

## 收发细节

- **电脑发出**　支持搜索当前目录、单文件分段下载和 ZIP 打包下载。添加目录时会记录当时的文件清单，跳过隐藏文件和链接。内容变更后请移除再添加。
- **手机发出**　可多选文件，查看速度与进度，取消或重试。重试从未完成文件的开头开始。接收目录默认是程序旁的 `码头接收`，可在电脑上更改。同名文件自动编号，收到的文件不会自动加入共享清单。
- **连接范围**　只监听选定的局域网 IPv4 地址，默认端口为 `8787`。只接受同网段连接。停止后本次链接、二维码和访问码失效。

> 仅在可信网络使用。文件通过未加密的 HTTP 传输。持有直达链接的人可使用当前开启的收发功能。接收默认关闭，请勿打开来历不明的文件。

打不开页面时，检查两台设备是否在同一子网、访客网络是否隔离了设备，以及 Windows 防火墙是否允许此程序在当前网络接收入站连接。更多排查方法见[使用说明](使用说明.txt)。

## 从源码构建

在 Windows x64 上安装 .NET 10 SDK，在仓库根目录运行以下命令。首次构建会从 NuGet 还原依赖。

```powershell
# 便携版
dotnet publish CodeDock.csproj -c Release -r win-x64 --self-contained true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/portable

# 轻量版
dotnet publish CodeDock.csproj -c Release -r win-x64 --self-contained false -o publish/lite
```

桌面端使用 WPF，局域网服务使用 ASP.NET Core，手机页面使用原生 HTML、CSS 和 JavaScript。二维码在电脑本地通过 [QRCoder](https://github.com/Shane32/QRCoder) 生成，第三方许可见 [QRCoder.LICENSE.txt](QRCoder.LICENSE.txt)。
