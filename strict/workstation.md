# Windows 共享工作站的 CLI 断网保护

2026-11-30 在 a6000-1 的独立工作目录验证了程序级出站限制。共用账号原有的 claude 命令继续指向原安装。本次工作站副本在 C:\Xiangdong\ClaudeLanding\claude.exe，允许连接的唯一目标是 TCP 127.0.0.1:28485。该端口尚未接入生产代理。

使用 MSVC 编译 StrictNetworkLock.cpp 时增加 /DWORKSTATION_LANDING，将工作站过滤器与桌面配置器的过滤器分开。工作站工具以管理员权限运行。首次安装前核对目标目录 ACL、二进制哈希、CLI Authenticode 签名和端口占用，并确认此工具的 status 返回 persistent_filters=0。已有规则时使用 ensure 和 verify，不重复执行 install。示例针对当前工作目录：

```powershell
.\WorkstationNetworkLock.exe verify --app C:\Xiangdong\ClaudeLanding\claude.exe 28485 --app C:\Xiangdong\ClaudeLanding\isolation-check.exe 28485
.\isolation-check.exe 28485 7897
```

实测临时 TCP 接收器收到探针连接，Clash 7897 和公网 IPv4 返回 10013，测试端口的 UDP 接收器未收到数据。关闭 TCP 接收器后同端口返回 10061，Clash 仍返回 10013。公网 IPv6 返回 10051，未计入阻断证明。检查没有使用 Claude 账号。此处未部署登录凭据、订阅或德国服务器密钥。程序路径规则不涵盖任意子程序，也无法保护秘密免受同一共享管理员读取。

撤销本次独立过滤器时使用该目录的 WorkstationNetworkLock.exe remove。不得在保留可用专用 CLI 的同时撤掉其网络保护。
