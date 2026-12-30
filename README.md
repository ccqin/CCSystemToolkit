# 乱七八糟工具箱

基于 **Avalonia 12 + .NET 10** 的 Windows 系统管理工具合集：卡片式主页（卡片按页签分组：🛠 系统管理 / 💻 开发工具 / 🤖 AI 工具 / 🔌 MCP 服务）+ 一个工具一个模块（ToolModule）。当前内置 **14 个工具 + 统一日志**：AI 绘图、路由管理、权限医生、清理右键菜单、COM 扩展管理、开机启动项（含服务/计划任务）、PLC IP 扫描、流量监控、安全弹出、串口 MCP、Telnet MCP、ADB 手机控制、文件传输（FTP/SFTP/SCP）、仓库同步（刷新 GitLab 从 GitHub 导入的项目）。

> **开发者/AI 助手请先读 [AGENTS.md](AGENTS.md)**：架构约定、新增工具标准流程、构建验证纪律与历史踩坑清单。

## Microsoft Store 与隐私

本项目同时提供 GitHub ZIP 便携版和 Microsoft Store 桌面 MSIX 版。Store 包使用 `Windows.FullTrustApplication`，不迁移为 UWP。Partner Center 正式包身份为：

```text
Name:      qins.460748C99101D
Publisher: CN=00588731-3034-463D-B8FD-357AAFC3D4E4
```

从仓库根目录生成未签名商店上传包：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\docs\tools\build-msix.ps1
```

包会输出到 `artifacts\SystemToolkit_<版本>_x64.msix`。本地测试证书只用于旁加载调试，不能上传商店；正式包上传后由 Microsoft 签名。完整打包脚本为 [`docs/tools/build-msix.ps1`](docs/tools/build-msix.ps1)，打包约定见 [docs/store-msix-test.md](docs/store-msix-test.md)，商店文案见 [docs/store-listing.md](docs/store-listing.md)。

隐私政策正文见 [docs/privacy-policy.md](docs/privacy-policy.md)。应用主要在本机运行，不运营开发者云端账户、广告或遥测服务器；主动使用 GitHub、GitLab、FTP/SFTP/SCP、Telnet、ADB、AI 绘图或 MCP 时，必要数据会发送到用户配置的目标服务。正式上架前需将隐私政策发布到公开 URL，并补齐开发者名称、联系邮箱和正式日期。


## 功能总览

| 工具 | 功能 |
|------|------|
| 🌐 **路由管理** | **总览**：统计卡片 + 自动诊断（多条默认路由、缺失 on-link 直连路由可一键修复、跨网卡网段冲突、APIPA、代理/VPN TUN 接管提示）。**路由表**：全部 IPv4/IPv6 路由，按网卡筛选、按目标/网关/接口搜索，添加（可选持久 `-p`）/修改/删除（核心系统路由受保护），每步显示等效 `route add` / `netsh` 命令。**网卡**：状态、IP、网关、接口跃点，IP 缺直连路由红字告警。**备份**：JSON 备份（路由+网卡快照）、差异对比、增量合并/完全恢复、安全快照、按网卡名重映射接口索引、导入导出。**帮助**：9 章中文文档。 |
| 🔐 **权限医生** | 诊断/修复文件夹 ACL 权限（安装程序“错误 5：拒绝访问”等问题）：**诊断报告** = 写入实测（真实创建/删除子目录）+ 当前用户有效权限 + 所有者/继承状态 + 问题清单（孤儿 SID、断继承、缺权限）；**权限明细表** 列出全部 ACL 条目（身份/权限/应用于/继承来源，标注孤儿 SID 与匹配当前用户的条目）；**一键修复**（授予修改权限 / 恢复继承 / 取得所有权）或复制等效 `icacls`/`takeown` 命令到管理员终端。 |
| 🧹 **清理右键菜单** | 按「右键场景」管理经典右键菜单（Win11 在「显示更多选项」中），三个 Tab 页：**场景视图**（左选场景：任意文件/文件夹/空白处/驱动器/后缀动态发现，右侧模拟真实菜单逐项开关，显示本场景条目数）；**来源视图**（按软件聚合成可展开组，一键禁用/启用全部注入点）；**全量列表**（搜索过滤、列宽可调）。扫描覆盖 `*`/`Directory`/`AllFilesystemObjects` 等通用根 + `SystemFileAssociations` + `.后缀→ProgID` 间接路径（exefile 等）。自动检测**软件卸载残留**（命令指向不存在的文件，一键清理）、识别 Microsoft/系统项并保护。禁用走 HKCU（完全可逆）、删除前自动 .reg 备份可还原；共享详情面板实时读取注册表值与文件版本信息、生成等效 reg 命令（可复制）；搜索三视图联动；扫描等待遮罩；shellex 禁用后可一键重启资源管理器。 |
| 🧩 **COM 扩展管理** | 管理 Shell COM 扩展：右键菜单的**动态项**（如“发送到手机”，注册表搜不到文字）、**图标叠加**（系统上限 15 个，超出的排队浪费）、缩略图、预览窗格、属性页。描述三级回退（**Approved 官方清单 → CLSID 组件名 → 键名**）；**疑似菜单文字分析**：以纯数据方式映射 DLL（不执行代码）遍历字符串资源，启发式筛出该扩展实际显示的菜单文字（如夸克的“发送到手机/PDF转Word…”），点击行展开二级详情查看；DLL 残留检测、按 CLSID 聚合注册点、类型筛选与搜索；黑名单禁用可逆 + 一键重启资源管理器；扫描等待遮罩。 |
| 🚀 **开机启动项** | 两个 Tab 页。**🚀 启动项**：覆盖 **全部 10 类启动位置** —— 注册表 Run/RunOnce（HKCU/HKLM/32位）、组策略 Run、启动文件夹（用户/全局）、Winlogon（Userinit/Shell 追加监控位）、Active Setup、HKU\.DEFAULT·Run、**UWP 应用 StartupTask**（AppModel 状态读写，与系统设置同一存储）；禁用走系统 **StartupApproved**（与任务管理器互通、可逆）；Winlogon/ActiveSetup 只读防误改；残留检测（无引号含空格路径正确解析）；删除自动备份可还原；支持新增 HKCU·Run。**⚙ 服务**：全部用户态服务（Start 类型/账户/svchost 宿主 DLL/来源/残留），筛选 + 一键改启动类型（自动/手动/禁用，需管理员）。**📋 计划任务**：基于 [dahall/TaskScheduler](https://github.com/dahall/TaskScheduler)（COM 通道，加固系统锁死 TaskCache 注册表/Tasks 目录时依然可用），全部任务按触发器类型标注（登录=自启动置顶/开机/定时/事件/空闲/会话），上次/下次运行时间、来源、残留检测；筛选（登录触发/仅第三方/全部）+ 启用禁用开关 + 删除（系统任务需管理员）。 |
| 📡 **PLC IP 扫描** | ARP 网段扫描发现设备（WinForms 版 PlcIpScanner 迁移）：网卡选择（★自动=全部在线网卡源地址池，多网卡同网段不漏设备）、网段解析（`192.168.1` / `192.168.1.0/24` / `192.168.1.10-60`，多段换行/分号）、SendARP 64 并发探测、自动清理失效 ARP 缓存、TCP 端口探测与识别（**102=西门子 S7 / 502=Modbus / 44818=EtherNet-IP / 21+23=★疑似 SC 设备**，金色标注）、**每行「🔍 探端口」按钮可改端口后补测**、进度条+剩余时间、隐藏本机结果、双击行复制 IP。扫描设置和上一次扫描的结果会记住，重启后结果表还在（注明是上次什么时候扫的；「清空结果」一并清除）。 |
| 📶 **流量监控** | **历史落库（SQLite）**：监控运行期间每 5 秒把各进程流量增量写入 %LOCALAPPDATA%/SystemToolkit/toolkit.db（保留 14 天），「📊 历史分析」页按时间范围（15 分钟/1 小时/6 小时/今天/3 天）汇总各进程上下行——事后分析“这段时间谁耗的流量”，**双击/右键任意进程行打开流量曲线弹窗**（自绘折线图：绿下行/橙上行、悬停读值、峰值与合计统计）；采样间隔 5 秒。**双击/右键曲线**：下行蓝实线/上行橙虚线（色盲安全），悬停读值。**「🛡 代理分析」页**：对接 Clash/FlClash 内核 external-controller 连接表——回答“FlClashCore 的流量究竟是谁走的”：按进程聚合（谁在走代理）+ 活跃连接明细（进程/目标/规则/出口节点/上下行），支持 5 秒自动刷新；代理分析地址与自动刷新会记住（Clash 密钥属于隐私信息，不保存）。统一日志同样落库（保留 30 天）。实时查看**哪个进程在下载/上传**（内核 ETW TCP+UDP 事件按进程归因，任务管理器同源机制）：按下载速率排序的进程表（速率/会话累计/TCP 连接数）、总速率与最活跃进程统计卡；**右键进程**：查看详细信息（路径/公司/版本/命令行 + 该进程全部 TCP 连接表：本地→远程/状态）、打开文件位置、网上搜索、复制进程名、结束进程树。需要管理员。 |
| 🔌 **串口 MCP** | 内置 **MCP 服务器**（streamable HTTP，仅监听本机回环，需接入令牌），让 **AI 客户端通过标准 MCP 协议直接操作串口**：7 个工具（枚举串口含设备描述 / 打开（默认 115200 8N1，DTR/RTS 拉有效与 Xshell 一致，`line_history` 行历史容量 0=全部缓存）/ 关闭 / 收发（支持 `\r \n \t \xNN` 转义与 HEX，`newline` 自动补回车，发送后等待应答）/ **读数据（实时读缓冲 + `lines` 最近 N 行 + `from_line`/`to_line` 行号范围，行历史带行号可配置容量）** / 清空接收缓冲 / 状态）。卡片内**实时监控收发**：`AI→串口`、`串口→返回`、手动发送、**`AI调用`**（每次 MCP 调用的参数摘要）逐行着色；**串口返回按行缓冲显示**（收到换行符才整行显示，超长截断悬停看全文，空闲 150ms 兜底显示半行）；**方向筛选标签**（全部/串口返回/AI→串口/AI调用/手动/系统/错误，多选过滤）、HEX 显示切换、自动滚动、**多选右键复制**（左键单击清空多选）、累计统计；手动发送测试（文本/HEX，**附加回车开关**），串口设置含「历史」输入框（行历史容量，0=全部缓存）。服务启停/端口/接入授权（令牌）在顶栏「🔌 MCP 服务」弹窗统一管理：按 AI 客户端生成可启停/吊销的令牌，一键复制含令牌的接入 URL，统计各客户端调用次数与最近使用。串口参数（串口、波特率、数据位、校验、停止位、行历史容量）和 HEX 显示等偏好会记住，重启后还是上次的；收发监控记录保存在本机 SQLite（最多 5000 条），重启后还在，「清空」连库一起清。 |
| 🖥️ **Telnet MCP** | 连接 telnet 主机执行命令（TCP + RFC854 IAC 协商过滤），**AI 经 MCP 协议连接/发命令/等提示符**：6 个工具（telnet_connect 支持用户名密码自动登录与 UTF-8/GBK 编码 / disconnect / send / read_until / read / status）。卡片实时监控交互内容（远端返回/AI→远端/手动/系统/AI调用筛选着色），手动发送；记录落 toolkit.db 的 telnet_records 表，连接参数记设置表（密码不落库）。 |
| 📱 **ADB 手机控制** | 设备列表按 `transport_id` 绑定当前 USB/Wi‑Fi 会话，支持 `adb.exe` 自动检测或选择、Android 屏幕 PNG 镜像、鼠标点击/拖动、返回/主页/最近任务/电源/音量/唤醒及手动保存截图。本地「ADB 命令」现在位于独立页签（`tab-adbcommand`），输入框（`input-adbcmd`）支持 `adb shell wm size` 或 `shell wm size`，按 Enter 或执行（`btn-adbrun`）。完整输出区（`tb-adboutput`）显示命令回显、退出码、全部标准输出和错误输出，支持滚动和横向查看；超时 2 分钟，各输出流最多显示 65536 字符。停止（`btn-adbcancel`）后显示已停止，清空（`btn-adbreset`）、换机或离开页面清除内容。不写入工具日志，不对 MCP 开放。命令可能修改设备数据，请勿输入密码或运行不可信命令。「安装 APK…」（`btn-adbapk`）选择本地单个 APK，核对目标设备再确认（`btn-adbapkconfirm`）或取消（`btn-adbapkcancel`）。使用 `adb install -r`，允许覆盖更新，不自动授权；安装状态见 `tb-adbapkstatus`，停止等待（`btn-adbapkstop`）不保证手机端取消。仅手动界面可用。镜像采用 Android `screencap`，画面显示尺寸与实际帧率；返回主页暂停取帧，再进入恢复镜像。停留在本页且未镜像时约每 2 秒刷新设备；同一手机重连后可恢复单设备选择，但不会沿用旧连接的授权或自动恢复镜像。折叠屏合盖点亮外屏后可点「使用当前亮屏」（`btn-adblitdisplay`），按物理屏号取帧、逻辑屏号发送操作；切屏后需重新授权。锁屏截图失败时会核对原连接，手机在线则自动重试取帧。仅在本机「锁屏密码」框输入，确认手机显示空白密码框。未授权 AI 时可手动「唤醒密码盘」「输入解锁」（`btn-adbwakepin` / `input-adbpin` / `btn-adbunlock`）；授权 AI 后可点「允许 AI 解锁一次」（`btn-adbarmpin`，`btn-adbcancelpin` 取消），任一有效网关客户端可用 `adb_unlock_once` 提交一次，只接受可选 `serial`，不要在聊天或工具参数中传密码。待用密码仅留内存，60 秒超时、消费、切换连接或撤权即清除。支持 1–64 位可打印 ASCII（不含 `%s` 组合），不自动重试；请仅在可信电脑和手机上使用。ADB MCP 提供设备列表、屏幕尺寸/截图、设备状态、点击/滑动、受限文本输入、系统按键、唤醒、AI 操作记录。AI 默认关闭；操作者需在卡片中逐连接授权当前设备，切换/断开设备或停用能力立即撤权；多设备不自动择机，不提供任意 shell/原始命令；文本只允许普通 ASCII 字符且不记录输入内容。MCP 截图通过统一网关返回标准 PNG Image Content，截图和认证凭据不写操作记录。操作摘要保存在 `toolkit.db` 的 `adb_records`（最多 2000 条），ADB 路径保存在设置表。 |
| 📋 **操作日志** | 以工具卡片形式进入的完整日志页：按级别（信息/成功/错误）与来源（各工具）筛选，实时统计“共 N 条 · ✔ · ✘”，一键清空；与状态栏“日志”Flyout 共用同一份数据。选中一条日志可点「AI 解释」：把这条日志发送到程序设置里配置的默认 AI API，简要解释原因与排查方向；未配置时直接打开「设置 → AI API」。AI 调用可能产生费用，日志中若有敏感内容，请先确认再发送。**重启后能看到以前的日志**：启动时从本机 SQLite 读回最近 500 条（库里保留 30 天），「清空」连库里的记录一起清。 |
| 📤 **文件传输** | **统一站点管理（FTP / SFTP / SCP 协议在添加/编辑站点时选择；SFTP/SCP 走 SSH 密码或私钥认证，FTP 被动模式可选）+ 手动传输（协议跟站点走）+ 远程浏览 + 传输记录 三页**，内置**传输 MCP 服务器**（默认端口 8643，令牌授权同串口 MCP）：AI 可调 5 个工具——`list_transfer_sites`（站点清单，不回显密码）/ `transfer_file`（按站点上传下载，SFTP 自动逐级建远程目录）/ `transfer_file_direct`（免站点直接传连接参数）/ `list_remote_dir`（列远程目录，SCP 不支持）/ `delete_remote_file`（删远程文件，FTP/SFTP/SCP 三协议）/ `get_transfer_status`。站点编辑弹窗内**就地「测试连接」**（用当前填写内容验证连通性与认证，结果彩色显示——填错当场改；结果同时进传输记录）；**「远程浏览」页**：选站点列目录、双击进入子目录、上级/刷新、选中文件一键下载、把当前目录**「填为上传目标」**自动回填对应协议表单。**传输记录页**实时显示每次传输（协议/站点/文件/大小/耗时/速度，AI 调用参数摘要中密码自动脱敏）。站点持久化 `%LOCALAPPDATA%\SystemToolkit\transfer-sites.json`（密码明文，注意保管）。传输记录保存在本机 SQLite，重启后还在，「清空」连库一起清。 |
| 🔄 **仓库同步** | 刷新 GitLab「仓库 URL 导入」的项目（GitLab 导入后不会再去上游拉）。**检索项目**：翻页列出令牌持有人所属项目，自动识别上游（GitLab 回显的导入源；没有的可看项目描述里按 bachp/git-mirror 约定写的 `origin:`、手工填，或按站点「上游 URL 模板」推测），行内点「刷新」把 **GitHub 最新的分支与标签**同步到 GitLab。两种引擎：**本机中转**（默认：本机 git 取上游对象到本地裸仓库缓存再推送，任何 GitLab 版本/许可都可用，沿用本机 git 的代理与凭据）与 **GitLab 原生拉取镜像**（Premium / Ultimate；项目已是 GitLab 托管的镜像时走原生「立即更新」）。安全设计：**预览差异**（新增 / 快进 / 分叉 / 多余引用，附提交数与文件增删，不改 GitLab）；新分支与快进直接推；**强制覆盖分叉分支**与**删除上游已删引用**要二次确认（出现「⚠ 确认继续」，点了才执行），强推带 `--force-with-lease`，并报告每个分叉分支上 GitLab 独有的提交数；**上游疑似已清库**的分支（原有文件八成以上被删、剩下的不到一半——比如删库后只留一个说明文件）同样要确认后才推，预览摘要里直接提示。**更新日志**：同步前看会同步过去哪些提交、文件怎么变、上游现在还有哪些文件，可在 GitHub 网页上对比，可把上游文件导出到本机文件夹打开（本机缓存是裸仓库，没有能直接打开的文件）。站点弹窗里「访问令牌」旁的 **❓ 权限怎么配** 弹出气泡（带 GitLab 令牌页面的截图和按分组的清单，权限名照 GitLab 界面的写法；令牌不对或权限不够时自动弹出）；**测试连接**会显示令牌的授权（经典令牌的范围、精细权限令牌的逐项授权）和 GitHub 的访问方式，缺推送权限当场提醒；访问 GitHub 默认走 Windows 系统代理（git 自己不读系统代理），令牌读不了 GitLab 仓库时自动改用试推比对；GitLab 地址填成项目页面地址（如 `https://gitlab.com/组/项目`）会被当场拦下；推送方式可选 **HTTPS + 访问令牌**（默认）或 **SSH（本机密钥）**，可选 **同步 Git LFS 对象**；报错会区分「GitLab 返回的权限问题」与「不是 GitLab 给的响应（前置网关 / WAF / 统一认证 / 本机代理）」。另有批量刷新、停止、同步记录、清理缓存；预览、更新日志在 2 分钟内不重复连 GitHub，「开始同步」总是读最新的；导入源里的凭据与令牌在显示 / 日志 / 错误信息里一律脱敏。**同步记录**保存在本机 SQLite（`toolkit.db`）里，重启后还在，每个项目上次的同步状态也一并恢复；站点增删改、保存上游地址等操作同样留痕。项目表的列宽可以拖动表头边缘调整，调好的宽度会记住（「↺ 列宽」恢复默认）；表格里的上游地址是链接，点一下在浏览器里打开上游仓库页面（ssh 写法的地址会换算成网页地址）。 |
| 💾 **安全弹出** | U 盘 / 移动硬盘提示「设备正在使用中」时的排查工具。**左栏列出可弹出的设备**（以「可弹出的那个设备节点」为单位，与任务栏「安全删除硬件」列表一致：USB / 可热插拔 / 介质可移动的才列，内置盘不出现；多槽读卡器、多分区归成一个设备），显示盘符、卷标、容量、类型；**插拔自动刷新**（`CM_Register_Notification`，不需要管理员）。**一键安全弹出**：与系统托盘同一机制（`CM_Request_Device_Eject`），**普通权限即可**；被拒绝时把 veto 类型翻成中文并给出下一步（卷拒绝 = 还有程序打开着文件 / 目录）。**查占用**：选中设备即自动扫描系统句柄表（`NtQuerySystemInformation` + `NtQueryObject`，Process Explorer 的做法），列出哪些进程打开着哪些文件 / 目录 / 卷，按进程归类（资源管理器 / 服务 / COM 代理主机 / 应用，服务带显示名）。清理手段：**优雅关闭**（给主窗口发关闭消息）、**结束进程**、**强制关闭句柄**（关掉对方进程里指向这个设备的句柄，先核对名字再关——对方程序可能因此出错）、**重启资源管理器**；后三个要二次确认（出现「⚠ 确认继续」，点了才执行）。普通权限查不了服务 / 系统进程（如实显示「N 个进程因权限无法检查」），右上角可一键以管理员重启；本工具不保存任何数据。 |
| 🧩 更多工具开发中 | 新工具以 ToolModule 模块接入（见下文）。 |
| 🏠 **主页** | 工具卡片按页签分组：**🛠 系统管理**（系统类工具 + 操作日志 + 占位卡）、**💻 开发工具**（仓库同步）、**🤖 AI 工具**（AI 绘图、Pi 子代理配置）、**🔌 MCP 服务**（串口 MCP / Telnet MCP / ADB 手机控制 / 文件传输）。工具模块声明归属（`Group`），不声明的进「系统管理」。**MCP 状态条在标题栏**（「🔌 MCP ● 运行中 ▾」，点一下弹出四个能力的启用开关与网关启动 / 停止——关掉的能力即从网关清单移除，设置会记住）；气泡标题行右侧的「MCP设置⚙」打开 MCP 设置窗口（端口、接入授权令牌、能力明细）。各工具页里不再放状态行。卡片背景自定义：⚙ 菜单（12 色色板/取色器/本地图片），默认绿底白字，配置持久化（按工具保存，和分组无关）。应用图标用仓库 `icons/` 里的 stack-icon：exe 文件、任务栏 / 窗口、托盘同一套多尺寸图。 |
| 🎨 **主题** | 标题栏「设置⚙」程序设置里的**主题下拉**（跟随系统 / 浅色 / 深色，DynamicResource 即时刷新，选了会记住）；全局控件统一圆角、卡片阴影与悬停上浮动效。
| ⚙ **程序设置** | 标题栏「设置⚙」打开独立的「程序设置」窗口：主题、✕ 关闭按钮的行为、**开机自动启动**（写当前用户的启动项，可配「启动后直接藏到托盘」）、**启动程序时自动启动 MCP 网关**（默认开：程序常驻托盘，AI 客户端随时能连）、**AI API 档案**（OpenAI 兼容 API：Base URL / 密钥 / 默认模型；密钥以 Windows 当前用户 DPAPI 加密）、退出程序。**单实例**：程序已经在运行时再次双击 exe，不会开出第二个，而是把已有的窗口拿到前台（藏在托盘里就先显示出来）。 |
| 📌 **托盘** | 点标题栏的「—」藏到系统托盘（MCP 网关继续运行）；**单击托盘图标**或右键菜单「显示主窗口」恢复。**关闭按钮 ✕ 默认也是藏到托盘**（Alt+F4、系统菜单「关闭」同理），在标题栏「设置⚙」程序设置里可以改成「点 ✕ 直接退出」，这个选择会记住。真正退出：程序设置里的「退出程序」或托盘右键「退出」。Win+D 这类系统级最小化不受影响；系统关机不会被拦。程序已在运行时再次双击 exe 只会把窗口拿回前台（单实例）。 |

## AI 绘图

进入「🤖 AI 工具 → 🎨 AI 绘图 → API 设置」，填写站点名、HTTPS Base URL 和 API Key（本机回环可用 HTTP）。地址可带自定义前缀、`/v1` 或完整的 `/v1/images/generations`。**测试连接并获取模型**与**刷新模型**只请求 `GET /v1/models`，显示 HTTP 状态、耗时和模型数量。按名称筛选不代表实际支持绘图。预置 `gpt-image-2.6-flare`、`gpt-image-2.6-sunburst`；未列出的模型也能手动添加，勾选并设置默认后保存。切换站点前请先保存。

- 文生图用 `POST /v1/images/generations`，参考图用 `POST /v1/images/edits`，支持 `data[].b64_json` 或 HTTPS 图片链接。仅支持 OpenAI 兼容的同步返回。参数选「自动」不发送对应字段，具体规格取决于供应商。可添加、拖入、粘贴 PNG/JPEG/WebP（最多 4 张、每张 20 MB）。
- **测试生成**确认后真实请求一张图；**生成图片**直接调用所选站点并上传提示词和参考图，均可能计费。取消或超时不一定终止服务端任务。滚轮缩放、拖动平移、双击大图。恢复历史参数不恢复参考图，生成前请核对站点、模型和参考图。
- `%LOCALAPPDATA%\SystemToolkit\aiimage\` 下保存 `sites.json`（密钥由 Windows 当前用户 DPAPI 加密）、`images`（原图，可更改目录）、`thumbnails`、`metadata`（作品信息、可选明文提示词）、`templates.json`（手动保存的明文模板）。`toolkit.db` 的 `aiimage_records` 索引最近 2000 条，不自动删除旧文件；`aiimage.params`、`aiimage.widths` 保存偏好。删除记录默认保留原图。
- 工作台和 API 设置均可打开「调用日志」（`btn-ai-log`、`btn-ai-sitelog`）。列表保留本次运行最近 200 次调用，支持只看失败、复制响应或详情。详情包括接口、模型、参数、耗时、HTTP 状态及可识别的服务端错误字段，不保存请求正文；分享前请检查服务端回显。退出即清空。
- 生成提交后进入本地任务队列，不阻塞其他页面；默认并发 1，可在「任务队列」改为 2～4。任务保存了站点、模型、提示词、参考图和输出目录快照，支持取消等待/停止等待、查看详情、手动重试；取消不保证服务器停止计费。队列只保留当前运行时任务，重启后不恢复。
- 勾选「双模型对比」并选择第二个模型后，点击生成前会明确提示将发送两次真实请求。两个结果使用同一个 Pair 标记写入历史，历史区可多选两张作品或选中一张对比作品，点击「对比查看」打开左右并排窗口，显示模型、耗时、提示词和两个原图。
- 历史作品支持多选、全选、批量收藏、批量删除记录、批量删除原图；删除记录默认保留文件。作品文件移动后历史仍保留元数据，但预览会提示无法打开。
- UIA：`btn-ai-settings`、`input-ai-url`、`input-ai-key`、`btn-ai-check`、`list-ai-models`、`btn-ai-savesite`、`combo-ai-model`、`input-ai-prompt`、`btn-ai-queue`、`combo-ai-concurrency`、`grid-ai-jobs`、`chk-ai-compare`、`combo-ai-secondmodel`、`btn-ai-compare`、`btn-ai-selectall`、`btn-ai-generate`、`list-ai-history`。

## Pi 子代理配置

进入「🤖 AI 工具 → ⚙️ Pi 子代理配置」。读 Pi（pi-subagents 包 / 用户与项目 agent 目录）里的子代理定义文件（YAML frontmatter：名称、描述、tools、acceptanceRole、thinking、runner），**每个角色一行**：角色（含来源与定义里声明的 thinking）/ 用途 / 模型下拉 / 思考深度下拉 / AI 建议。范围可选全局（`~/.pi/agent/settings.json`）或项目（`<项目>/.pi/settings.json`），保存时写 `subagents.defaultModel / defaultThinking` 与 `agentOverrides.<角色>.model / thinking`，不改其它键。

- **外部 CLI 代理**（claude-code / codex-exec / cursor-agent 及其 writer 版，`runner.type: external-cli`）：模型与思考深度由它自己的 CLI 决定，行上带「外部 CLI」标记、下拉置灰、保存时跳过——配了也不生效，不如不配。
- **AI 分析全部角色**：把全部角色的 frontmatter 摘要（不含正文提示词）发给程序设置里的默认 AI（见「全局 AI API」），返回每个角色的中文职责、是否需要思考深度、建议值和理由，显示在「AI 建议」列（悬停看全文）。请求按 3 个角色一组、最多 3 组同时发，流式接收；429 / 5xx / 超时这类瞬时错误自动重试一次，某一组两次都失败也不丢其它组的结果（状态行用 △ 列出哪组、什么错，再点一次重试）。**只是建议，不改配置**；定义文件变了才需要重新分析（按定义摘要算缓存，切换范围不重复请求）。未配置默认 AI 时直接打开「设置 → AI API」。
- 模型清单由 `pi --list-models` 读取（「刷新可用模型」先跑 `pi update --models`），不读取也不显示 API key；配置里有但清单里没有的模型会带「未在可用列表中」标注保留。
- UIA：`combo-piagent-scope`、`tb-piagent-path`、`input-piagent-project`、`btn-piagent-project`、`btn-piagent-refresh`、`btn-piagent-load`、`btn-piagent-analyze`、`btn-piagent-save`、`combo-piagent-default`、`combo-piagent-default-thinking`、角色表 `grid-piagent-roles`（行 Name = 角色名；每行 `tb-piagent-name-<角色>`、`combo-piagent-role-<角色>`、`combo-piagent-thinking-<角色>`、`tb-piagent-ai-<角色>`）、`tb-piagent-status`。

## 全局 AI API

打开标题栏「设置⚙ → AI API」，新增一个 OpenAI 兼容 API 档案（名称、Base URL、API Key、默认模型、超时），点「获取模型」只请求 `GET /v1/models`，不会发起对话请求；「测试对话」会发送真实的 `POST /v1/chat/completions`，执行前会确认，供应商可能收费。仅支持 HTTPS（本机回环允许 HTTP），兼容 OpenAI Chat Completions 的服务；第一版不支持原生 Anthropic / Gemini 协议。

- **对话默认走流式（SSE）**：网关（Cloudflare、1Panel 这类）对“迟迟没有字节”的连接会判超时回 **HTTP 524**——短的只有 15 秒，推理模型先思考再回答时非流式经常被播。流式时思考增量一直在流动就不会被播（同一份 13 角色的分析：非流式稳定在 15 秒被播，流式 26 秒跑完）。服务端不理 `stream` 直接回整份 JSON 时也能解析；带 `stream_options.include_usage` 拿 token 用量，不认这个字段的服务端（400）会自动去掉重试一次并记住。调用日志里流式请求标「流式」。

- 可保存多个供应商档案并指定工具全局默认档案；设置窗口里切换档案时不会回显已保存的密钥，留空保存表示保留原密钥。密钥以 Windows 当前账户 DPAPI 加密，保存在 `%LOCALAPPDATA%\SystemToolkit\ai-profiles.json`，不写 SQLite、不进入普通调用日志。
- 供工具卡片调用的 Shell 接口：`await AiChat.AskAsync(prompt, systemPrompt?, cancellationToken)`，返回文本、模型、token 用量和耗时。没有默认档案时抛 `AiNotConfiguredException`；工具 UI 可调用 `Host.ShowAiSettings()` 打开配置窗口的 AI API 页。
- AI 调用摘要仅在当前运行时保存最近 200 条，不保存请求提示词或密钥。用户应先确认日志、设备信息等内容不含敏感数据，再发送到所选第三方服务；第三方计费与数据处理以其政策为准。
- AI 绘图仍使用自己的独立站点与密钥；它不是全局对话 API 档案，本功能不会迁移或覆盖现有绘图配置。

## 快速开始

```bash
# 构建（需要 .NET 10 SDK）
dotnet build SystemToolkit.sln -c Release

# 运行工具集
src/Toolkit.App/bin/Release/net10.0/Toolkit.App.exe

# 命令行工具：导出网卡 / 路由表 / 诊断（留档对比用）
dotnet run --project tools/RouteDump
```

### 自动发布（GitHub Actions）

推送到 `master` 自动触发 [Build & Release](.github/workflows/release.yml)：构建自包含单文件 exe（**免装 .NET 运行时，解压即用**）→ 打 tag（`v年.月.日.当日序号`）→ 创建 GitHub Release 并附带 zip。也可在 Actions 页手动触发。

### 权限说明

- **查看**路由表、网卡、诊断、创建备份：普通权限即可。
- **修改**路由（增删改、恢复备份、一键修复）：需要管理员。主页/工具内点击“以管理员重启”，UAC 确认后**整个工具集**以管理员身份重启（重启后回到主页）。
- 任何被拒绝的写操作都会显示等效命令，可复制到管理员命令行手动执行。

### 仓库同步：GitLab 令牌需要的权限

站点弹窗里「访问令牌」旁的「❓ 权限怎么配」会弹出同样的清单，并带着一张 GitLab 令牌页面的截图（照着勾即可）；令牌不对或权限不够时会自动弹出。权限名照 GitLab 界面的写法。创建入口：头像 → Edit profile → Access → Personal access tokens，在「Generate token」下拉里选一种。

精细权限令牌的访问范围选「我有权访问的所有群组和项目，包括未来新增的」。下表括号里是各项在 GitLab 令牌页面里的分组（GitLab 19.x 实测；注意 `User: Read` 在「全局权限」下，不在「用户权限」里）：

| 用途 | 经典令牌（Legacy token） | 精细权限令牌（Fine-grained token） | 是否必需 |
|------|--------------------------|------------------------------------|----------|
| 检索项目列表、读取项目信息（含当初的导入源） | `api`（或 `read_api`） | Project: Read（组和项目权限 → Projects） | 必需 |
| 把代码推送到 GitLab | `api`（或 `write_repository`） | Code 行的 Push（组和项目权限 → Repository） | 必需 |
| 读取 GitLab 仓库现状（比对差异） | 同上两项已包含 | Code 行的 Download（同上） | 建议 |
| 界面显示：当前用户名 | `read_api`（或 `read_user`） | User: Read（全局权限 → System Access） | 可选 |
| 界面显示：版本号 | 同上 | Metadata: Read（全局权限 → System Access） | 可选 |
| 界面显示：令牌的授权情况 | 同上 | Personal Access Token: Read（用户权限 → System Access） | 可选 |
| GitLab 原生拉取镜像（仅 Premium / Ultimate） | `api` | Pull Mirror: Read / Update | 用原生引擎时才需要 |
| 推送方式选 SSH | 不需要推送权限 | Code: Push 可以不给（走本机 SSH 密钥） | — |

- **经典令牌勾 `api` 一项就够**，上表全包。
- 缺 **Code: Download** 时照样能同步：工具自动改用「试推」（`git push --dry-run`，只握手不改动）比对差异。代价是看不到 GitLab 上多出来的分支（不能清理）、算不出分叉分支上 GitLab 独有的提交数、强制覆盖没有 `--force-with-lease` 并发保护。
- **`Code: Read` 不等于 `Code: Download`**：前者是通过接口读文件，git 的 `ls-remote` / `fetch` 认的是后者（GitLab.com 实测回 `remote: Access denied: … the following project permissions: [Code: Download].`）。
- 推送到受保护的分支（GitLab.com 默认保护默认分支）要求令牌持有人在项目里至少是维护者。
- **GitHub 一侧**：上游是公共仓库不需要凭据；私有仓库才要在站点里填 GitHub 令牌（经典令牌勾 `repo`，fine-grained 给 Contents: Read-only）。
- **网络**：git 命令不读 Windows 系统代理（Clash 等的「系统代理」开关只影响浏览器和 .NET 程序），所以工具在命令涉及 github.com 时显式带上系统代理——代理软件打开「系统代理」即可生效。站点设置里的「GitHub 代理」可改成指定地址或 `direct` 直连；只对 github.com 生效，访问 GitLab 不走它。

## 项目结构

```
SystemToolkit.sln
├─ src/
│  ├─ Toolkit.Shell/               # 工具集抽象层
│  │  ├─ IToolHost.cs              #   宿主能力：IsElevated / StatusText / Log / ElevateRestart / ShowMcpSettings / ShowAppSettings / ShowAiSettings
│  │  ├─ ToolModule.cs             #   工具模块基类：Id/Title/Glyph/Description/Group（主页页签归属）/CreateView
│  │  ├─ ToolGroup.cs              #   主页页签分组枚举（System 系统管理 / Dev 开发工具 / Ai AI 工具 / Mcp MCP 服务；顺序即页签顺序）
│  │  ├─ ToolLog.cs                #   统一日志条目与级别
│  │  ├─ Ai/                       #   OpenAI 兼容对话 API、DPAPI 档案库、AiChat.AskAsync 与内存调用摘要
│  │  ├─ Storage/                 #   统一本地存储（%LOCALAPPDATA%\SystemToolkit\toolkit.db）
│  │  │  ├─ SqliteStore.cs        #     SQLite 连接与执行（WAL、全局锁串行，库损坏时留底重建）
│  │  │  ├─ SettingsStore.cs      #     非隐私的界面偏好：settings 表（键 → JSON）
│  │  │  └─ AtomicFile.cs         #     整文件替换写（本机的配置文件都走它）
│  │  └─ Mcp/                      #   MCP 基础设施（工具暴露 MCP 服务用）
│  │     ├─ IMcpServiceDefinition.cs    # 服务定义接口（Id/端口/启停/状态变化事件）
│  │     ├─ McpServiceRegistry.cs       # 静态注册表（工具注册，设置弹窗统一管理）
│  │     ├─ McpHttpServer.cs            # MCP HTTP 服务器通用基类（HttpListener+JSON-RPC 骨架，
│  │     │                              #   子类只提供工具清单与执行；新 MCP 服务继承即用）
│  │     └─ McpAccessStore.cs           # 接入授权（客户端令牌启停/吊销/调用统计）+ 端口记忆，
│  │                                    # JSON 持久化 %LOCALAPPDATA%\SystemToolkit\mcp-access.json
│  ├─ Toolkit.App/                 # 宿主应用（分页签的卡片式主页 + 工具切换 + 全局提权 + 托盘）
│  │  ├─ App.axaml(.cs)            #   主题与全局样式（卡片/色板/设置按钮样式）；工具注册清单
│  │  ├─ MainWindow.axaml(.cs)     #   自绘标题栏：返回主页、MCP 状态条（状态按钮点击弹出气泡：能力开关 + 标题行的「MCP设置⚙」打开 MCP 设置窗口）、
│  │  │                            #   「设置⚙」打开独立程序设置窗口（常规 / AI API）；窗口控制；底部全局状态栏；窗口位置大小记忆；
│  │  │                            #   最小化到托盘（托盘图标 + 右键菜单「显示主窗口 / 退出」）；关闭请求的分流在 OnClosing
│  │  ├─ Assets/stack-icon.ico     #   应用图标：窗口 / 任务栏 / 托盘，exe 文件图标也用它（源文件在仓库 icons/，改图标后两处同步）
│  │  ├─ Program.cs              #   入口：解析启动参数（--minimized）、单实例检查（已在运行就请它把窗口拿到前台，自己退出）
│  │  ├─ ViewModels/MainViewModel.cs   # IToolHost 实现、卡片导航、提权重启、日志归集（启动时从库里读回）、主题记忆；
│  │  │                            #   按模块的 Group 把卡片分进各页签（HomeTabs）；标题栏 MCP 状态条 VM（McpStatus）；关闭按钮的行为（CloseToTray）
│  │  │                            #   ToolCardViewModel：卡片状态 + ⚙ 背景设置命令
│  │  ├─ ViewModels/HomeTabViewModel.cs # 主页页签 VM：一组卡片
│  │  ├─ ViewModels/McpStatusBarViewModel.cs  # 标题栏 MCP 状态条 VM（状态文字 / 地址 / 各能力开关 / 网关启停）
│  │  ├─ ViewModels/LogsViewModel.cs   # 操作日志页 VM：DataGridCollectionView 筛选 + 统计
│  │  ├─ ViewModels/McpSettingsViewModel.cs  # 「MCP 服务」设置弹窗 VM（服务启停/端口 + 接入授权）
│  │  ├─ Services/CardAppearanceStore.cs  # 卡片外观模型 + JSON 持久化 + 图片复制
│  │  ├─ Services/LogHistoryStore.cs      # 统一日志落库（logs 表，30 天）与启动读回
│  │  ├─ Services/SingleInstance.cs       # 单实例：命名互斥体 + 激活事件（兼容「先起新进程、旧进程再退出」的提权重启）
│  │  ├─ Services/AutoStart.cs            # 开机自动启动：HKCU Run 启动项的读写 + 启动参数（--minimized）
│  │  ├─ Tools/LogsToolModule.cs   #   操作日志工具模块（复用宿主日志集合）
│  │  └─ Views/                    #   HomeView（页签 + 卡片墙）、LogsView（日志页）、
│  │                               #   LogListView（状态栏 Flyout 复用）、CardColorWindow（取色器）、
│  │                               #   McpSettingsWindow（MCP 服务设置弹窗：服务/接入授权两 Tab）
│  └─ Tools/NetRouteList/
│     ├─ NetRouteList.Core/        # 路由核心库（无 UI 依赖）
│     │  ├─ Native/IpHelperNative.cs   # P/Invoke：GetIpForwardTable2 / Create/DeleteIpForwardEntry2
│     │  ├─ Models/                #   路由/网卡/备份/诊断模型
│     │  ├─ Services/              #   RouteService、AdapterService、BackupService、
│     │  │                         #   DiagnosticsService、ElevationHelper、RouteCommandText
│     │  └─ Docs/HelpDocs.cs       #   帮助文档与字段说明
│     └─ NetRouteList.Ui/          # 路由管理工具 UI（Avalonia MVVM，CommunityToolkit.Mvvm）
│        ├─ NetRouteListToolModule.cs  # ToolModule 实现：组装服务与视图
│        ├─ Views/NetRouteListView.axaml(.cs)  # 工具根视图（原主窗口改 UserControl）
│        ├─ ViewModels/            #   工具根 VM + 5 个页面 VM + 对话框 VM
│        └─ Views/                 #   页面视图 + 对话框
│  └─ Tools/PermDoctor/            # 权限医生（文件夹 ACL 诊断/修复）
│     ├─ PermDoctor.Core/          # ACL 核心库（无 UI 依赖；.NET 6+ 内置 ACL API）
│     │  ├─ Models/DiagnosisModels.cs   # ACL 条目/写入实测/诊断报告模型
│     │  └─ Services/              #   AclService（读取+有效权限+写入实测）、
│     │                             #   DiagnoseService（问题清单+等效命令）、FixService（一键修复）
│     └─ PermDoctor.Ui/            # 诊断页 UI（路径输入/报告卡/ACL 表/修复按钮）
│  └─ Tools/MenuClean/             # 清理右键菜单（三 Tab：场景/来源/全量列表）
│     ├─ MenuClean.Core/           # 菜单扫描核心（无 UI 依赖）
│     │  ├─ Models/MenuModels.cs   #   条目模型（场景/类型/状态/残留/来源）
│     │  └─ Services/              #   ContextMenuScanner（通用根+SystemFileAssociations+
│     │                             #   .ext→ProgID 间接路径，命令目标提取+残留检测）、
│     │                             #   MenuCleaner（LegacyDisable/Blocked/备份删除）、
│     │                             #   MenuBackupService（reg export/import）、
│     │                             #   EntryDetailService（详情实时读取）
│     └─ MenuClean.Ui/             # 三视图 UI + 共享详情面板 + 等待遮罩
│  └─ Tools/ShellExt/              # COM 扩展管理
│     ├─ ShellExt.Core/            # Shell 扩展扫描核心
│     │  ├─ Models/ShellExtModels.cs    # 扩展模型（CLSID 聚合/类型/疑似文字）
│     │  └─ Services/              #   ShellExtScanner（Approved/图标叠加/预览/文件类型聚合）、
│     │                             #   SuspectedTextScanner（DLL 字符串资源启发式分析，纯数据映射）、
│     │                             #   ShellExtCleaner（Blocked 黑名单禁用）
│     └─ ShellExt.Ui/              # 列表 UI + 行详情二级展示 + 等待遮罩
│  └─ Tools/PlcScanner/            # PLC IP 扫描（ARP 网段扫描，WinForms 版迁移）
│     ├─ PlcScanner.Core/          # 扫描核心（无 UI 依赖）
│     │  └─ Services/              #   ScanCore（SendARP/网段解析/端口探测/邻居缓存清理，原样迁移）、
│     │                             #   ScanOrchestrator（网卡枚举/扫描编排/结果回调）
│     └─ PlcScanner.Ui/            # 扫描页 UI（网卡/网段/进度/结果表）
│  └─ Tools/StartupMgr/            # 开机启动项管理（三 Tab：启动项/服务/计划任务）
│     ├─ StartupMgr.Core/          # 启动项核心
│     │  ├─ Models/                    #   启动项/服务/计划任务模型
│     │  └─ Services/                  # StartupScanner（10 类位置 + StartupApproved 禁用状态）、
│     │                                 #   StartupCleaner（禁用/删除备份还原）、
│     │                                 #   ServiceScanner（服务枚举 + Start 类型修改）、
│     │                                 #   TaskScanner（计划任务，基于 dahall/TaskScheduler COM）
│     └─ StartupMgr.Ui/            # 三 Tab 列表 UI + 等待遮罩
│  └─ Tools/NetTraffic/            # 流量监控（内核 ETW 按进程归因）
│     ├─ NetTraffic.Core/          # 流量核心
│     │  ├─ Models/TrafficModels.cs     #   进程流量行模型（INPC 实时刷新）
│     │  └─ Services/                  # EtwTrafficMonitor（ETW TCP/UDP 事件按 PID 聚合）、
│     │                                 #   ConnectionCounter（TCP 连接数）、
│     │                                 #   ProcessDetailService（进程详情/WMI 命令行/连接表）
│     └─ NetTraffic.Ui/            # 实时列表 + 统计卡 + 右键菜单 + 详情对话框
│  └─ Tools/SerialMcpTool/         # 串口 MCP（AI 客户端经 MCP 协议收发串口 + 卡片实时监控）
│     ├─ SerialMcpTool.Core/       # 串口核心（无 UI 依赖）
│     │  ├─ SerialTraffic.cs           #   收发方向/条目模型 + 文本转义/HEX 解析工具
│     │  ├─ SerialPortService.cs       #   串口封装：枚举(WMI 描述)/开关/收发/等待应答；
│     │  │                             #   读取走「事件 + 主动轮询」双路径（不依赖 DataReceived 触发）
│     │  ├─ McpServer.cs               #   streamable HTTP MCP 服务器（HttpListener + JSON-RPC 2.0 手实现，
│     │  │                             #   仅本机回环 + Origin 校验 + 令牌校验；6 个串口工具）
│     │  ├─ SerialMcpRuntime.cs        #   进程级单例（跨视图存活）+ IMcpServiceDefinition 实现；收发记录落库读回
│     │  └─ SerialRecordStore.cs       #   收发记录持久化（toolkit.db 的 serial_records 表，攒批后台写）
│     └─ SerialMcpTool.Ui/         # 串口设置 + 收发监控列表 + 手动发送（串口参数记忆；MCP 状态条在标题栏）
│  ├─ Tools/FileTransferTool/      # 文件传输 MCP（FTP/SFTP/SCP 三协议分页 + 传输记录）
│     ├─ FileTransferTool.Core/    # 传输核心（无 UI 依赖）
│     │  ├─ TransferModels.cs          #   协议/方向/站点/记录模型 + 站点持久化 transfer-sites.json
│     │  ├─ TransferServices.cs        #   三协议实现：FTP（FluentFTP）/ SFTP、SCP（SSH.NET，密码或私钥）
│     │  ├─ TransferMcpRuntime.cs      #   进程级单例 + IMcpServiceDefinition 实现；传输记录落库读回
│     │  └─ TransferRecordStore.cs     #   传输记录持久化（toolkit.db 的 transfer_records 表）
│     └─ FileTransferTool.Ui/      # FTP/SFTP/SCP 三 Tab（站点表+手动传输）+ 传输记录页 + 站点编辑弹窗
│  ├─ Tools/GitMirror/             # 仓库同步（刷新 GitLab 从 GitHub 导入的项目）
│     ├─ GitMirror.Core/           # 同步核心（无 UI 依赖）
│     │  ├─ GitMirrorModels.cs     #   站点/项目/同步选项/差异计划/结果模型 + 文件变化统计 + 更新日志模型
│     │  ├─ GitMirrorSiteStore.cs  #   站点持久化 gitmirror-sites.json + 本机缓存/导出目录清理 + 上游/引擎判定
│     │  ├─ UrlTools.cs            #   地址工具：凭据脱敏、令牌注入、主机识别
│     │  ├─ GitLabApiClient.cs     #   GitLab REST API 最小客户端（翻页/错误翻译/拉取镜像接口）
│     │  ├─ GitCommandLine.cs      #   本机 git 封装（非交互调用、进度解析、输出脱敏、失败提示）
│     │  ├─ RelaySyncService.cs    #   本机中转引擎：差异计划（含文件变化分析与清库判定）→ 推送 → 修剪；更新日志
│     │  ├─ TreeExport.cs          #   把缓存里某个提交的文件导出成能直接打开的文件夹（git archive → zip → 解压）
│     │  ├─ UpstreamSnapshots.cs   #   刚读过的上游状态（内存）：只读的预览 / 更新日志 2 分钟内沿用，不重复连 GitHub
│     │  ├─ NativeMirrorService.cs #   GitLab 原生拉取镜像引擎（配置 → 触发 → 轮询）
│     │  ├─ GitMirrorRecordStore.cs #  同步记录持久化（toolkit.db 的 gitmirror_records 表）
│     │  └─ GitMirrorRuntime.cs    #   进程级单例：串行同步队列、进度与记录（重启后从库里读回）
│     └─ GitMirror.Ui/             # 项目同步页 + 同步记录页 + 站点编辑弹窗 + 更新日志窗口
│        ├─ Views/ColumnWidthMemory.cs #  记住拖动后的表格列宽（gitmirror-ui.json）
│        └─ Assets/                #   界面里嵌的图片（令牌权限气泡里的 GitLab 页面截图）
│  ├─ Tools/EjectHelper/           # 安全弹出（可弹出设备列表 + 安全弹出 + 查占用 + 清理）
│     ├─ EjectHelper.Core/         # 核心库（无 UI 依赖）
│     │  ├─ Native.cs              #   setupapi / cfgmgr32 / kernel32 / ntdll / advapi32 声明（常量按 SDK 头文件核对）
│     │  ├─ DeviceScanner.cs       #   SetupAPI 枚举磁盘接口 + IOCTL 查属性 + 沿设备树找弹出目标 + 盘符归磁盘
│     │  ├─ DeviceEjector.cs       #   CM_Request_Device_Eject + veto 翻译 + 成功判定（节点消失或 HELD_FOR_EJECT）
│     │  ├─ VolumeHandleScanner.cs #   系统句柄表扫描：谁打开着卷上的文件 / 目录（工作线程 + 看门狗）
│     │  ├─ OccupantActions.cs     #   优雅关闭 / 结束进程 / 强制关闭句柄（先核对再关）/ 重启资源管理器
│     │  ├─ DeviceNotifier.cs      #   CM_Register_Notification 热插拔通知
│     │  ├─ ServiceMap.cs          #   PID → 服务显示名
│     │  ├─ Privilege.cs           #   是否提权 / SeDebugPrivilege
│     │  └─ Models.cs              #   StorageDevice / DiskInfo / VolumeInfo
│     └─ EjectHelper.Ui/           # 左设备列表 / 右占用进程 + 句柄（两段式确认）
│  └─ Tools/PiAgentConfig/        # Pi 子代理配置：一行一个角色的模型 / 思考深度覆盖 + AI 分析角色用途与建议深度
│     ├─ PiAgentConfig.Core/      # 定义文件解析（frontmatter 摘要，含 runner 嵌套键）、settings.json 读写、pi --list-models、AI 分析（调 Shell.Ai）
│     └─ PiAgentConfig.Ui/        # DataGrid 一行一个角色（外部 CLI 置灰）/ AI 建议列 / 全局与项目两个范围
└─ tools/RouteDump/                # 命令行快照/自测工具（只依赖 Core）
```

## 如何新增一个工具

> 完整流程与纪律见 **[AGENTS.md](AGENTS.md)**，以下为速览。

1. 在 `src/Tools/` 下新建 `XxxTool.Core` + `XxxTool.Ui` 类库（参考任一现有工具的 csproj），Ui 引用 `Toolkit.Shell` 与自己的 Core；
2. 实现一个 `ToolModule` 子类：`Id / Title / Glyph / Description / CreateView()`（视图的 DataContext 由模块自行配对），需要提权或报状态走 `Host`；归哪个主页页签改 `Group`（`ToolGroup.Mcp` / `ToolGroup.Dev`，不写默认进「系统管理」）；
3. 在 `Toolkit.App/App.axaml.cs` 的 `InitializeTools(...)` 清单里注册；
4. 主页对应页签自动出现新卡片（要开新页签：给 `ToolGroup` 加一个值，再到 `MainViewModel.TabTitles` 补图标与标题；没有卡片的分组不显示页签）。全局样式（`mono` / `card` / `sectionTitle` 等）在 `Toolkit.App/App.axaml`，工具视图直接复用；
5. **接入统一日志**：工具内任何 `AddLog`/日志方法里调 `Host.Log(本工具名, message)` 即可归集到「操作日志」卡片与状态栏日志 Flyout（消息以 `✔`/`✘` 开头会自动着绿/红）。参考 `NetRouteListViewModel.AddLog`。

## 架构与迁移说明

- **宿主与工具解耦**：`Toolkit.App → NetRouteList.Ui → {NetRouteList.Core, Toolkit.Shell}`，工具不引用宿主，只依赖 Shell 抽象，避免循环引用。
- **UIA/自动化调试支持**：关键控件均设置了 `AutomationProperties.AutomationId/Name`，可用 UIA 工具（如 laoqinskills 的 uia）按 id 精确定位与 Invoke，无需依赖坐标：

  | 控件 | AutomationId | 名称 |
  |------|--------------|------|
  | 工具卡片 | `card-{工具Id}`（card-netroutelist / card-logs / card-placeholder） | 工具名（如“路由管理”） |
  | 主页页签 | `tabs-home`（页签控件）；页签项 `tab-home-system` / `tab-home-dev` / `tab-home-mcp`（切换用 select 模式） | 主页页签 / 系统管理、开发工具、MCP 服务 |
  | MCP 状态条气泡（标题栏状态按钮弹出） | 标题行右侧的 MCP 设置入口 `btn-mcpsettings`（设置窗口在界面上唯一的入口）/ `tb-mcpbar-state`（运行 / 已停止）/ 能力开关 `chk-mcp-{能力id}`（chk-mcp-serial / chk-mcp-transfer / chk-mcp-telnet）/ `tb-mcpbar-url`（网关地址）/ `btn-mcpbar-start` / `btn-mcpbar-stop` | MCP服务设置 / MCP服务状态 / 能力名 / MCP服务地址 / 启动MCP服务 / 停止MCP服务。气泡是独立弹层，uia 要加 `--any-window` |
  | 卡片 ⚙ 设置按钮 | `cardsettings-{工具Id}` | 设置卡片背景 |
  | 色板色块 | `swatch-{色值}`（如 swatch-4FC3F7） | 色块·浅蓝 等 |
  | Flyout 功能按钮 | `btn-custom-color` / `btn-pick-image` / `btn-reset-appearance` | 按钮文本 |
  | 取色对话框 | `btn-color-ok` / `btn-color-cancel` | 确定/取消 |
  | 状态栏 | `btn-elevate` / `btn-logs-flyout` | 按钮文本 |
  | 日志页 | `combo-level` / `combo-source` / `btn-logs-ai-explain` / `tb-logs-ai-explanation` / `btn-clear-logs` / `list-logs` | 级别筛选 / 来源筛选 / AI解释选中日志 / AI日志解释结果 / 清空 / 日志列表 |
  | 日志列表项 | `log-{HHmmss}` | 日志消息文本 |
  | 权限医生 | `input-path` / `btn-browse` / `btn-diagnose` / `grid-acl` / `btn-fix-grant` / `btn-fix-reset` / `btn-fix-owner` / `tb-commands` / `btn-copy-commands` / `tb-status` | 对应中文功能名 |
  | 清理右键菜单 | `tab-scene` / `tab-source` / `tab-list` / `btn-scan` / `tb-search` / `list-scenes` / `switch-entry` / `grid-entries` / `expander-source` / `btn-clean-residual` / `btn-backups` / `btn-restart-explorer` / `panel-detail` / `btn-close-detail` / `tb-detail-commands` / `panel-busy` / `tb-status` | 对应中文功能名 |
  | COM 扩展管理 | `combo-kind` / `tb-search` / `btn-scan` / `grid-exts` / `switch-ext` / `row-details`（行详情）/ `btn-restart-explorer` / `panel-busy` / `tb-status` | 对应中文功能名 |
  | 开机启动项 | `tab-startup` / `tab-services` / `btn-scan` / `tb-search` / `grid-startups` / `switch-item` / `btn-delete` / `input-new-name` / `btn-add` / `combo-service-filter` / `grid-services` / `btn-svc-auto` / `btn-svc-manual` / `btn-svc-disable` / `panel-busy` / `tb-status` | 对应中文功能名 |
  | PLC IP 扫描 | `combo-nic` / `btn-refresh-nic` / `chk-virtual` / `input-ranges` / `btn-fill-ranges` / `chk-hidelocal` / `chk-ports` / `input-ports` / `btn-start` / `btn-stop` / `btn-clear` / `btn-probe`（行内探测）/ `grid-devices` / `tb-status` / `tb-eta` / `tb-found` / `tb-progress` | 对应中文功能名 |
  | 流量监控 | `btn-toggle` / `btn-reset` / `btn-elevate` / `tabs-traffic` / `tab-realtime` / `grid-traffic` / `tb-status` / 历史页 `tab-history` / `combo-history-range` / `btn-loadhistory` / `btn-copyhistory` / `grid-history`（双击行开曲线）/ `tb-historystats` / 曲线弹窗 `chart-traffic` / `tb-chart-stats` / 右键菜单 `menu-chart` / 代理页 `tab-proxy` / `input-proxy-uri` / `input-proxy-secret` / `btn-proxy-load` / `chk-proxy-auto` / `tb-proxy-stats` / `grid-proxy-proc` / `grid-proxy-conns` `menu-detail` / `menu-openlocation` / `menu-websearch` / `menu-copyname` / `menu-kill` / 详情窗 `grid-detail-conns` | 对应中文功能名 |
  | 自绘标题栏 | MCP 状态按钮 `btn-mcpstatus`（点击弹出气泡：各能力开关、启停服务、MCP 设置入口 `btn-mcpsettings`）/ 程序设置 `btn-appsettings`（打开独立弹窗）/ 窗口控制 `btn-win-min` / `btn-win-max` / `btn-win-close` | MCP 服务状态 / 程序设置 / 最小化到托盘 / 最大化或还原 / 最小化到托盘 或 退出程序（随设置变） |
  | 程序设置弹窗 | `tabs-appsettings` / `tab-app-general` / `tab-app-aiapi` / 常规 `combo-theme` / `chk-closetotray` / `chk-autostart` / `chk-startintray` / `chk-mcpautostart` / `btn-exitapp` / AI API `list-aiapi-profiles` / `btn-aiapi-new` / `input-aiapi-name` / `input-aiapi-url` / `input-aiapi-key` / `btn-aiapi-revealkey` / `combo-aiapi-model` / `input-aiapi-timeout` / `btn-aiapi-fetchmodels` / `btn-aiapi-testchat` / `input-aiapi-testprompt` / `btn-aiapi-default` / `btn-aiapi-calllog` / `btn-aiapi-save` | 对应中文功能名 |
  | AI API 调用日志 | `list-aiapi-log` / `btn-aiapi-logclear` / `btn-aiapi-logclose` | AI API 调用日志 / 清空 / 关闭 |
  | 串口 MCP | `combo-serport` / `btn-refreshports` / `combo-baud` / `combo-databits` / `combo-parity` / `combo-stopbits` / `btn-openport` / `btn-closeport` / `tb-portstatus` / `chk-hexmode` / `chk-autoscroll` / `btn-clearlog` / `btn-copyall` / 筛选标签 `chk-filter-all` / `chk-filter-fromport` / `chk-filter-ai` / `chk-filter-aicall` / `chk-filter-manual` / `chk-filter-info` / `chk-filter-error` / `list-serialtraffic`（多选）/ 右键菜单 `menu-copy-selected` / `menu-copy-all` / `input-manualdata` / `btn-manualsend` / `btn-send` / `chk-manualhex` / `chk-appendnl` / `input-linehistory` / `tb-stats` | 对应中文功能名（监控行 Name=显示内容） |
  | 文件传输 | `tabs-transfer` / `tab-sites` / `tab-browse` / `tab-records` / 站点表 `grid-sites` / `btn-addsite` / `btn-editsite` / `btn-delsite` / `btn-refreshsites` / 浏览页 `tab-browse` / `combo-browse-site` / `input-browse-path` / `btn-browse-go` / `btn-browse-up` / `btn-browse-refresh` / `grid-browse` / `input-browse-local` / `btn-browse-download` / `btn-browse-open` / `btn-browse-use` / 手动传输 `combo-site` / `combo-dir` / `input-local` / `input-remote` / `btn-transfer`/ 记录页 `list-records` / `btn-clearrec` / `btn-copyrec` / `tb-stats` / 站点弹窗 `input-site-name` / `btn-site-test`（就地测试连接） / `combo-site-proto` / `input-site-host` / `input-site-port` / `input-site-user` / `input-site-pass` / `input-site-key` / `btn-site-browsekey`（文件选择私钥）/ `chk-site-passive`（端口默认值跟随协议：FTP 21 / SFTP·SCP 22，切换自动更新） / `btn-site-ok` / `btn-site-cancel` | 对应中文功能名 |
  | Telnet MCP | `input-host` / `input-port` / `combo-encoding` / `input-username` / `input-password` / `btn-connect` / `btn-disconnect` / `tb-connstatus` / `chk-hexmode` / `chk-autoscroll` / `btn-clearlog` / `btn-copyall` / 筛选 `chk-filter-all` / `chk-filter-fromhost` / `chk-filter-ai` / `chk-filter-aicall` / `chk-filter-manual` / `chk-filter-info` / `chk-filter-error` / `list-telnettraffic`（多选）/ 右键 `menu-copy-selected` / `menu-copy-all` / `input-manualdata` / `btn-send` / `chk-appendnl` / `tb-stats` | 对应中文功能名 |
  | 仓库同步 | `tabs-main` / `tab-projects` / `tab-records` / 站点条 `combo-site` / `btn-editsite` / `btn-addsite` / `btn-delsite` / `tb-siteinfo` / `btn-reprobe-git`（检测本机 git）/ 工具条 `tb-search` / `combo-filter` / `btn-reload`（检索项目）/ `btn-syncall`（刷新全部）/ `btn-stopsync` / `btn-resetcolumns`（恢复默认列宽）/ `tb-status` / 项目表 `grid-projects`，行内 `btn-selrow`（选中该行）/ `btn-syncrow`（刷新该项目）/ `btn-openproject`（在浏览器里打开 GitLab 项目页）/ `btn-openupstream`（表格里的上游地址链接，在浏览器里打开上游仓库页面）/ 选中项目区 `input-upstream` / `tb-upstreamsource` / `btn-saveupstream` / `btn-copyupstream` / `btn-clearupstream` / `chk-force` / `chk-prune` / `btn-preview` / `btn-changelog`（更新日志）/ `btn-confirm`（确认强制覆盖、删除或推送疑似清库的分支）/ `btn-sync`（开始同步）/ `tb-result` / 更新日志窗口 `list-cl-branches`（有变化的分支）/ `input-cl-filter`（筛选文件路径）/ `tabs-cl` / `tab-cl-commits` / `tab-cl-files` / `tab-cl-upstream` / `list-cl-commits` / `list-cl-files` / `list-cl-upstream` / `btn-cl-upstream` / `btn-cl-gitlab` / `btn-cl-compare`（GitHub 网页对比）/ `btn-cl-export`（导出上游文件并打开）/ `tb-cl-export` / `btn-cl-copy` / `btn-cl-close` / 记录页 `list-records` / `btn-clearrec` / `btn-copyrec` / `btn-clearcache` / `btn-opencache` / `tb-stats` / 检索遮罩 `panel-busy` / 站点弹窗 `input-site-name` / `input-site-url` / `input-site-token` / `input-site-githubtoken` / `combo-site-engine` / `tb-enginehint` / `combo-site-transport`（推送方式）/ `tb-transporthint` / `input-site-ghproxy`（GitHub 代理）/ `input-site-template` / 权限说明气泡 `btn-tokenperms`（「访问令牌」旁的入口按钮；令牌失败时自动弹出）/ 气泡内 `img-tokenperms`（GitLab 令牌页面截图）/ `tb-perm-howto` / `tb-perm-legacy` / `tb-perm-finegrained` / `tb-perm-notes` / `tb-perm-github` / `chk-site-force` / `chk-site-prune` / `chk-site-tls` / `chk-site-lfs`（同步 LFS 对象）/ `btn-site-test`（就地测试连接）/ `tb-site-testresult` / `btn-site-ok` / `btn-site-cancel` | 对应中文功能名（行内按钮的 Name 带项目路径，如「刷新 team/alpha」） |
  | 安全弹出 | `tb-status` / `btn-refresh` / `btn-elevatehint`（工具内的「以管理员重启」，已提权时隐藏；宿主状态栏的 `btn-elevate` 是另一个控件）/ `tb-devices`（可弹出设备标题）/ `list-devices`（列表项 `item-device`，Name=设备名；项内 `tb-devicename`）/ `tb-nodevices`（空列表提示）/ `btn-eject`（安全弹出）/ `btn-open`（打开）/ `btn-scan`（查占用）/ `tb-devicedetail`（选中设备名）/ `tb-detailchain`（详细信息折叠区）/ `tb-occupants`（占用进程标题）/ `tb-occupsummary`（占用摘要）/ `list-lockers`（占用进程，列表项 `item-occupant`，Name=程序描述；项内 `tb-procname`）/ `tb-handles`（句柄列表标题）/ `list-handles`（列表项 `item-handle`，Name=路径；项内 `tb-handlepath`）/ `btn-graceful`（优雅关闭，选中资源管理器时隐藏）/ `btn-kill`（结束进程…）/ `btn-force`（强制关闭句柄…）/ `btn-restartexplorer`（重启资源管理器）/ 确认条 `panel-confirm` / `tb-pending`（待确认操作的说明）/ `btn-cancel` / `btn-confirm`（确认继续）/ `panel-busy` | 对应中文功能名 |
  | MCP 设置弹窗（入口：MCP 气泡标题行的 `btn-mcpsettings`） | `tabs-mcpsettings` / `tab-mcp-services` / `tab-mcp-access` / `input-svcport` / `btn-svcstart` / `btn-svcstop` / `btn-copysvcurl` / `btn-copyaccessurl` / `input-newaccess` / `btn-addaccess` / `list-accessitems` / `btn-copytoken` / `switch-access` / `btn-delaccess` / `tb-mcpmsg` | 对应中文功能名 |
  
  `GearIcon` 自定义控件示例了自定义 `AutomationPeer`（`GetNameCore() => "齿轮"`）。新增工具时建议同样为卡片内可交互控件设置 AutomationId。托盘图标的右键菜单是系统原生菜单，不设 AutomationId。
- **主页页签**：工具模块用 `Group` 声明归属（`ToolGroup` 枚举：System 系统管理 / Dev 开发工具 / Ai AI 工具 / Mcp MCP 服务；不声明默认 System），宿主 `MainViewModel.InitializeTools` 按分组把卡片分进各页签（`HomeTabs`，同一批 `ToolCardViewModel` 实例，所以 ⚙ 背景设置两边同时生效），只显示有卡片的分组，从工具「返回主页」仍停在离开前的页签（主页视图实例一直复用）。页签由 `TabControl` 的 `ItemsSource` 生成，页签项的 AutomationId / Name 用一条样式补：`<Style Selector="TabControl.tabsHome TabItem">` 里两个 Setter 绑到页签 VM 的 `TabId` / `Title`。**这条样式不能带 `/template/`**：页签项是 TabControl 的逻辑子级（容器），带 `/template/` 的选择器一条都匹配不上（无界面实测：不带的全命中、带的全部落空）。**也不要用 `ItemContainerTheme` + `BasedOn="{StaticResource FluentTabItem}"`**：Avalonia 12.1.4 里按名字取不到主题自带的 ControlTheme（`FluentButton` / `FluentTabItem` 应用级都取不到，颜色资源能取到），编译能过，主页一打开就抛 `Static resource 'FluentTabItem' not found`。页签控件横向**铺满窗口**（滚动条才贴着窗口右缘），宽度约束放在里面：页签头条用样式 `TabControl.tabsHome /template/ ItemsPresenter#PART_ItemsPresenter`（左右各 48、最宽 1100、拉伸居中——模板里的 Margin 是 TemplateBinding，样式值能盖掉它）；卡片墙是外层 `Grid` 占满（左右各 48）+ 内层 `ItemsControl` `MaxWidth="1100"` + `HorizontalAlignment="Stretch"`。两边约束相同，所以左缘始终对齐。**别把「居中 + MaxWidth」直接写在包卡片的那层面板上**：居中的面板会收缩成内容的实际宽度（三张卡 1014，一行只放得下两张时更窄），卡片就不再从 1100 区域的左缘开始。
- **统一日志**：`IToolHost.Log(source, message)` 是唯一上报通道 → 宿主 `MainViewModel.Logs`（`ObservableCollection<ToolLogEntry>`，上限 500，最新在前）→ 状态栏“日志”Flyout 与「操作日志」工具页两个视图共用；级别由消息前缀（✔/✘）解析。工具内部各自的日志（如路由管理的操作日志 Flyout）不受影响。日志页筛选用 `DataGridCollectionView`（Avalonia.Controls.DataGrid 包）。
- **操作日志是内置工具**：`LogsToolModule` 位于 Toolkit.App 内（日志数据本来就在宿主），`LogsViewModel` 直接包装 `MainViewModel.Logs`，不走 IToolHost 抽象。
- **卡片背景自定义**：每张卡片（含占位卡）的 ⚙ Flyout 命令 → `MainViewModel.SetCardAppearance(key, …)` → 更新内存字典 + `CardAppearanceStore` 持久化 + 即时刷新卡片（按工具 Id 找卡片，和它在哪个页签无关）。**背景直接绑定按钮本体**（`Background="{Binding CardBackground}"`，默认绿色非空 → 点击命中可靠），图片用 `ImageBrush(Stretch=UniformToFill)` + 半透明黑遮罩 + 白色文字（`Classes.customBg` 样式切换）。占位卡用 `Classes.disabled`（视觉禁用但保持可交互，⚙ 仍可点），不用 `IsEnabled`。
- **卡片背景持久化位置**：`%LOCALAPPDATA%\SystemToolkit\card-appearance.json`；所选图片复制到 `SystemToolkit\cardbg\`（避免原图移动后失效）。
- **主题**：程序设置窗口常规页的下拉框，绑 `MainViewModel.ThemeIndex`（0 跟随系统 / 1 浅色 / 2 深色）。启动时恢复保存的值走 `SetTheme`（只改界面，不写设置表），只有用户在下拉框里选了才经属性的 setter 写回；`Application.RequestedThemeVariant` 一变，全部 `DynamicResource` 即时刷新；注意 Avalonia 12 的 `BoxShadowTransition` 已移除（悬停动效只用 `TransformOperationsTransition`），Transform 字符串须写 `translate(0px,-3px)`（带括号与单位）。
- **菜单/扩展工具的禁用机制**：shell 命令项禁用 = HKCU 同路径写 `LegacyDisable`（HKCU 对 HKCR 的合并优先级高于 HKLM，普通权限可写、完全可逆）；shellex/COM 扩展禁用 = `HKCU\...\Shell Extensions\Blocked` 黑名单加 CLSID。扩展类禁用需资源管理器新进程生效 → 工具内提供一键重启。COM 扩展的菜单文字由 DLL 运行时生成（注册表搜不到），用 `LoadLibraryEx(LOAD_LIBRARY_AS_DATAFILE)` 纯数据映射 DLL 遍历字符串资源做启发式“疑似菜单文字”分析（不执行任何 DLL 代码）。
- **提权是进程级操作**：由宿主 `MainViewModel.ElevateRestart()` 统一处理（`ElevationHelper.RestartElevated` 用 `Environment.ProcessPath` 重启当前 exe），工具内按钮仅转发到 `IToolHost.ElevateRestart()`。
- **托盘与关闭按钮**（`MainWindow.axaml.cs`）：托盘图标在主窗口构造时创建（`TrayIcon` + `NativeMenu`「显示主窗口 / 退出」，图标就是窗口的 `Icon`），主窗口关闭时 `Dispose`——否则进程退出后图标会留在托盘里，要等鼠标划过才消失。最小化按钮走 `HideToTray()`：趁窗口还可见先 `SaveBounds()` 记一次位置，置 `_hiddenToTray` 再 `Hide()`（藏起来之后 `SaveBounds` 直接返回：隐藏的窗口查到的位置不可信）；托盘单击 / 菜单「显示主窗口」走 `ShowFromTray()`：`Show()` → 最小化着的先还原 → `Activate()`；所有关闭请求在 `OnClosing` 分流：设置是「关闭按钮 = 最小化到托盘」（默认，设置表键 `closeToTray`）时，点 ✕ / Alt+F4 / 系统菜单「关闭」都只是藏到托盘；明确的退出（托盘菜单、程序设置菜单 → `ExitApp()`：置 `_exiting` 再走应用的 `Shutdown()`，还开着的对话框一起关）和系统关机（`CloseReason == OSShutdown`）不拦——拦了系统关机，Windows 会报「此应用阻止关机」。从托盘恢复时 `OnOpened` 会再跑一遍，保存位置的核对（`FitToScreens`）只做第一次。
- **单实例与启动参数**（`Program.cs`、`Services/SingleInstance.cs`、`Services/AutoStart.cs`）：启动时先 `SingleInstance.TryBecomePrimary()`——命名互斥体已被人持有就等最多 4 秒（提权重启是「先起新进程、旧进程再退出」，这会儿旧实例正在放手），等到就接管、等不到就用命名事件通知它把窗口拿到前台（`MainWindow.BringToFront()`：藏在托盘里先显示，最小化着的先还原，再 `Activate()`），然后自己退出；通知前先 `AllowSetForegroundWindow(旧实例)`——Windows 不许后台进程抢前台，新启动的进程有这份权利，不让出去的话旧实例只会闪一下任务栏。`--minimized` 参数 = 窗口一打开就藏进托盘（构造里先不画出来，`OnOpened` 里趁还透明就 `HideToTray()`；参数只消费一次，从托盘恢复时不会再藏回去）。
- **程序设置的四项**（都在 `MainViewModel`，字段初始化时读保存的值，之后只有用户拨开关才写回）：`closeToTray`、`mcpAutoStart`（默认开：`InitializeTools` 末尾把网关拉起来，端口被占之类失败进统一日志；无界面测试台用 `MainViewModel.LaunchAutomationEnabled = false` 关掉）、`startInTray`、`autoStart`。**开机自动启动以注册表为准**：开关的初始值读的是 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\SystemToolkit` 在不在，写失败就记日志并把开关退回系统里的真实状态；命令是带引号的 exe 路径，开了「启动后直接藏到托盘」再追加 `--minimized`。
- **应用图标**：源文件在仓库 `icons/`（`stack-icon.ico` 含 16～256 共 7 个尺寸，`png-sizes/` 是各尺寸的 PNG），构建用的是 `Toolkit.App/Assets/stack-icon.ico` 这一份副本，改图标后两处同步。csproj 里 `ApplicationIcon` 管 exe 文件图标，`AvaloniaResource Include="Assets\**"` 把它嵌进程序集，`MainWindow` 用 `Icon="/Assets/stack-icon.ico"`（任务栏 / 窗口 / 托盘共用）。
- **MCP 服务架构（聚合网关）**：**一条接入 URL（默认 `http://127.0.0.1:8642/mcp?token=…`）暴露全部启用的工具**——由 Shell 层的 `McpGatewayRuntime` 聚合网关统一对外（单端口，HTTP 为手实现 streamable HTTP：`HttpListener` + JSON-RPC 2.0，仅监听本机回环 + 浏览器 Origin 校验，通知 202、GET/DELETE 405）。任何工具想暴露 MCP 能力：实现 `IMcpServiceDefinition`（**能力**：工具清单 `BuildTools`/执行 `ExecuteTool`/启用开关 `SetEnabled`）并注册到 `McpServiceRegistry`（静态构造注册即可）——工具自动进网关，**AI 客户端配置永远不用改**；顶栏「🔌 MCP 服务」弹窗 = 网关启停/端口 + 各能力开关（关掉即从 tools/list 移除，调用返回明确提示）+ 接入授权。**标题栏的 MCP 状态条**（`MainViewModel.McpStatus`）是日常入口：平时只显示「🔌 MCP ● 运行中 / ○ 已停止 ▾」，**点一下**弹出四个能力的开关与网关启动 / 停止；紧挨着的「⚙」就是原来的 MCP 设置按钮（打开设置窗口）。气泡只做点击显示、不做悬停显示（原因见下一条）。**各工具页和主页页签里都不再放状态行**（原来串口 / Telnet / 文件传输页各有一条，已去掉）。气泡里的开关列宽度固定（Auto）：弹性列要是它，窗口一窄开关就溢出，溢出部分被布局裁掉（实测 1280 宽时第三个开关消失、最小宽度时只剩一个）。接入授权全局统一：`McpAccessStore` 按"接入项=一个 AI 客户端"生成 32 位随机令牌，停用/删除后立即失效（每次 HTTP 请求校验），同一令牌可访问网关上全部启用的能力。各能力运行时（如 `SerialMcpRuntime`/`TransferMcpRuntime`/`AdbMcpRuntime`）为进程级单例，切换工具视图不中断。
- **气泡为什么不做悬停显示**：做过一版「指针停在状态按钮上就弹出」，结果是气泡不停地跳出又关闭——气泡弹出的一瞬间按钮会收到一次「指针离开又进入」，于是定时器把它收起、随后又弹出，来回循环。现在 MCP 气泡只用 `Button.Flyout` 的点击显示。
- **串口读取注意**：`SerialPort.DataReceived` 事件在某些驱动（如 com0com 虚拟串口）下存在触发丢失——串口服务的等待/读取路径均为「事件 + 主动轮询驱动缓冲」双路径（`ReadDriverIntoPending`：只读 `BytesToRead` 可用字节，不请求大缓冲凑满），实测应答在等待窗口内即时收到。串口打开时 `DtrEnable/RtsEnable` 拉有效（与 Xshell/串口助手默认一致）——嵌入式调试串口（SylixOS 实测）使能/复位脚接在 DTR/RTS 上时，信号无效设备完全不收发。手动发送支持「附加回车」开关（默认开，shell/固件通常收到换行才执行）与「复制全部记录」（整段会话留档/分析）。
- **仓库同步（GitLab ← GitHub）**：GitLab 的「仓库 URL 导入」是一次性的，之后不会再去上游拉。**本机中转**（默认）：本机 `git` 把上游分支/标签取到本地裸仓库缓存（`%LOCALAPPDATA%\SystemToolkit\gitmirror\cache\<站点Id>-<项目Id>.git`，增量），用 `git merge-base --is-ancestor` 判断每个引用是新分支 / 快进 / 分叉，再 `git push --porcelain` 推到 GitLab（引用很多时按命令行长度分批）；**GitLab 原生拉取镜像**：`PUT / POST / GET /projects/:id/mirror/pull`（17.6+；更旧的版本退回改 `import_url` + `mirror`），需要 Premium / Ultimate 许可，免费版会把 `mirror` 参数按许可过滤掉，工具会提示改用本机中转。安全设计：新分支与快进直接推；分叉分支（GitLab 上有独有提交）和被重指的标签只有勾选「强制覆盖分叉分支」并点「确认继续」才覆盖，且带 `--force-with-lease`；上游已删除的分支/标签同理要勾选并确认才删。「上游 URL 模板」作用于所有缺导入源记录的项目，必须含占位符（如 `{project}`）——不含的一律忽略，只给单个项目指定上游用项目行的「上游 URL」。**令牌要求**（见上文「仓库同步：GitLab 令牌需要的权限」）：经典令牌勾 `api`；精细权限令牌至少要 Project: Read 与 Code: Push，建议再加 Code: Download。缺 Code: Download 时读不了 GitLab 仓库，`PlanByDryRunAsync` 改用 `git push --dry-run --porcelain` 探差异（标志 `=` 已是最新 / ` ` 快进 / `*` 新建 / `!` 被拒＝分叉或标签已存在），代价见 README。精细权限令牌缺权限时 GitLab 回 `403 {error: insufficient_granular_scope, error_description: "…requires … the following … permissions: [Code: Download]"}`，`error_description` 里写的就是缺的那一项；只做显示用的接口（`/user`、`/version`、`/personal_access_tokens/self`）各自的 403 都被容忍，不拦连接测试。**SSH 推送**（借鉴 bachp/git-mirror）：用项目的 `ssh_url_to_repo`，令牌只负责检索；git 以 `BatchMode` 运行，不会卡在密码 / 指纹确认上。**LFS**：先按要推的提交 `git -c remote.origin.url=<上游> lfs fetch origin <提交>…` 取对象进缓存，再 `git lfs push <GitLab> --all`，排在 git push 之前。任务由进程级单例 `GitMirrorRuntime` 串行执行，切换页面不中断；「停止」会杀掉正在跑的 git 进程；单条 git 命令 1 小时超时，到点终止整个进程树。令牌和导入源里的凭据只出现在拼给 git 的地址里，显示 / 日志 / 错误信息一律经 `UrlTools` 脱敏。站点持久化 `%LOCALAPPDATA%\SystemToolkit\gitmirror-sites.json`（令牌明文，注意保管）。
- **仓库同步：同步前的核对与记录**。算差异计划时顺带算每个快进 / 分叉分支会带过去什么（`rev-list --count` 提交数、`diff --name-status -M -z` 逐文件变化、`diff --shortstat` 增删行数、`ls-tree` 文件总数；分支特别多时只算前 25 个，默认分支不计）。**清库判定**（`FileChangeStats.WipeSuspect`）：原有文件 ≥ 10、被删 ≥ 8 个且 ≥ 原有数量的八成、剩下的不到一半——改名的文件不算删除（`-M` 识别改名，整目录搬家不会误判），不满足就不拦。命中的分支第一轮不推、报告「待确认清库」，和强推、删除一样走「确认继续」。**更新日志**是队列里的一种只读任务（`SyncJob.AnalyzeOnly`）：复用差异计划，再列每个分支的提交（上游一侧 `old..new`，分叉的另列 GitLab 独有的 `new..old`）与文件变化，以及上游默认分支现有的文件（各最多列 300 / 5000 条）；不占用项目行的同步状态。**导出文件**：`git archive --format=zip` 再用 `ZipFile` 解压到 `%LOCALAPPDATA%\SystemToolkit\gitmirror\export\<站点Id>-<项目Id>\`（不动缓存仓库的 HEAD 与索引，LFS 文件导出的是指针），「清理本机缓存」会连同导出一并清掉。**同步记录**写 `toolkit.db` 的 `gitmirror_records` 表（每条 = 一个任务结果或一条操作说明，任务结果整体存 JSON，最多留 5000 条），运行时第一次用到记录时读回，并按每个项目最新一条恢复行上的同步状态。**列宽**：拖动表头边缘时 DataGrid 会改写列的 `Width`（像素列变成新的像素值、比例列改写星号权重），`ColumnWidthMemory` 盯这个属性、停手后存进 `%LOCALAPPDATA%\SystemToolkit\gitmirror-ui.json`（列用表头文字标识），下次打开还原。
- **仓库同步：少连 GitHub**。每次任务都要知道上游现在最新的是什么，不问 GitHub 就没法知道有没有新提交；但问法可以省：读上游只用一次 `git fetch`（它自己先问上游有哪些引用，再取本机缺的对象；取完后缓存里的分支、标签就是上游的镜像，用 `for-each-ref` 从缓存读，不再单独 `ls-remote` 一遍）。预览、更新日志这类只读任务在 2 分钟内沿用刚读到的上游状态（`UpstreamSnapshots`，只在内存里），连着点「预览差异 → 更新日志」不再连 GitHub；「开始同步」不沿用，每次都读最新的，保证推上去的是最新代码。沿用状态在「清理本机缓存」或超过 2 分钟后作废；沿用期间上游连不上，预览照样能出，同步则如实报错。实测经代理访问 GitHub：列引用 1.5～2.2 秒、只协商不下载的 fetch 1.5～3.5 秒、读本机缓存 0.05 秒。
- **MCP 接入数据持久化**：`%LOCALAPPDATA%\SystemToolkit\mcp-access.json`（接入项令牌/统计 + 各服务记忆端口）；首次使用自动创建"默认接入"项。
- **对话框归属**：工具视图通过 `TopLevel.GetToplevel(this)` 取宿主主窗口作为 `ShowDialog` 的 Owner；`Dialogs.Owner` 静态单例在单窗口宿主下依然成立；宿主自己的对话框（取色器）走 `AppDialogs.Owner`。
- **路由读取**：`GetIpForwardTable2`（P/Invoke），不受系统显示语言影响。注意 `MIB_IPFORWARD_ROW2` 实际 ABI（104 字节）与 MSDN 语法页字段顺序不一致：`Origin` 在实际内存布局中位于结构**末尾**。
- **跃点语义**：`route print` 显示的跃点 = 接口跃点 + 路由跃点，界面显示总跃点并拆解说明。
- **备份目录**：`%LOCALAPPDATA%\NetRouteList\backups\*.json`（沿用原独立版目录，旧备份继续可用）。

## 本地保存了什么（数据落点一览）

统一数据库：`%LOCALAPPDATA%\SystemToolkit\toolkit.db`（SQLite，WAL 模式）。令牌、密码这类**隐私信息不进数据库**，各自存在本机文件里（明文，注意保管）。

| 卡片 | 内容 | 重启后还在 | 存放位置 |
|------|------|-----------|---------|
| 操作日志 | 统一日志（保留 30 天，界面读回最近 500 条） | 是 | `toolkit.db` 的 `logs` 表 |
| 流量监控 | 历史流量（保留 14 天） | 是 | `net_traffic` 表 |
| 流量监控 | 代理分析地址、自动刷新 | 是 | `settings` 表（Clash 密钥属于隐私信息，不保存） |
| 仓库同步 | 同步记录（最多 5000 条）与各项目上次的同步状态 | 是 | `gitmirror_records` 表 |
| 仓库同步 | 列宽 | 是 | `gitmirror-ui.json` |
| 仓库同步 | 站点（含令牌、GitHub 令牌） | 是 | `gitmirror-sites.json`（明文） |
| 串口 MCP | 收发监控记录（最多 5000 条） | 是 | `serial_records` 表 |
| 串口 MCP | 串口参数、HEX 显示等偏好、能力启用开关 | 是 | `settings` 表 |
| ADB 手机控制 | ADB 路径、能力启用开关；操作记录最多 2000 条 | 是 | `settings` 表、`adb_records` 表；逐连接 AI 授权仅保存在内存 |
| 文件传输 | 传输记录（最多 5000 条）、能力启用开关 | 是 | `transfer_records`、`settings` 表 |
| 文件传输 | 站点（含密码、用户名、私钥路径） | 是 | `transfer-sites.json`（明文） |
| PLC IP 扫描 | 扫描设置、上一次扫描的结果 | 是 | `settings` 表 |
| 路由管理 | 手动备份、恢复前的安全快照 | 是 | `%LOCALAPPDATA%\NetRouteList\backups\*.json` |
| 路由管理 | 增 / 改 / 删路由 | 改的是系统路由表，工具不留副本；操作进统一日志 | 系统状态 |
| 权限医生 | 诊断报告 | 否，每次现诊断 | 仅内存 |
| 权限医生 | 修复文件夹 ACL | 改的是系统 ACL，修复前不留副本 | 系统状态 |
| 清理右键菜单 | 禁用状态、删除前的 `.reg` 备份 | 是 | 注册表；`%LOCALAPPDATA%\SystemToolkit\MenuClean\backups\` |
| COM 扩展管理 | 禁用状态 | 是 | 注册表（Blocked 列表） |
| 开机启动项 | 禁用状态、删除前的备份与还原记录 | 是 | 注册表（StartupApproved）；`%LOCALAPPDATA%\SystemToolkit\StartupMgr\backups\` |
| 开机启动项 | 服务启动类型、计划任务的改动 | 改的是系统状态，不留副本 | 系统状态 |
| 安全弹出 | 设备列表、占用进程、句柄 | 否：每次现扫，工具不保存任何数据（弹出 / 清理操作进统一日志） | 仅内存 |
| 宿主 | 主题、窗口位置与大小、关闭按钮的行为（最小化到托盘 / 退出程序）、是否自动启动 MCP 网关、开机自启的两个选择 | 是 | `settings` 表（`theme` / `window` / `closeToTray` / `mcpAutoStart` / `autoStart` / `startInTray`） |
| 宿主 | 开机自动启动 | 是 | 注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\SystemToolkit`（关掉就删） |
| 宿主 | 卡片背景 | 是 | `card-appearance.json` 与 `cardbg\` |
| 宿主 | AI API 档案（含 DPAPI 加密的密钥）、默认档案 | 是 | `ai-profiles.json`（当前 Windows 用户加密；不进入 SQLite） |
| 宿主 | MCP 接入授权（含令牌）、各服务记忆的端口 | 是 | `mcp-access.json`（令牌明文） |

- **不保存的**：各工具的扫描结果（右键菜单、COM 扩展、启动项——每次重新扫描）、搜索词与筛选条件、流量实时表。
- **不留副本的改动**：文件夹 ACL 修复、服务启动类型、计划任务删除、路由增删改——改动只落在系统里，工具没有可回滚的记录（路由可以先手动备份再改）。
- 配置文件写入一律「先写临时文件再整体替换」，读不出来时先把原文件留底成 `.bad.bak`，不会直接覆盖掉。启动项删除前先把还原记录落盘，落不下来就不删。

## 已验证

- 解决方案 Release 构建 0 错误；警告与迁移前一致（Core Windows API 的 CA1416 平台标注，无新增类别）。
- UI 实测：主页卡片渲染 → 进入路由管理（总览数据、备份列表加载旧备份）→ 普通权限红字提示 → “以管理员重启” UAC 流程 → 重启后回到主页且权限变绿。
- 权限医生实测：诊断 `E:\Programs\Trae CN`（安装“错误 5”现场）命中孤儿 SID/缺写权限/写入被拒全部问题；修复按钮普通权限下正确引导提权；实测授予修改权限后安装成功。
- 清理右键菜单实测：本机扫描 925 项（第三方 202 / 残留 59 / 已禁用 65），ProgID 间接路径补全后覆盖右键 .exe 的全部注入项；残留一键清理、禁用/启用、.reg 备份还原、搜索三视图联动、共享详情（注册表值/文件信息/等效命令）均验证。
- COM 扩展管理实测：本机 106 个扩展（图标叠加 35，超系统 15 上限）；搜“手机”经疑似菜单文字命中夸克扩展并展开显示其全部菜单文字（发送到手机/PDF转Word 等）；黑名单禁用写入注册表实测生效，重启资源管理器后菜单项消失。
- 开机启动项实测：本机三页扫描 —— 启动项 36（含 Active Setup 4 与 UWP StartupTask 10；已禁用状态与任务管理器互通）· 服务 359（自动 120）· 计划任务 202（登录触发 36 · 第三方 8；TaskCache/Tasks 目录锁死由 COM 通道绕过）；10 类启动位置全覆盖。
- 操作日志卡片实测：点击进入 → 统计/级别筛选/来源筛选/清空均正常，进入工具本身产生日志并实时归集。
- 卡片背景实测：⚙ Flyout 色板即时变色、取色器自定义色、本地图片背景均正常；重启后配置完整恢复；主题循环切换（跟随系统/浅色/深色）即时生效。
- PLC IP 扫描实测：192.168.1.0/24 全段 254 地址 → 发现 19 台设备（IP/MAC 全部正确，含 00-30-1B 工控设备网段）；端口识别（S7/Modbus/EtherNet-IP/SC）与单行「🔍 探端口」补测实测通过（157/158/159 探出 23）。
- 流量监控实测：管理员下内核 ETW 会话正常启动，进程实时速率列表正常显示（用户确认）；非管理员下明确拦截并引导提权；右键菜单五项（详情/文件位置/搜索/复制/结束）与详情对话框（含 TCP 连接表）已交付。
- 串口 MCP 实测（com0com 虚拟串口对 COM4↔COM6 模拟设备）：MCP 协议全通——initialize（协议版本回显）/ tools/list（6 工具）/ tools/call 全部正常；无令牌与已删除令牌返回 401，通知返回 202；`open_serial_port` + `send_serial_data("AT\r\n")` → 设备收到 AT 并回 `+OK\r\n`，等待窗口内收到应答（转义文本 + HEX 双格式返回）；HEX 模式发送、无应答超时、串口未开报错（isError）、关闭/重开均验证；卡片监控列表实时显示 `AI→串口`/`串口→返回` 行与收发统计；「MCP 服务」弹窗服务启停/端口记忆/新增删除接入项/复制含令牌 URL 验证通过。
- 文件传输实测（本机 pyftpdlib 临时 FTP 服务器）：MCP 5 工具全通——`transfer_file_direct` 上传（远端落地内容一致）与下载（内容一致）、按站点 `transfer_file` 上传、`list_remote_dir` 列目录、`get_transfer_status`；密码错误返回 isError + 服务端原因（530 Authentication failed）；AI 调用记录参数摘要中**密码自动脱敏 `***`**；界面侧站点新增弹窗（uia 填表保存）→ 站点表立即出现 → MCP `list_transfer_sites` 立即可见；传输记录页实时显示每次传输（协议/站点/大小/耗时/速度）。
- 仓库同步实测：核心逻辑用仓库外的端到端测试台验证 125 项全过（本地裸仓库分别扮演 GitHub 上游与 GitLab 项目 + 模拟 GitLab API）——翻页 / 导入源识别 / 凭据脱敏、预览不改 GitLab、一键刷新（快进与新分支直接推，分叉 / 重指标签 / 已删引用不动）、强制覆盖与删除的两段式确认、分叉分支的独有提交数、无关历史、120 个长名分支分批推送、原生镜像（Premium 流程 / 免费版提示）、失败信息脱敏、被拦截时的诊断提示（网关 / WAF 的 HTML 403、重定向到登录页、范围不足、IP 白名单、限流、地址带路径）、读取令牌范围、不含占位符的上游模板被忽略、精细权限令牌（缺 User: Read 的指引、不读用户也能同步、逐项授权显示）、项目描述里的 origin、SSH 推送地址、Git LFS 对象（不勾 0 个 / 勾了随代码同步）、单条命令超时与 SSH 非交互、已计划删除的项目被跳过、GitHub 代理的解析与注入、缺 Code: Download 时的试推比对（快进 / 新分支 / 标签重指 / 不改动 GitLab / 确认后强推）、清库预警（上游删库只剩说明文件：识别为疑似清库、预览摘要里提示、未确认不推、确认后才推；整目录搬家不误判；分叉 + 清库时同时标出 GitLab 独有提交数）、更新日志（提交清单 / 文件增删改名 / 上游现有文件 / 两侧提交分开列）、导出上游文件（文件夹里是能直接打开的文件）、任务结果原样存取（记录落库用）、少连 GitHub（用 ext:: 替身数连接次数：一次任务只连上游一次；只读任务沿用、同步不沿用；上游连不上时预览仍可用而同步如实报错；清理缓存或超过时限后作废；试推比对路径同样只连一次）、上游地址换算成网页地址（去掉结尾的 .git、`ssh://` 与 scp 写法换成 https、本地路径不给链接）。界面实测（uia；当时工作站处于锁定状态，只能用 Invoke / Value / Toggle / Expand）：新增站点（就地测试连接）→ 自动检索 6 个项目 → 行内刷新 → 勾选后出现「确认继续」→ 确认后 GitLab 仓库的变化与预期一致 → 刷新全部（已是最新 / 首次同步 / 分叉 / 认证失败逐行着色）→ 中途停止（卡住的上游被取消、无残留 git 进程）→ 同步记录 → 清理缓存（含只读对象文件）；并用真实 GitHub 验证了无权限仓库的错误提示与凭据脱敏；API 客户端对真实 GitLab.com 验证过（地址正确时能拿到 GitLab 的 JSON 应答，把项目页面地址当成 GitLab 地址会被当场拦下——这种误填在旧版里表现为被 Cloudflare 重定向到登录页后的 403）。另用一枚真实的 GitLab.com 精细权限令牌（Project: Read + Code: Read / Push，没有 Code: Download）在真实程序上走通了：测试连接（12 个项目，1 个已计划删除的不列出）、检索、试推比对预览、刷新（该项目与 GitHub 一致，结果「已是最新」）；各接口所需权限对照 GitLab 官方文档逐项核实过。后来换成一枚带 Personal Access Token: Read / Metadata: Read、同样没有 User: Read 的精细令牌：测试连接显示绿色成功并列出令牌的逐项授权（GitLab 界面的权限名与资源范围），只给一条「可选：再加 Code: Download」，不再把读不到当前用户写成警告；用这枚令牌对一个项目做了预览差异：试推握手通过，结果与 GitHub 一致。再换成一枚带 Code: Download 和 User: Read 的令牌后，测试连接只显示成功与授权清单，没有任何提示。令牌权限气泡（嵌入 GitLab 令牌页面截图）实测：点「❓ 权限怎么配」弹出、填无效令牌测试时自动弹出、令牌正确时不弹。记录与核对（真实 GitLab.com + 真实界面）：默认窗宽下项目名完整显示（「项目」列 262 像素，「来源」列 101）；「更新日志」对一个有 2 个分支待更新的项目列出分支（各自 1 个提交、文件 +10 −34 / +1 −1）、提交记录、文件变化（1 个文件被修改，带状态标记）和上游现有 17 个文件；「导出上游文件并打开」把 17 个文件导出到本机文件夹并打开资源管理器；同步记录落进 `toolkit.db`，重启后记录页和 5 个项目的「已预览」状态都恢复。列宽的「拖动 → 列的宽度变化 → 存盘 → 新表格还原 → 恢复默认」用 Avalonia.Headless 模拟真实鼠标事件验证 10 项（不占用用户鼠标）；**没有用真实鼠标拖过**（验证时工作站处于锁屏状态）。表格里的上游地址链接实测（真实界面）：有 GitHub 上游的项目都显示成链接（uia 按 `btn-openupstream` 在可见行里找到 8 个，Name 是「打开 <路径> 的上游」），没有上游的项目是空格；点第一个，Edge 打开了对应上游的 GitHub 页面（窗口标题是上游仓库的名字），程序里只是选中了这一行、结果区没变（没有触发同步）。样式用无界面渲染把真实视图在浅色 / 深色主题下各看了一遍：主题色、字号与同一行其它列一致、悬停出下划线且不加底色；scp / `ssh://` 写法换成网页地址做链接，本地路径按普通文字显示。**尚未实测**：把新提交真正推上 GitLab.com（试推只验证了推送握手与授权）、真实 GitLab 上的 SSH 推送与 LFS 上传。**原生拉取镜像引擎只对模拟接口验证过协议流程，尚未在真实的 Premium / Ultimate 实例上验证。**
- 本地保存实测（真实程序，改设置 → 正常关闭 → 重启 → 核对 → 改回原样）：操作日志卡片重启后读回以前的记录；文件传输的传输记录、串口 MCP 的收发记录从 `toolkit.db` 读回；MCP 设置里关掉的「文件传输」能力重启后仍是关着的；串口参数（HEX 显示、附加回车、行历史条数）重启后恢复；PLC IP 扫描的网段、端口、「隐藏本机」和上一次扫描的结果表重启后恢复（结果表用的是写进设置表的虚构数据，没有真的去扫描网络）；主题重启后保持；窗口位置两次重启都恢复到同一处、不漂移。配套的自动化：串口参数记忆 6 项（构造 → 改 → 再构造模拟重启 → 设置表没被默认值覆盖 → 非法值不把界面带坏）、启动项「删除前备份 / 还原」8 项（用一个临时命名的 HKCU Run 值走 新增 → 删除 → 还原，核对值与类型都原样；索引损坏先留底；还原记录写不下来时拒绝删除）。实测中修掉的问题：串口参数重启后"丢了"（界面模型构造时刷新串口列表会先触发一次保存，把还没恢复的默认值写回去）、窗口位置被存成 (0,0)（Avalonia 的 `Position` 在窗口居中显示后并不可靠，且关闭那一刻窗口句柄已经查不到位置）。
- 安全弹出实测（仓库外的控制台测试台 + 无界面渲染；Windows 26300，普通权限）：**枚举** 35 ms 列出本机两台 USB 设备（UAS 移动硬盘「External USB3.0」G:、读卡器「Generic STORAGE DEVICE」H:），内置 NVMe / SATA 盘正确排除，磁盘号 / 总线 / 容量 / 厂商 / 序列号 / 弹出目标 / 设备树与「磁盘管理」「设备管理器」一致。**查占用**约 4~5 秒扫 1.8 万个文件句柄：G: 找到 dllhost（9 个目录句柄）+ Everything（2 个卷句柄）+ 资源管理器，H: 找到资源管理器的 2 个目录句柄；非管理员 199~202 个进程打不开（如实提示）、1 个挂住的句柄被看门狗跳过而不卡死。**清理**：自起子进程占住文件 → 扫描找到 → 优雅关闭（无窗口进程如实报失败）→ 结束进程后扫描看不到它；强制关闭句柄后子进程随即报「句柄无效」（同步 / 异步目录句柄、映射的 DLL 都验证过）。**真实弹出**：H:（可移动磁盘）带着资源管理器的 2 个目录句柄一次成功，节点以 `CM_PROB_HELD_FOR_EJECT` 留在设备树、盘符与磁盘接口消失、收到 2 次热插拔通知；G:（NTFS 移动硬盘）第一次被卷拒绝（veto 类型 6 + `STORAGE\Volume\{…}`），强制关闭 dllhost 的 9 个句柄后第二次成功，期间 Everything / 资源管理器已自行更换句柄，核对步骤正确跳过、没有误关。**界面**：Avalonia.Headless 无界面渲染 6 个状态（空列表 / 两个设备 / 选中占用进程 / 确认条 / 切换设备 / 小窗口），20 项断言全过（含「刷新列表后同一个设备不重扫、占用原样保留」「切回设备重扫」）；渲染截图里修掉了三处：确认条不显示（计算属性没通知）、空状态杂乱、切换设备后句柄标题残留。**真实程序（uia，等用户空闲后启动）**：主页卡片 `card-ejecthelper` 可 Invoke → 视图出现；没插设备时是空列表提示 + 按钮置灰 + 状态文字（截图核对）；重新插入两台 U 盘后列表出现 2 个设备、「安全弹出」可用，选中后自动查占用完成（「扫描 20,408 个文件句柄，用时 4.9 秒：2 个进程、13 个句柄；203 个进程因权限无法检查；1 个句柄的查询卡住，已跳过」）。真机验证中修掉两处：工具内的「以管理员重启」与宿主状态栏同名 `btn-elevate`（改成 `btn-elevatehint`）、列表项容器的 UIA 名称是 ViewModel 的类型名（改绑内容文本：`item-device` / `item-occupant` / `item-handle`）。**尚未实测**：用 uia 在真机上选中设备 / 进程、点「安全弹出」和清理按钮的完整交互（列表项名称修完之后用户一直在用电脑，不能再启动程序抢前台；这部分逻辑与无界面场景是同一套）、管理员权限下的句柄扫描（SeDebugPrivilege 路径）、「重启资源管理器」按钮。
- 主页页签 / MCP 状态条 / 托盘 / 图标实测（Windows 26300，普通权限）。**无界面渲染**（仓库外的测试台：引用宿主工程、直接用宿主的 App 类）：三个页签、MCP 状态条的停止 / 运行 / 最小窗口宽度、深浅主题、三个工具页顶部各截一张；分桶 13 项断言与「返回主页后页签保持」全过。渲染里抓出并修掉四处：主页一打开就崩（`Static resource 'FluentTabItem' not found`）、页签项的 AutomationId 没生效（选择器带了 `/template/`）、状态条被开关撑成两行高、窗口一窄开关被裁掉。**真实程序（uia，等用户空闲后启动）**：`tabs-home` 与 `tab-home-system / dev / mcp` 的 AutomationId / Name 正确；切到各页签后只有本页的卡片；系统管理页进入路由管理再返回仍停在系统管理，MCP 页进入 Telnet 再返回仍停在 MCP 服务，工具页里旧的 `tb-mcpstate / btn-mcpstart / btn-mcpstop` 已不存在；状态条点「启动服务」→ `127.0.0.1:8642` 真实监听、状态变「● 运行中」、地址出现，点「停止服务」后还原。**托盘**：点「—」主窗口隐藏；单击托盘图标恢复；最大化状态下藏到托盘、恢复后仍是最大化；还原成普通窗口后矩形与启动时一字不差（隐藏前后各记一次位置，没有漂移）；右键菜单「显示主窗口」恢复窗口，「退出」结束进程且托盘图标随之消失、端口释放。**图标**：exe 的关联图标与窗口的 `WM_GETICON` 都是 stack-icon。**说明**：Windows 11 默认把新程序的托盘图标收进「隐藏的图标」区，要让它常驻任务栏需在系统设置的「其他系统托盘图标」里打开。**没有直接目视的**：任务栏与托盘图标的像素效果（按规范不截整屏，只核对了系统从窗口取到的图标就是那张图）。
- 标题栏 MCP 状态条与关闭按钮实测（同一环境）。**无界面渲染**（把真实主窗口放进 Headless 窗口）：标题栏在 1280 宽与最小宽度 1080（带「返回主页」）下的布局、MCP 气泡的停止 / 运行两态、程序设置弹窗在 Avalonia.Headless 里的常规 / AI API 两页渲染与绑定、UIA AutomationId、编辑档案和 fake OpenAI 流程；悬停逻辑（指针停在状态按钮上气泡弹出、离开后收起）在无界面里用指针移动 + 让定时器跑起来验证通过。渲染里抓出并修掉一处：绑定里写了 `McpStatus.!IsRunning`（路径中间取反），编译能过、主窗口加载就抛「Expected end of expression」。**真实程序（uia）**：标题栏 `btn-mcpstatus`（名称随状态变：「MCP 服务：○ 已停止」/「MCP 服务：● 运行中」）、`btn-mcpsettings`、`btn-appsettings` 齐全；点状态按钮弹出气泡，里面三个能力开关与「启动服务」/「停止服务」可操作，启动后标题栏状态变「● 运行中」、地址出现、8642 真实在听，停止后还原；程序设置窗口常规页里有 `chk-closetotray` 与 `btn-exitapp`。**关闭分流**：默认设置下点 ✕ → 主窗口隐藏、进程仍在；给窗口发系统关闭命令（`SC_CLOSE`——Alt+F4、系统菜单「关闭」、任务栏「关闭窗口」最终都是它）同样只是隐藏；在设置里把开关拨成「退出程序」后关闭按钮的名称随之变成「退出程序」，点 ✕ 进程退出、托盘图标消失；重启后设置保持为「退出程序」；拨回默认后名称变回「最小化到托盘」，用设置菜单里的「退出程序」退出，没有被「藏到托盘」拦住。验证后设置恢复为默认。**没有直接测的**：真实的 Alt+F4 按键（发键工具要求目标能接收焦点，改用同一条底层消息验证）；系统关机时不拦截（只按 `CloseReason` 写了代码）。
- 程序设置四项 + 单实例实测（同一环境）。**无界面渲染**：新设置窗口常规页在浅色 / 深色下各截一张，六个控件齐全，「启动后直接藏到托盘」在开机自启关着时整行置灰；`--minimized` 启动路径在无界面里走通（窗口打开后是隐藏的，参数只消费一次）。**真实程序（uia）**：启动后 MCP 网关自动拉起（标题栏「MCP 服务：● 运行中」，8642 在听）；状态栏不再有主题按钮，程序设置窗口里主题下拉切到「深色」、再切回「跟随系统」（截图核对深色生效）；程序在运行时再启动一次 → 仍只有一个进程、已有窗口到了前台；打开「开机自动启动」→ 注册表 `HKCU\…\Run\SystemToolkit` = `"…\Toolkit.App.exe" --minimized`，退出后**按这条命令原样启动** → 窗口直接藏进托盘、网关自动启动、托盘有图标；此时由资源管理器再启动一次 → 仍只有一个进程、藏在托盘的窗口被唤出并且到了前台；关掉「开机自动启动」→ 注册表里的值消失。验证中两处先报 FAIL 后来确认是脚本问题：读注册表值时中文路径被控制台编码弄乱（改 UTF-8 输出后核对一致）；窗口被唤出但不在前台（那次第二个实例是后台脚本启动的，没有切前台的权利；改由资源管理器启动后在前台）。验证后开机自启恢复为关闭、主题切回原值。**一次测试事故**：无界面测试台模拟 `--minimized` 启动时，主窗口「藏到托盘前先记一次位置」把设置表里的窗口位置覆盖成了 (0,0)/1280×760。已堵住（`MainWindow.PersistBoundsEnabled`，测试台关掉它），被覆盖的位置按早期验证日志里的读数校准恢复。
- 标题栏改版与滚动条贴边（无界面渲染）：标题栏在 1280 宽与最小宽度 1080（带「返回主页」）下的布局，MCP 一组总宽 202（状态 162 + ⚙ 40），「设置⚙」自然宽度 74；指针停在状态按钮上 0.9 秒、移开再回来，气泡都不弹，点击才打开；主页在窗口宽 1280 / 1080 / 1600 下竖滚动条的右缘都等于窗口右缘，页签头与第一张卡片左缘一致（90 / 48 / 250）。改之前的问题由用户在真实程序里发现：悬停气泡「不停地跳出又关闭」、滚动条离窗口右缘有距离。**真实程序（uia，用户关闭自己的实例后启动新版本）**：标题栏 `btn-mcpstatus`（162）、`btn-mcpsettings`（40，紧挨着）、`btn-appsettings`（74）位置与无界面一致；**真实鼠标停在状态按钮上 2 秒气泡没有弹出**；点击后气泡打开（三个能力开关在）、再点一次收起；点击 ⚙ 弹出「MCP 服务」设置窗口（里面有 `tabs-mcpsettings`），发关闭消息后正常关闭；设置气泡正常；竖滚动条右缘与页签区右缘、窗口可见区域右缘是同一个位置（-321）；用设置菜单退出。第一次跑这份验证时有两项不实：「悬停不弹」标了通过，其实是悬停命令用法写错、鼠标根本没动（只回了一句用法提示）；「MCP 设置窗口没关掉」是给关闭脚本传中文标题时参数错位。都修掉后重跑才是上面的结果。
- MCP 设置入口挪进气泡（接上一条：标题栏的 ⚙ 与分隔线去掉了，「MCP设置⚙」放进气泡标题行右侧）。**无界面渲染**：标题栏 MCP 状态按钮 162、「设置⚙」74（间隔 6），最小宽度 1080 下不重叠；气泡标题行 272 宽里标题占 `*` 列、按钮 84×23 右缘贴齐内容右缘，浅色 / 深色各截一张；按钮中心命中到的是它自己（`AccessText < ContentPresenter < Button#btn-mcpsettings`）；模拟按下 / 松开后气泡 `IsOpen=False`、「MCP 服务」设置窗口已打开，关掉设置窗口后气泡没有自己回来。渲染里抓出并修掉两处：① 新按钮的文字颜色照仓库惯例写了 `AccentTextFillColorPrimaryBrush`，结果是普通黑色——这个名字在 Fluent 主题里不存在（见下一条踩坑记录），改用 `SystemAccentColor` + 深浅色主题字典（浅色 `#0078D7`、深色 `#4CC2FF`，悬停保持强调色）；② 气泡里的按钮打开模态窗口后气泡没有自己收起，改成点击时先收气泡再弹窗口。**没有在无界面里验证的**：气泡内按钮的悬停高亮——测试台里气泡挂在主窗口的覆盖层上，往主窗口发指针移动时标题栏按钮能进入悬停态、气泡里的按钮不能（点按能收到），悬停效果留到真实程序里看。**真实程序（uia + 按句柄截图；后台脚本等用户空闲满一分钟才启动，每个会动鼠标的步骤前再查一次）**：标题栏 `btn-mcpstatus`（162）、`btn-appsettings`（74，间隔 6），`btn-mcpsettings` 不在标题栏；点状态按钮后出现独立的顶层窗口（306×280），里面有 `btn-mcpsettings`（84×23，与无界面一致）、`tb-mcpbar-url`、三个能力开关、`btn-mcpbar-stop`，截图里「MCP设置⚙」在标题行右侧、强调色；验证后设置表与验证前一致、程序正常退出、8642 释放。**真实鼠标**（第二次，同样由后台脚本在空闲时执行）：指针停在按钮上 → 按钮出现圆角灰色高亮、文字保持强调色、提示气泡出现、气泡仍然打开；在按钮中心真实点击 → 「MCP 服务」设置窗口打开，气泡窗口从可见窗口列表里消失（`btn-mcpsettings` 找不到了），关掉设置窗口后气泡没有自己回来；程序正常退出。验证脚本的两点：只在用户空闲满一分钟时启动，每个会动鼠标的步骤前再查一次——第一次进行到一半时用户回到电脑前，脚本跳过悬停与点击并自行退出；第一轮日志里「气泡是独立顶层窗口」一项显示失败，是脚本把 `find --any-window` 输出第一行的句柄（那是主窗口的）当成了控件所在窗口，改用截图进程的窗口枚举后通过。
- RouteDump 输出与本机 `route print` 一致（结构体 ABI 自检通过）。
