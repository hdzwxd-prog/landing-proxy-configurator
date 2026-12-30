# 落地代理配置器 1.0

本机只有一个应用入口，地址为 127.0.0.1:18485。可手动选择 Vultr（192.248.188.234，SSH 或原配置的 VLESS）或 NAS04（212.121.132.230，SSH）。
订阅和节点由 Clash 或 Wanda 管理。配置器不写系统代理，不改动 Codex 的网络设置。

1. 启动 Clash 或 Wanda，在对应客户端选择订阅和节点。服务停止时，选好上游和出口，再点「开启落地」。
2. 运行中先选好上游和出口，点击「验证并切换」才会应用。点「重新连接」也会先在独立端口核对目标公网 IP。试连失败保留原线路，通过后再切换并断开旧连接。切换已开始但无法确认生效时会停止入口。故障不自动换出口。192 在 Clash 下优先 VLESS 443，在 Wanda 下优先 SSH 22。只有手动操作时才会在同一服务器试另一协议。212 只使用 SSH 22。
3. 切换后在正式入口复测公网 IP。点击「检测出口」可随时复测，检测不访问 Claude。正常时约 20 秒检查一次，首次超时约 3 秒后复测。连续两轮未连通时，同时检查原连接和同线路新连接。仅当新连接出口匹配且旧连接仍不可用时重建。试连失败不增加重启等待时间。
4. Firefox 和 Claude 使用各自已有的应用配置。界面独立显示应用配置与规则核对结果。「待核对」或「未登记」需要处理，不能根据线路绿色状态推断已隔离。「查看 Claude 本机连接」只读取当前 TCP 连接，无法追溯登录时的地址。
5. Edge 默认不接入。需要时勾选开关并在 Edge 实测。只有确认使用同一入口的[会话扩展](edge-extension/README.md)才能开启。
6. 关闭窗口会收进托盘。停止或彻底退出会停止服务并撤销 Edge 接入，保留已安装的应用隔离规则。

Claude Code 的现有原生引擎路径有独立规则；任意终端/Python/Node 子进程及未来新路径不在全部覆盖声明内。
保护范围和无账号验收见 [strict/README.md](strict/README.md)。

## 使用与验收边界

- 服务器地址不符时，候选线路被拒绝。正在使用的入口实测 IP 错误或内核规则明确不符时，程序尝试停止并写入持久锁。先核对地址，再手动开启。采样有间隔，无法追溯或保证每个请求的出口。
- 192 的 VLESS 身份依赖原域名。试连前通过所选上游作 HTTPS DNS 查询，只有唯一 IPv4 结果等于目标时才进行 VLESS 验证。域名不可核实时，仍可尝试同一服务器的已固定主机密钥的 SSH，不访问陌生服务器。
- 完整回归用 Windows PowerShell 执行 `powershell -NoProfile -File tests/run_regression.ps1`。需要 .NET Framework、Python、Node 和已安装的转发内核。回归用临时目录和本机回环，不启动真实账号。
- 应用路径核查运行 `diagnostics/Test-ApplicationCoverage.ps1`。涉及安装过滤规则的操作必须在受信任的管理员环境确认。只在核查当前路径后使用 `strict/Update-CodeIsolation.ps1` 补装缺失路径，并重新核实应用及无账号测试。该操作不属于离线回归。
- [架构、运行边界及验收记录](docs/stability-1.0.md)

## 诊断和复盘

[项目记忆](PROJECT.md) 跟踪当前架构和验收边界。用 `diagnostics/Test-LandingHealth.ps1 -SkipNetwork` 检查本机，去掉参数会通过 18485 测试出口。

[2026-11-06 事故复盘](docs/2026-11-06-incident.md) 区分事实、误判、根因、修正和剩余验收。

- 界面“导出网络诊断（只读）”：不访问网站，不启动 Claude，不读取密钥、订阅或账号。
- CLI：`powershell -File diagnostics/Get-LandingDiagnostics.ps1`。
- 失败请求不明时，显式以管理员运行 `diagnostics/Trace-EdgeConnections.ps1`：
  采集 12 秒连接元数据，匹配 Edge 网络 PID、创建时间及证据时效。不自动打开网页、不抓数据包。
- 结果在 `%LOCALAPPDATA%/LandingProxyConfigurator/Diagnostics`。只分享脱敏 network 报告，原始跟踪留在本机。
- 没有请求证据就是未验证。别的进程被拦截不能归因给 Edge。

## 源码、构建和发布

源码在本仓库；桌面只保留当前 EXE。构建运行 `powershell -File Build.ps1`，产物在 `bin/`。
运行脚本在 `%USERPROFILE%/.ssh` 和 `.ssh/GermanyRouter`；密钥、运行配置、日志和会话备份不入 Git。
桌面/脚本升级前备份到 `%LOCALAPPDATA%/LandingProxyConfigurator/Archive` 并保存 SHA256 清单。

禁止将未通过真实浏览器验收的 Edge 会话功能宣称为完整交付。
部署到现有运行环境时先核对旧持久策略；必要迁移必须显式处理，不能自动覆盖组织策略。
旧 `Configure-Edge-Landing.ps1` 只保留 Restore/Status 迁移路径，Enable 已拒绝新增永久策略。
自启保持禁用；构建和部署不重新注册或开启计划任务。

## 离线验证

- `node --test tests/test_edge_session.mjs`
- `python tests/test_native_host.py`
- `python tests/test_no_system_proxy_writes.py`
- `python tests/test_strict_config.py`
- `powershell -File tests/test_edge_policy.ps1`（隔离测试注册表项）
- `powershell -File tests/test_diagnosis.ps1`
- `powershell -File tests/test_stop_boundary.ps1`（隔离目录与模拟进程）
- `tests/EdgeLeaseTest.cs`：随机命名管道，不接入真实浏览器。

上述测试不等于真实浏览器、真实账号或电脑重启验收。

## MCP / 命令行诊断

`diagnostics/Set-EdgeSession.ps1 -Action status` 只读；`on` / `off` 调用与 GUI 相同的开关逻辑。
命名管道仅授予当前 Windows 用户访问，没有 TCP 控制端口。未连接扩展时拒绝启用，浏览器确认也不等于出口验证。
`bin/EdgeProbeCli.exe` 打开日常 Edge 中的检测页，读取浏览器实际请求得到的出口，然后跳转 IP.SB；不更改代理，不访问 Claude。

2026-11-06 的无账号真实 Edge 开关/通信桥崩溃/GUI 崩溃测试已通过，见事故复盘。
历史测试只覆盖当时版本。升级后需等待 Edge 加载对应扩展并重新实测。
