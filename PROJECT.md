# 落地代理配置器 · 项目记忆

本文件随应用源码维护。现场状态以正在运行的进程、连接和带时间的出口实测为准。

## 使用边界

- 用户在 Clash 或 Wanda 选择订阅与节点。配置器只读取所选的本机 HTTP 或混合代理地址，不控制上游、不写系统代理、不开机自启。Codex 继续使用自己的网络路径。
- 受保护应用使用本机 127.0.0.1:18485。只允许选中的上游和出口。上游或落地不可用时保持应用隔离，禁止直连、普通代理回退或自动换出口。Edge 默认不接入，按用户选择使用会话扩展。
- 这台 Windows 工作站与远端服务器分别管理。Firefox、Claude 进程、CLI 和它们的任意子进程覆盖范围不同，不能只凭出口检测推断所有应用都已接入。
- 当前安装在用户目录 .ssh/GermanyRouter 下，核心和配置在 StrictGermany。不要输出配置全文、密钥、控制接口凭据、订阅或网站内容。不要用真实 Claude 账户模拟断网。

## 0.8 现场记录

2026-12-26 升级时选择 Wanda 7892 和 Vultr 192.248.188.234。原传输为 VLESS + WebSocket + TLS，现用 SSH。NAS04 212.121.132.230 仍可手选。旧界面兼容标识 Germany-VLESS 指向 Vultr，协议必须读当前节点的 type。其他安装可保留 VLESS。

本次观察到连接保持但新请求间歇超时，另有上游与落地同时超时的情况。服务端当时仍有 SSH 会话，无法认定所有失败都由半开连接引起。遇到同类问题需分别核实上游、实际应用入口和同一目的端的新会话。

## 运行与验收

1. 在项目根目录运行 PowerShell 脚本 diagnostics/Test-LandingHealth.ps1。加 -SkipNetwork 只看本地快照。默认通过指定入口校验出口，不启动客户端。diagnostics/Get-LandingDiagnostics.ps1 导出只读诊断，包含界面最后结果和重试计数。18484 仅用于识别旧版残留或检查禁止绕行。
2. 核对监听 PID 和进程路径、控制器实时路由、应用到入口的 TCP 连接。单看监听或累计字节不能证明此刻有新数据收发。诊断不能复原过去某次登录使用的 IP。
3. 程序运行期间在后台检测，不依赖计划任务。连续两轮检测均未获得有效 IP 才试建同路线临时核心。临时核心绑定随机本地端口，配置经标准输入传递。试通后再复测原入口。仅当原入口仍失败且进程、配置和启用状态未变时，才重建它并重新检测。地址不匹配时提示异常，不自动换线。
4. 启动和切换见 strict/Start-StrictGermany.ps1、strict/Set-StrictUpstream.ps1，恢复见 strict/Repair-StrictGermany.ps1、RouteHealth.cs 和 ExitChecks.cs。恢复不读取未提交的下拉框选择。测试见 tests/test_route_health.ps1、test_vultr_transport.ps1 和 test_stop_boundary.ps1。
5. 发布时分别核对 exe、配套脚本及诊断文件的哈希。升级单独替换界面时保留已运行核心；先检查 Edge 是否接入和操作是否进行中。启动托盘用 --tray。
