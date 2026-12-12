# DSH 代理助手

让 DeepSeek Harness 使用电脑上已经运行的本机代理。打开助手，它会自动找端口、验证连接。确认地址后点一次「一键配置」，再重启 DSH 就可以了。

**[下载 Windows 版（含使用说明）](https://github.com/JelsonWang/dsh-proxy-helper/releases/latest/download/DSHProxy-Windows.zip)**　·　[单独下载 EXE](https://github.com/JelsonWang/dsh-proxy-helper/releases/latest/download/DSHProxy.exe)　·　[版本记录与校验文件](https://github.com/JelsonWang/dsh-proxy-helper/releases)

适用于 Windows 10 / 11，依赖 .NET Framework 4.8。免安装，无需管理员权限。独立开发的第三方工具，与 DeepSeek 官方无隶属关系。

## 快速开始

1. **打开代理软件**，选好可用节点。开启「系统代理」有助于识别端口。
2. 解压下载的 ZIP，双击 `DSHProxy.exe`。助手会自动查找本机代理并测试连接。
3. 看到「代理连接验证通过」后，核对地址并点 **一键配置**。显示「代理可用，配置已匹配」时，直接点「完成」即可。
4. **完全退出 DSH 再打开**，包括右下角托盘中的后台进程。命令行用户请重新启动 dsh 会话。

平时只需保持代理软件运行。助手可以关闭，代理端口改变后再运行一次。

<img src="docs/preview.png" width="592" alt="助手界面示例，显示 Windows 系统代理的示例端口、连接验证结果和 DSH 配置路径">

图中的端口和用户名仅作示例，请以本机检测结果为准。

## 它会改动什么

DSH 可以使用标准代理环境变量。只在代理软件中打开 Windows 系统代理，DSH 仍可能直连。[DSH 官方代理说明](https://github.com/deepseek-ai/deepseek-harness/blob/master/docs/user/guide/network-proxy.zh.md) 介绍了这两种设置的区别。

- **打开时只检测。** 助手优先读取 Windows 已启用的系统代理，再检查当前环境变量、DSH 原配置和常见代理客户端的本机监听端口。只验证本机候选地址，不扫描局域网。
- **验证连接。** 助手通过候选端口向 `api.deepseek.com:443` 建立 HTTP CONNECT 隧道，验证 TLS 握手和服务器证书。无需 API 密钥，不调用模型，不发送聊天内容。验证失败时不会写入配置。
- **点击配置后写入。** 只更新 `HTTP_PROXY` 和 `HTTPS_PROXY`，保留其他设置。默认文件为 `%USERPROFILE%\.dsh\.env`。设置了 `DSH_HOME` 时，使用该目录中的 `.env`。不会改动 Windows 系统代理、全局环境变量或项目的 `.env`。
- **可以还原。** 每次写入前，助手用当前 Windows 账户加密备份，保存在 `%LOCALAPPDATA%\DshProxyHelper\undo`。点「还原上次配置」可撤销修改。文件内容与备份记录不匹配时，助手会保留后来所做的修改。

## 常见问题

| 遇到的情况 | 处理方法 |
| --- | --- |
| 没找到代理 | 在代理软件中查找 **HTTP** 或 **Mixed（混合）** 端口，点「手动填写」，只输入端口号。 |
| 有多个代理端口 | 在下拉列表中选择正在使用的代理。只支持本机免认证的 HTTP 或 Mixed 端口，不能直接使用纯 SOCKS、远程代理或 PAC 脚本。 |
| 连接验证失败 | 检查节点是否可用、端口类型和系统时间，再点「重新检测」。 |
| 提示环境变量冲突 | 启动 DSH 时继承的同名变量优先。请将冲突项调成相同地址或从启动环境中取消。检查 `NO_PROXY` 是否指定 DeepSeek 直连。 |
| 提示旧版命令行不兼容 | 早期命令行版本如 `0.1.1-rc.2` 会拒绝读取含代理变量的用户配置。桌面端与命令行可能共用该文件，请先升级旧命令行。 |
| 怎样确认 DSH 实际使用了代理 | 重启 DSH 后，在代理软件的连接记录中查看下一次正常请求。助手验证的是到 DeepSeek 的网络连接，实际分流仍取决于代理软件规则。 |

程序未进行代码签名。可在 [Releases](https://github.com/JelsonWang/dsh-proxy-helper/releases) 下载同一版本的 `SHA256SUMS.txt`，在 PowerShell 中运行 `Get-FileHash .\DSHProxy.exe -Algorithm SHA256` 后对照。

## 从源码构建

在 Windows 上打开仓库根目录，用 PowerShell 运行以下命令。

```powershell
.\build.ps1
```

生成的 `DSHProxy.exe` 可以独立运行。执行 `.\build.ps1 -Test` 可运行离线文件测试，`.\build.ps1 -Integration` 还会使用本机代理进行联网测试。详见[构建说明](构建说明.txt)。

[反馈问题](https://github.com/JelsonWang/dsh-proxy-helper/issues)时，请注明 Windows 版本、DSH 版本和界面提示。请勿上传 `.env`、备份文件、API 密钥或包含个人路径的截图。
