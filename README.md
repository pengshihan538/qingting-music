# 轻听 QingTing

轻听是一个随身音乐管理工具。拖入音频、视频或文件夹，即可降低音量并转成 MP3。处理后的歌曲集中放在本机音乐仓库，再按需同步到耳机、播放器或存储卡。

## 安装

| 系统 | 安装包 | 安装方式 |
| --- | --- | --- |
| Windows 10 / 11 x64 | [轻听 2.1.1](https://github.com/pengshihan538/qingting-music/releases/tag/v2.1.1) | 运行 Setup.exe。需要 .NET Framework 4.8，安装时联网下载 FFmpeg。 |
| macOS 13 及更新版本 | [轻听 2.2.0 预览版](https://github.com/pengshihan538/qingting-music/releases/tag/v2.2.0) | 打开通用 DMG，将轻听拖进「应用程序」。支持 Apple 芯片和 Intel，转换组件随应用提供。 |

macOS 预览版尚未取得 Apple Developer ID 签名和公证。macOS 版的使用和构建说明见 [macOS 文档](macos/README.md)。

1. 打开轻听。拖入歌曲或在「设置」里选择原曲目录和音乐仓库。默认降低 24 dB，输出 320 kbps MP3。有内嵌封面的原曲会尽量保留封面。
2. 通过 USB 连接设备，点「选设备」并核对卷名、盘符和容量。轻听管理 Windows 能识别为磁盘的设备根目录。蓝牙或 MTP 设备无法直接同步。
3. 从仓库选择歌曲并导入。全部替换时会显示变动清单，相同歌曲留在原位。仓库缺少的旧歌先收回，再删除或覆盖。
4. 传输完成后，可选「安全弹出」或「继续使用」。看到「可以拔线」后再拔。

设备的文件系统需要检查时，轻听会暂停写入，仍允许收回可读歌曲。仓库记录有本机备份。请保留原曲，以便以后调整降幅。

## 支持的格式

支持 MP3、FLAC、WAV、AAC、M4A、OGG，以及 FFmpeg 能解码的其他常见音频和视频。标准安装使用 FFmpeg Essentials。受保护的 NCM 和部分专用编码（如 AV3A）可能无法转换。

## Windows 构建与测试

在 Windows PowerShell 中运行以下命令。应用源码使用 WPF 和 Windows 自带的 64 位 .NET Framework 4.x 编译器。

~~~powershell
.\Build.ps1
~~~

运行转换、同步和界面测试时，指定独立的 ffmpeg.exe。测试会生成短音频，并使用独立测试目录。

~~~powershell
.\Build.ps1 -Ffmpeg 'C:\Tools\ffmpeg.exe' -Test
~~~

生成安装程序需要 Inno Setup 6.7.3 的 ISCC.exe。

~~~powershell
.\Build.ps1 -InnoCompiler 'C:\Tools\Inno Setup 6\ISCC.exe'
~~~

构建结果在 dist 下。第三方 FFmpeg 的源代码和许可信息见其[发布页面](https://github.com/GyanD/codexffmpeg/releases/tag/9.0.2)与 [FFmpeg 项目](https://ffmpeg.org/)。
