# Third-party notices / 第三方组件

The MIT License of this project covers only our own code. The components below keep their own licences. Full licence texts are in the `Licenses` folder of the installed or portable program.

本项目的 MIT 许可只适用于自己编写的代码。下列组件保留各自的许可，许可全文在安装目录或便携版的 `Licenses` 文件夹中。

| Component / 组件 | Version / 版本 | Licence / 许可 |
|---|---|---|
| .NET Runtime, Windows Desktop Runtime, ASP.NET Core Runtime | 8.0.20 | MIT, with third-party notices / MIT，附第三方声明 |
| Microsoft.Web.WebView2 (SDK) | 1.0.4370.26 | Microsoft licence (BSD-style) / 微软许可（BSD 类型），见 `microsoft.web.webview2-LICENSE.txt` |
| Interop.UIAutomationClient | 10.19041.0 | MIT |
| Microsoft Edge WebView2 Evergreen Bootstrapper (`MicrosoftEdgeWebview2Setup.exe`) | — | Microsoft; see below / 微软，见下文 |
| Inno Setup | — | Used to build the installers / 用于制作安装包；[Inno Setup License](https://jrsoftware.org/files/is/license.txt) |

## WebView2 bootstrapper / WebView2 安装引导程序

Checked on 24 December 2026.

- **Included in:** the two installers only. It is not in the portable zip. It is Microsoft's file and runs only when the WebView2 runtime is missing. It then downloads the runtime from Microsoft.
- **Basis for including it:** Microsoft's guide [Distribute your app and the WebView2 Runtime](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution) lists packaging the bootstrapper with an app as a supported way to deploy the runtime: “download the bootstrapper and package it with your WebView2 app.” It also documents the silent install command that our installers use.
- **Not found:** a separate redistribution licence for the bootstrapper on Microsoft's public pages, or any statement on whether end users must be shown licence terms. A developer [asked about this](https://github.com/MicrosoftEdge/WebView2Feedback/discussions/4374) in 2024 and had no reply.
- **Conclusion:** we include the file on the basis of that guide. The bootstrapper and the runtime remain Microsoft software and are not covered by this project's MIT License. You can also install the runtime yourself from [Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/) before running our installer; the bootstrapper is then not used.

核实日期：2026 年 12 月 24 日。

- **包含在哪里**：只在两个安装包中，便携版 zip 中没有。它是微软的文件，只在电脑缺少 WebView2 运行库时运行，并从微软下载运行库。
- **依据**：微软的说明 [Distribute your app and the WebView2 Runtime](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution) 把“下载引导程序，并与您的 WebView2 应用一起打包”列为支持的部署方式，也写明了本安装包使用的静默安装命令。
- **没有找到**：微软公开页面上没有单独针对引导程序的再分发许可，也没有说明是否必须向最终用户显示许可条款。2024 年有开发者[提出过这个问题](https://github.com/MicrosoftEdge/WebView2Feedback/discussions/4374)，没有得到答复。
- **结论**：依据上述说明随安装包提供。引导程序和运行库仍是微软的软件，不适用本项目的 MIT 许可。您也可以先从[微软官网](https://developer.microsoft.com/microsoft-edge/webview2/)自行安装运行库，再运行安装包，这样就不会用到引导程序。
