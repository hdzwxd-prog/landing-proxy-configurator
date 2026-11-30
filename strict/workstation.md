# Windows 共享工作站的 CLI 断网保护

2026-12-01 更新：独立 Windows 服务和日常 CLI 入口已部署到 `a6000-1`。两个德国出口均已通过无账号公网验证。日常命令及验收范围见[工作站服务说明](../workstation/README.md)。以下为服务上线前的断网基线测试。

2026-11-30 在 a6000-1 验证了程序级出站限制。直接运行 `claude` 仍指向原安装。原安装、工作目录中的 CLI 副本和无账号探针都已写入 Windows 持久阻断规则，只允许连接 TCP 127.0.0.1:28485。当时该端口没有监听，德国代理服务尚未部署。

使用 MSVC 编译 StrictNetworkLock.cpp 时增加 /DWORKSTATION_LANDING，将工作站过滤器与桌面配置器的过滤器分开。工作站工具以管理员权限运行。首次安装前核对目标目录 ACL、二进制哈希、CLI Authenticode 签名和端口占用，并确认此工具的 status 返回 persistent_filters=0。已有规则时使用 ensure 和 verify，不重复执行 install。示例针对当前工作目录：

```powershell
$defaultCli = (Get-Command claude.exe -CommandType Application).Source
.\WorkstationNetworkLock.exe verify --app $defaultCli 28485 --app C:\Xiangdong\ClaudeLanding\claude.exe 28485 --app C:\Xiangdong\ClaudeLanding\isolation-check.exe 28485
.\isolation-check.exe 28485 7897
```

实测临时 TCP 接收器收到探针连接，Clash 7897 和公网 IPv4 返回 10013，测试端口的 UDP 接收器未收到数据。关闭 TCP 接收器后同端口返回 10061，Clash 仍返回 10013。公网 IPv6 返回 10051，未计入阻断证明。检查没有使用 Claude 账号。此处未部署登录凭据、订阅或德国服务器密钥。程序路径规则不涵盖任意子程序，也无法保护秘密免受同一共享管理员读取。

撤销本次独立过滤器时使用该目录的 WorkstationNetworkLock.exe remove。不得在保留可用专用 CLI 的同时撤掉其网络保护。
