# 系统管理工具集 · 开发指南（AGENTS.md）

面向在本仓库工作的 AI 助手与贡献者：架构约定、代码模式、构建验证流程。读完即可上手新增工具或改现有工具。

## 项目是什么

基于 **Avalonia 12 + .NET 10** 的 Windows 系统管理工具合集：卡片式主页 + **一个工具一个模块（ToolModule）**。全部 UI 中文。仅面向 Windows（大量 P/Invoke 与注册表/ETW/COM）。

## 目录结构（约定）

```
SystemToolkit.sln
├─ src/
│  ├─ Toolkit.Shell/               # 抽象层：IToolHost（Log/ElevateRestart/IsElevated/StatusText）、ToolModule 基类、ToolLog
│  ├─ Toolkit.App/                 # 宿主：主页卡片墙、工具切换、全局提权、统一日志、主题切换、卡片背景自定义
│  └─ Tools/<工具名>/
│     ├─ <Name>.Core/              # 核心库（必须无 UI 依赖；服务/模型/P/Invoke 都在这）
│     └─ <Name>.Ui/                # Avalonia UI（CommunityToolkit.Mvvm；引用 Shell + 自己的 Core）
└─ tools/RouteDump/                # 命令行自测工具
```

**依赖方向（严格）**：`Toolkit.App → 各工具.Ui → {各工具.Core, Toolkit.Shell}`。工具**不引用宿主**，只通过 `ToolModule.Host`（IToolHost）访问提权/日志/状态。禁止循环引用。

## 新增一个工具的标准流程

1. `src/Tools/XxxTool/` 下建 `XxxTool.Core` + `XxxTool.Ui` 两个类库（照抄任意现有工具的 csproj：Avalonia 12.1.4 / DataGrid 12.1.2 / CommunityToolkit.Mvvm 8.4.2；`AvaloniaUseCompiledBindingsByDefault=false`）；
2. Core 放扫描/操作逻辑（静态服务或实例服务），**UI 无关、可单测**；
3. Ui 实现 `XxxToolModule : ToolModule`（`Id/Title/Glyph/Description/CreateView()`；`const string ToolTitle` 同时作统一日志来源名）；
4. 注册三处：`dotnet sln add` 两个 csproj；`Toolkit.App.csproj` 加 ProjectReference；`App.axaml.cs` 的 `InitializeTools` 清单加一行；
5. 主页自动出现卡片。**必须设置 AutomationProperties.AutomationId/Name**（见"UIA 调试"）；
6. 日志：VM 里 `Host.Log(ToolTitle, message)`；消息以 `✔`/`✘`/`△` 开头会被统一日志面板着色（绿/红）。

## 现有工具速览（都在 src/Tools/ 下）

| Id | 工具 | 核心机制要点 |
|----|------|-------------|
| netroutelist | 🌐 路由管理 | P/Invoke GetIpForwardTable2；注意 MIB_IPFORWARD_ROW2 实际 ABI 与 MSDN 字段顺序不一致（Origin 在末尾） |
| permdoctor | 🔐 权限医生 | .NET 内置 ACL API（GetAccessControl 只读 DACL+Owner，读 SACL 需 SeSecurityPrivilege 会抛异常）；禁用写 HKCU 覆盖（合并视图优先于 HKLM） |
| menuclean | 🧹 清理右键菜单 | 场景=注册表位置聚合（*、Directory、ProgID 间接路径等）；禁用=HKCU LegacyDisable/Blocked 黑名单（可逆）；删除前 reg export 备份 |
| shellext | 🧩 COM 扩展管理 | Approved 清单+CLSID 组件名；"疑似菜单文字"=LoadLibraryEx(AS_DATAFILE) 纯数据映射扫字符串资源（LoadString 必须取 ToString(0,len)，全 buffer 会带残留出空行） |
| startupmgr | 🚀 开机启动项 | 10 类位置；禁用=StartupApproved（任务管理器同机制）；计划任务用 dahall/TaskScheduler NuGet（COM 通道——本机 TaskCache/Tasks 目录 ACL 锁死时依然可用）；服务=HKLM Services Start 值 |
| plcscanner | 📡 PLC IP 扫描 | WinForms 项目迁移；ScanCore 原样保留；SendARP 多源地址探测；无引号含空格命令要逐段累积找真实文件（否则误判残留） |
| nettraffic | 📶 流量监控 | 内核 ETW NETWORK_TCPIP（TraceEvent：kernel.TcpIpSend/Recv 等 8 个事件）按 PID 聚合，需管理员；右键详情=ProcessDetailService（WMI 命令行）+GetExtendedTcpTable 连接表 |
| serialmcp | 🔌 串口 MCP | 手实现 streamable HTTP（HttpListener+JSON-RPC 2.0，仅回环+Origin 校验+令牌）；**DataReceived 在 com0com 下会触发丢失 → 读取走"事件+主动轮询驱动缓冲"双路径**；SerialMcpRuntime 单例跨视图存活；服务定义注册到 Shell 的 McpServiceRegistry，接入授权/端口记忆在 McpAccessStore |
| filetransfer | 📤 文件传输 | FTP=FluentFTP（v48 无 (host,port,user,pass) 构造，用属性赋值）；SFTP/SCP=SSH.NET（密码或 PrivateKeyFile 二选一，SFTP 上传前逐级建远程目录）；MCP 服务继承 **Shell.Mcp.McpHttpServer 基类**（新 MCP 服务照抄 TransferMcpRuntime.Server，别再手写 HTTP 层）；站点持久化 transfer-sites.json；AI 调用日志**密码参数脱敏** |
| gitmirror | 🔄 仓库同步 | 刷新 GitLab「仓库 URL 导入」的项目。**GitLab 拉取镜像是 Premium / Ultimate 功能**（免费版 `mirror` 参数被许可静默过滤）→ 默认「本机中转」：本机 git 取上游到裸仓库缓存（GitLab 侧引用存 `refs/tool/gitlab/*`，`merge-base --is-ancestor` 判快进 / 分叉）再 `push --porcelain`（强推带 `--force-with-lease`）；原生引擎走 `/projects/:id/mirror/pull`（17.6+）。项目 API 的 `import_url` 只对 Maintainer+ 回显且可能内嵌凭据——显示 / 记录前必过 `UrlTools.ScrubCredentials`。API 客户端显式带 User-Agent（.NET HttpClient 默认没有）；报错区分「GitLab 返回的 JSON 错误」与「不是 GitLab 给的响应（前置网关 / WAF / 统一认证 / 本机代理）」；`gitlab.com`、`jihulab.com` 带路径的站点地址直接拦下。「上游 URL 模板」作用于所有缺导入源的项目，必须含占位符——不含的一律忽略（固定地址会把一个仓库的分支推进所有不相干的项目）。上游也可以写在 GitLab 项目描述里（bachp/git-mirror 的约定：YAML 的 `origin:`），解析顺序 手工覆盖 → 导入源 → 描述 → 模板。推送方式 `PushTransport`：HTTPS 令牌 / SSH（`ssh_url_to_repo`，git 以 `BatchMode` 非交互）；`SyncLfs` 时先 `lfs fetch` 再 `lfs push --all`、排在 git push 之前。读当前用户（`/user`）只用于显示：精细权限令牌缺 User: Read 时测试连接照样通过。访问 GitHub 走 `SystemProxy`（默认沿用 Windows 系统代理，命令涉及 github.com 时 `-c http.https://github.com.proxy=…`）；令牌缺 Code: Download 读不了 GitLab 仓库时 `PlanByDryRunAsync` 用 `push --dry-run --porcelain` 探差异。各接口所需权限见 README「仓库同步：GitLab 令牌需要的权限」。算差异计划时顺带算每个快进 / 分叉分支的文件变化，疑似上游已清库的（`FileChangeStats.WipeSuspect`：八成以上文件被删且剩下不到一半，改名不算删）归到确认步（`PendingWipe`）；「更新日志」是只读的队列任务（`SyncJob.AnalyzeOnly` → `AnalyzeCompleted` → `ChangeLogWindow`）；本机缓存是裸仓库，想在本机看文件靠 `git archive` 导出到 `gitmirror\export`；同步记录落 `toolkit.db` 的 `gitmirror_records`（`GitMirrorRecordStore`，启动时读回并恢复行状态）；列宽记忆 `ColumnWidthMemory`（`gitmirror-ui.json`）。读上游只 `git fetch` 一次（取完从缓存 `for-each-ref` 读，不再单独 `ls-remote`）；`UpstreamSnapshots`（内存、2 分钟）给只读的预览 / 更新日志沿用，同步不沿用，清缓存时 `Clear()`。强制覆盖 / 删除走两段式：先只报告（`PendingForce` / `PendingPrune`），用户点「确认继续」带 `Confirmed` 重新入队；表格里的「上游地址」列是链接按钮（`btn-openupstream` → `UrlTools.ToWebUrl`：去 `.git`、ssh / scp 写法换算成网页地址，本地路径不给链接） |
| telnetmcp | 🖥️ Telnet MCP | TcpClient+RFC854 IAC 过滤（WILL/DO 一律回 DONT/WONT，子协商跳过）；行缓冲+未读文本缓冲双轨（行→监控事件，未读→read/read_until 语义）；自动登录等 "ogin"/"assword"（经典避开首字母大小写）；GBK 用 CodePagesEncodingProvider；send 默认 newline+等回显，**wait_pattern 模式一次等到提示符**（长命令不用轮询）；超长命令（>256=tshell 常见输入行上限）提示+回显比对告警（普通命令不比回显——很多终端本就不回显）。记录 telnet_records 攒批写；参数 telnetmcp.params（密码不落库） |
| ejecthelper | 💾 安全弹出 | **枚举**：SetupAPI 列 `GUID_DEVINTERFACE_DISK` → 0 权限句柄发 IOCTL 查描述符 / 磁盘号 / 热插拔 / 几何 → 沿设备树父链找带 `CM_DEVCAP_REMOVABLE` 的祖先作弹出目标（UsbEject 的逻辑）→ 盘符按卷的磁盘区间归到磁盘（**不用 WMI**，UAS 盘的磁盘节点是 `SCSI\DISK…`）。**弹出**：`CM_Request_Device_Eject`（任务栏同款，普通权限即可），veto 翻中文；成功后节点带 `CM_PROB_HELD_FOR_EJECT` 留在树上。**查占用**：`NtQuerySystemInformation(SystemExtendedHandleInformation)` + `DuplicateHandle` + `NtQueryObject` 按卷的 NT 设备名前缀匹配（**Restart Manager 不能查整卷**）；名字查询会永久挂住 → 工作线程 + 看门狗放弃；非管理员约 200 个进程打不开，如实提示。**清理**：优雅关闭 / 结束进程 / 强制关闭句柄（先核对名字再 `DUPLICATE_CLOSE_SOURCE`）/ 重启资源管理器；后三个两段式确认。**通知**：`CM_Register_Notification` 订阅磁盘 + 卷接口类，回调线程上只举手。不保存任何数据 |
| logs | 📋 操作日志 | 内置工具（LogsToolModule 在宿主内），直接包 MainViewModel.Logs |

## MCP 基础设施（工具暴露 MCP 能力的标准通道）

- **注册**：工具 Core 实现模块类的 `static` 构造里 `McpServiceRegistry.Register(<IMcpServiceDefinition 能力实现>)`——工具**自动进聚合网关**（`McpGatewayRuntime`，单端口 8642 单 URL 暴露全部启用能力，AI 客户端配置不用改）。顶栏「🔌 MCP 服务」弹窗（`McpSettingsWindow`）：网关启停/端口 + 各能力开关（`SetEnabled` 控制 tools/list 是否含其工具）+ 接入授权；工具卡片内可提供"启动（网关+本能力启用）/停用工具"快捷入口。
- **授权**：`McpAccessStore`（Shell）全局唯一——按"接入项=一个 AI 客户端"发 32 位令牌，接入 URL = 服务地址 + `?token=`；停用/删除立即失效（每次 HTTP 请求校验）；调用统计与最近使用持久化在 `%LOCALAPPDATA%\SystemToolkit\mcp-access.json`（含各服务记忆端口，首次使用自动建"默认接入"）。
- **工具内打开设置弹窗**：`Host.ShowMcpSettings()`（IToolHost 扩展），不要自己 new 宿主窗口（工具不引用宿主）。
- **协议实现要点**：HTTP/JSON-RPC 骨架在 `Toolkit.Shell/Mcp/McpHttpServer.cs` 基类（令牌校验/Origin 校验/initialize 回显/通知 202/GET·DELETE 405 都在基类），目前唯一使用者是 `McpGatewayRuntime` 的网关服务器——**能力自身不要监听端口**，实现 `IMcpServiceDefinition`（`BuildTools/ExecuteTool/SetEnabled/OnToolCalled`）注册进 `McpServiceRegistry` 即自动进网关。错误分两层——协议错用 JSON-RPC error，工具执行错（串口未开等）用 result.isError=true 让 AI 可恢复。**敏感参数（密码）不要进监控日志**（TransferMcpRuntime.SummarizeArgs 有脱敏样例）。XAML 的 StringFormat 格式串**不能以 {0} 开头**（会被当 markup 扩展，写成 `'工具 {0} 个'`）。

## 宿主通用机制（做 UI 前先读）

- **提权是进程级**：`IToolHost.ElevateRestart()` → UAC 重启整个 exe。工具内只发请求，不自己拉起管理员进程。提权后 UIA 工具（普通权限）无法操作该窗口，属预期。
- **统一日志**：`MainViewModel.Logs`（上限500，最新在前）；`Log(source, message)` 是唯一通道。日志同时写进 `toolkit.db` 的 `logs` 表（保留 30 天），启动时读回最近 500 条——所以重启后日志卡片里还有以前的记录；「清空」连库里的记录一起清。
- **全局样式**：`Toolkit.App/App.axaml` 的 `card / sectionTitle / cardLabel / cardValue / mono / busyOverlay / toolcard` 等类，工具视图直接用 Classes 复用，不要自造重复样式。
- **主题**：`RequestedThemeVariant` 循环（跟随系统/浅色/深色）；颜色一律 `DynamicResource`。Avalonia 12 已移除 BoxShadowTransition；Transform 字符串必须写 `translate(0px,-3px)`（带括号+单位），写 `translate 0 -3` 启动即崩。
- **卡片背景**：背景**直接绑定按钮本体** `Background="{Binding CardBackground}"`（默认绿色非空保证命中），另加透明命中兜底层 —— Fluent 模板背景层不参与 hit-test，没有兜底层时悬停/点击只在文字上生效。
- **界面里嵌图片**：图片放工具 Ui 项目的 `Assets/` 下，csproj 加 `<AvaloniaResource Include="Assets\**" />`，XAML 用 `avares://<程序集名>/Assets/xxx.png` 引用（样例：仓库同步站点弹窗的令牌权限气泡）。
- **气泡（Flyout）**：Fluent 主题把气泡最宽限制在 **456**（WinUI 的 `FlyoutThemeMaxWidth`），内容更宽会被直接裁掉——在窗口 `Window.Styles` 里写 `FlyoutPresenter.<类名>` 覆写 `MaxWidth`，Flyout 上用 `FlyoutPresenterClasses` 应用（同一样例）。Avalonia 12 里 `FlyoutBase.GetFlyout` 已移除，代码里用 `按钮.Flyout?.ShowAt(按钮)`；`Run` 没有 `Opacity` 属性（XAML 编译报 AVLN2000）；窗口失去前台时气泡自动收起。
- **DataGrid 列宽可调 + 记住**：`CanUserResizeColumns` 默认开；拖动列头边缘时 DataGrid 会改写列的 `Width`（像素列变成新的像素值、比例列改写星号权重——Avalonia.Controls.DataGrid 12.1.2 的 `Resize`），订阅 `column.PropertyChanged` 里的 `WidthProperty` 就能持久化（样例 `ColumnWidthMemory`）。模板列要能点表头排序得设 `SortMemberPath`；`DataGridTextColumn` 只把字体 / 前景同步到单元格，要省略号或悬停提示就换模板列。DataGrid 的源码在独立仓库 `AvaloniaUI/Avalonia.Controls.DataGrid`（主仓库里没有），nuspec 的 `repository commit` 能对上版本。
- **`required` 属性在构造函数体里还没赋值**（对象初始化器在构造之后才跑）：VM 要拿初始化数据干活（建列表、算默认选中）就用构造参数，别用 `required` + 构造函数体——编译器会用 CS8602 提醒你。
- **本地保存的约定**（各卡片通用；每张卡片存了什么见 README「本地保存了什么（数据落点一览）」）：
  - **记录 / 历史**（会不断增长的）：各工具在 `toolkit.db` 自建表（`SqliteStore`，Core 可以引用 Shell；先例：`logs`、`net_traffic`、`gitmirror_records`、`transfer_records`、`serial_records`）。表名带工具前缀，带 `ts`（Unix 毫秒）与自增 `id`，设条数上限，「清空」连库一起清；运行时**第一次用到时才读回**（`EnsureHistory` 模式，读失败也只读一次）。来得密的（串口）先进队列、后台攒批写（`SerialRecordStore`），别在收发线程上同步写库。
  - **界面偏好 / 小设置**（非隐私）：`SettingsStore`（`settings` 表，键 → JSON，一项一行，读写同一套 options）。键写成 `工具.用途`：`serialmcp.params`、`plcscanner.settings`、`nettraffic.proxy`、`mcp.<能力id>.enabled`、`theme`、`window`。
  - **令牌、密码、密钥不进数据库**：留在各自的文件里（`gitmirror-sites.json`、`transfer-sites.json`、`mcp-access.json`）；Clash 密钥干脆不保存。
  - **配置文件（JSON）**：读失败先留底 `.bad.bak` 再从空开始；写入走 `AtomicFile.WriteAllText`（先写 `.tmp` 再整体替换）；写失败必须抛出让界面看到。
  - **恢复必须先于任何保存**：构造 VM 时先把保存的值读出来、置"恢复中"标志，再跑会触发保存的初始化，最后回填、清标志（见踩坑 27）。

## UIA / 自动化调试（强制规范）

所有关键可交互控件必须设置 `AutomationProperties.AutomationId` 与 `Name`（与全局 AGENTS.md 规范一致），命名 `控件前缀-语义名`（btn-/combo-/grid-/list-/tab-/input-/chk-/tb-/menu-）。完整清单在 README。调试用 laoqinskills 的 uia 脚本按 `--id`/`--name` 定位与 Invoke，不依赖坐标。

**注意**：uia 对 Avalonia Flyout 内按钮的 Invoke 可能落到宿主卡片上（历史教训）；验证 Flyout 交互用真实点击。TabItem 切换用 `--mode select`；ComboBox 选项在 `--any-window` 下搜索。**气泡 / 下拉的弹层是独立的顶层窗口**：内容要加 `--any-window` 才找得到，`--mode list` 不列出它；窗口一失去前台弹层就收起——uia、截图这类进程一起来它就关，`tree` 导出也会把它关掉。要看弹层长什么样，让一个**已经启动**的进程守着（轮询本进程新出现的可见顶层窗口，一出现就按 hwnd `PrintWindow` 截下来）。不要用 `--mode full` / `region` 截整屏：用户的前台多半是别的程序，会把无关内容截进来。**用户正在用程序时别自动化**：重启、点击、抢前台都会打断对方（实测用户在我验证时亲手打开了更新日志窗口，模态窗口一开，我的点击全部落空、等待全部超时）。先用 `GetLastInputInfo` 查空闲时间，空闲一分钟以上再重启 / 点击；只读查看（UIA 读、按 hwnd `PrintWindow`）不受影响。另外 `find --index k` 的输出仍会列出全部候选（它只决定操作哪一个），脚本按行号取文字要自己挑第 k 行。**真实鼠标操作前先校验坐标取到了**：空值会算出 `-2,16` 这种屏幕角落，鼠标就在用户屏幕的角上真实拖了一下（实测赶上报错，幸好落在锁屏遮挡层上）。锁屏或用户在用时，DataGrid 拖动这类指针交互改用 Avalonia.Headless 在无界面测试里模拟（`window.MouseDown / MouseMove / MouseUp`；要引用 `Avalonia.Themes.Fluent` 包才有主题，`Dispatcher.UIThread.MainLoop` 让 `DispatcherTimer` 跑起来；可视树里第一个 `DataGridColumnHeader` 是左上角的占位块、末尾还有填充块，按表头文字找，别按序号数）。

## 构建 / 验证流程（每次改动必须走）

```bash
dotnet build SystemToolkit.sln -c Release   # 必须 0 error（既有 CA1416 平台警告可忽略，不许新增类别）
src/Toolkit.App/bin/Release/net10.0/Toolkit.App.exe   # 运行验证
```

- **应用运行时会锁 bin 输出**：构建报 MSB3021/3027 先 `taskkill //IM Toolkit.App.exe //F` 再重建；**提权实例普通权限杀不掉**（拒绝访问），需要用户手动关闭后才能部署。
- 改 Core 后如果运行时行为诡异（旧样式/旧逻辑），先怀疑**增量构建没产出新 dll**：rm -rf obj bin 后全量重建。
- UI 改动用 uia 验证（见上节）；视觉/布局类改动截图给用户确认。

## 提交纪律

- 每个功能/修复一个 commit，中文提交信息说清"做了什么+实测结果"；
- 用户没说提交就不要提交，更不要 push；
- 远程：github.com/ccqin/CCSystemToolkit（master，**公开仓库**）。每次 push 触发 GitHub Actions 自动构建发布（自包含 zip 附到 Releases，tag 规则 v年.月.日.当日序号）。公开仓库注意：提交前不得引入个人路径/账号名/SID 等隐私（历史已有扫描惯例）。
- **用户隐私数据一律存 `%LOCALAPPDATA%\SystemToolkit\`（AppData，仓库目录之外）**：SQLite 库（toolkit.db）、MCP 令牌（mcp-access.json）、站点密码（transfer-sites.json）、卡片背景等——代码里绝不把数据文件写到仓库目录。**数据库里只放非隐私内容**（`settings` 表和各记录表里不放令牌 / 密码 / 密钥）。`.gitignore` 有防御性兜底规则（*.db / mcp-access* / transfer-sites* 等），**提交前跑一遍确认**：
  ```bash
  git status --short   # 不应出现任何 .db/.sqlite/本地 json
  grep -rniE "ccqin|C:\Users\|S-1-5-21-" --include="*.cs" --include="*.axaml" src/ tools/ | grep -v "obj\|bin"   # 源码无个人路径（obj/ 里 NuGet 生成的除外，已被忽略）
  ```

## 已知坑（历史教训，别再踩）

1. Fluent 按钮模板背景不参与命中测试 → 透明兜底层（见宿主机制节）；
2. Avalonia 12：`ColorPicker` 独立包 + 选中属性叫 `Color`；剪贴板 `SetTextAsync` 在 `Avalonia.Input.Platform` 命名空间（扩展方法）；`FileSystemRights.None` 不存在（用 default）；ListBox 无 HorizontalContentAlignment；
3. `System.IO.FileSystem.AccessControl` NuGet 最高 6.0.0（AI 常记错成 8.x）——.NET 6+ ACL API 其实内置，**根本不用加包**；
4. SendARP/注册表命令解析：无引号但含空格的路径（`E:\Program Files (x86)\...`）必须逐段累积验证存在性；
5. Windows 加固系统可能锁死 TaskCache 注册表/Tasks 目录 → 计划任务走 COM（TaskScheduler NuGet）；
6. ETW 内核会话必须管理员；非管理员要给出明确引导（以管理员重启按钮）。
7. **`SerialPort.DataReceived` 事件不可靠**（com0com 虚拟串口实测触发丢失：应答字节到达驱动缓冲后事件不上报）→ 串口等待/读取一律"事件 + 主动轮询驱动缓冲"双路径；读驱动缓冲只请求 `min(BytesToRead, buf)` 可用字节数（**不要请求大缓冲**，Read 会等凑满 count 直到超时）。
8. **串口打开必须 `DtrEnable=true, RtsEnable=true`**：.NET SerialPort 默认两者全关，而 Xshell/串口助手默认拉有效——嵌入式调试串口（SylixOS 板子实测）使能/复位脚接在 DTR/RTS 上时，信号无效设备**完全不收发**（Xshell 通、自家工具零字节往返的字面案例）。
9. PowerShell `SendKeys` 发中文进 UIA 定位的输入框不可靠（焦点不在目标框时内容丢失）→ 自动化填值用 UIA ValuePattern/`set`，不要 SendKeys。
10. PowerShell 5.1 读 **UTF-8 无 BOM** 的 .ps1 中文会乱码 → 临时脚本输出用英文，或存 UTF-8 **带 BOM**。
11. `dotnet sln add` 在本仓库嵌套解决方案文件夹（src/Tools/...）下会报"解决方案文件夹 src 已包含 Toolkit.Shell.csproj"而**静默失败** → 新项目手动编辑 sln（Project 条目 + ProjectConfigurationPlatforms 12 行 + NestedProjects 3 行，按现有格式抄 GUID）。
12. **System.Text.Json 写读必须用同一套 JsonSerializerOptions**：站点存储写入带 `JsonStringEnumConverter`（枚举成字符串）、读取忘了传选项 → 反序列化抛异常被 catch 吞掉 → 启动后列表为空 → 用户再保存一次就把旧文件**覆盖成只剩新数据**（"配置丢失"的完整链条，transfer-sites.json 实测）。读文件失败一律先把原文件备份成 `.bad.bak` 再从空开始，写盘失败必须抛出让 UI 看见（不许静默吞）。
13. **GitLab 拉取镜像（pull mirroring）是付费功能**：`ee/app/models/ee/project.rb` 的 `mirror` 要求 `repository_mirrors` 许可；免费版 `PUT /projects/:id {mirror:true}` 会被 `filter_attributes_using_license!` **静默丢弃、不报错**（响应里 `mirror` 仍是 false）。要让免费版 GitLab 跟上 GitHub 只能客户端自己推（仓库同步的「本机中转」）。独立的镜像接口 `PUT/POST/GET /projects/:id/mirror/pull` 是 17.6 才有的，更早的版本只能改 `import_url`。
14. **重建 ComboBox 的 ItemsSource 会把 SelectedItem 回写成 null**：`ObservableCollection.Clear()` 的瞬间 TwoWay 绑定把 VM 的选中项清空。「重建后保持原选中」的逻辑若只按 Id 比较，会被这个 null 打断（实测表现为丢选中项 + 把列表数据重拉一遍 + 勾选被重置）。仓库同步用 `_rebuildingSites` 标志在重建期间忽略 `OnXxxChanged`，重建完再赋值。
15. Avalonia 12.1 里 `TextBox.Watermark` 已过时（编译警告 AVLN5001），新代码一律用 `PlaceholderText`。`ComboBox` 不给 `ItemTemplate` 时会把绑定对象显示成类名。
16. **uia 操作 Avalonia 的几个事实**：模态弹窗（ShowDialog）不是独立的 UIA 顶层窗口——`--title` 找不到，要在主窗口树里按 AutomationId 找（弹窗打开期间主窗口控件全部显示为 disabled 属正常）；`DataGridRow` 没有 SelectionItemPattern（只有 ScrollItem），`--mode select` 选不了行 → 需要自动化的表格给每行放一个可 Invoke 的「选择」按钮（仓库同步：`btn-selrow`）；ComboBox 选项 `expand` 后 `select --name … --any-window`；**工作站锁定时**（`logonui` 在跑、`OpenInputDesktop` 拒绝访问）`--real` / `keys` / `menu` 全部无效，只能走 Invoke / Value / Toggle / Expand（截图不受影响）。
17. git 在 Windows 上把对象文件设成只读：`Directory.Delete(recursive: true)` 删裸仓库会抛 UnauthorizedAccessException → 先逐个 `File.SetAttributes(file, FileAttributes.Normal)`（见 `GitMirrorSiteStore.DeleteTree`）。
18. **把项目页面地址当成 GitLab 站点地址**（`https://gitlab.com/组/项目`）时请求打到网页路由：302 到 `/users/sign_in`，再被 Cloudflare 的人机验证页回 **403 HTML**（"Just a moment…"）。旧提示一律归咎于"令牌范围不足"，方向完全错了。教训：① GitLab 接口的响应一定是 JSON，错误提示先判断响应是不是 GitLab 给的，不是就别往令牌权限上引；② 请求被重定向到别的页面（尤其登录页）时把最终地址说清楚；③ SaaS 版（gitlab.com / jihulab.com）的站点地址带路径一律当场拦下；④ 排查用户报的 403 先看现场——程序开着时用 uia 只读导出弹窗文本就能拿到原始输入与报错（令牌值不要输出）。
19. **GitLab 精细权限令牌**（fine-grained token，18.10 引入，`glpat-` 开头 62 位）：只认创建时勾选的资源与权限，缺权限回 `403 {"error":"insufficient_granular_scope","error_description":"Access denied: This operation requires a fine-grained personal access token with the following user permissions: [User: Read]."}`。`error_description` 就是答案——早先的客户端只取了 `error` 字段，把它丢了。各接口所需权限见官方「Fine-grained permissions for REST API / for Git and other operations」（仓库同步要 Project: Read、Code: Push，建议再加 Code: Download；`/user` 要 User: Read，可选，只用于显示，它在令牌页的「全局权限 → System Access」下而不是「用户权限」里）。经典令牌的创建入口：Personal access tokens 页「Generate token」下拉里的 **Legacy token**。令牌自检 `/personal_access_tokens/self` 对精细令牌返回 `granular: true` + `granular_scopes[{access, permissions}]`，`scopes` 为空。
20. **裸仓库缓存里做 Git LFS**：不带引用的 `git lfs fetch origin` 什么都不取，必须逐个给提交；缓存里没配远程，用 `-c remote.origin.url=<上游>` 临时指给 git-lfs（凭据不落盘）；地址必须带协议（`file://`、相对路径会报 `missing protocol`）；LFS 对象要在 git push 之前推到目标，否则目标上的指针指向不存在的对象。
21. **git 命令不读 Windows 系统代理**：Clash 等的「系统代理」开关只影响浏览器和 .NET 程序，git 直连 github.com 时通时断（`Connection was reset`）。涉及 github.com 的 git 命令要显式带 `-c http.https://github.com.proxy=<代理>`（每次现读注册表 ProxyEnable / ProxyServer——用户会在程序运行期间开关代理）。注意 `Failed to connect to 127.0.0.1 port 7890 …` 是系统代理开着但代理软件没开，提示改成直连。
22. **GitLab 精细令牌的 `Code: Read` 不等于 `Code: Download`**：git 的 `ls-remote` / `fetch` 要 Download，`push` 只要 Push（GitLab.com 实测）。只给了 Push 的令牌照样能同步：`git push --dry-run --porcelain` 逐个引用回 `=`/` `/`*`/`!`，不改动仓库；代价是看不见 GitLab 上多出来的分支、分叉的独有提交数未知、强推拿不到旧提交做 `--force-with-lease`。写测试替身时：git 的 `ext::` 传输默认禁用（`transport 'ext' not allowed`，需 `protocol.ext.allow=always`），传给替身的第一个参数是 `upload-pack` / `receive-pack`（不带 `git-` 前缀，按结尾匹配）。另：`FirstOrDefault(...)` 返回的值元组用 `is { Reason: var x }` 判断——属性模式对 default 元组同样成立，会把"没找到"当成找到了，要用列表 + `Count`。
23. **只做显示用的接口不能拦住连接测试**：`/user`（User: Read）、`/version`（Metadata: Read）、`/personal_access_tokens/self`（Personal Access Token: Read）精细令牌默认都不带，各自的 403 都要容忍。曾因 `/version` 只容忍 404 而让用户「还是不行」，而报错里根本看不出是版本号的事。反过来的坑：**被容忍的 403 不能在成功提示里写成"缺少 xxx"的警告**——曾把「当前用户读不到（令牌缺 User: Read，不影响同步）」显示成橙色警告，用户照着补了权限后回来问「怎么还提示我缺少 user-read」。只做显示的信息拿不到就不提；可以更好的（缺 Code: Download）措辞用「可选」；连接成功一律绿色。列权限时必需的排前面、可不给的排最后。
24. **上游删库只剩说明文件时，快进同步照样推**：它技术上就是普通快进（旧提交是新提交的祖先），GitLab 项目里的文件会全部消失（历史里的旧提交还在）。"破坏性"不等于"非快进"——要按文件变化判断：`git diff --name-status -M`（必须带改名识别，`--no-renames` 会把整目录搬家算成全删）算删除比例，`git ls-tree -r` 算前后文件数，疑似清库就归到确认步。这类结论要进摘要（行状态、记录、状态行都只显示摘要），不能只藏在明细里。
25. **测试要走界面用的那个入口**：导出文件只需要本地缓存，最初却在界面入口里复用了 `RelaySyncService` 的构造（它要求项目有 GitLab 克隆地址）——测试台直接调 `RelaySyncService.ExportAsync` 全过，界面一点就报"项目没有可用的 HTTP 克隆地址"。入口收敛成一个不依赖多余参数的类（`TreeExport.ExportAsync(缓存目录, 提交, 目标目录…)`），界面与测试都调它。凡是"界面入口 + 包一层"的写法，都要有一条测试从界面入口的等价路径打进去。
26. **"刚读过、先沿用"的缓存要盯住它依赖的东西**：`UpstreamSnapshots` 只存上游的引用清单，对象在本机缓存里；而任务一开始就会把缓存目录建出来——等任务中段再查"缓存在不在"永远是在，结果清理缓存后拿着旧清单配一个空仓库（被"数连接次数"的测试抓到：清理后本该重新连上游却没连）。缓存是否有效要在动手之前先记下，并且清理依赖物时显式作废（`ClearCache()` → `UpstreamSnapshots.Clear()`）。另外，每次任务对 GitHub 的往返都是秒级（经代理：列引用约 1.7 秒、只协商的 fetch 约 2.5 秒），`ls-remote` + `fetch` 两次往返能合成一次 `fetch`（取完从本地 `for-each-ref` 读）——写网络流程时先用 `time` 量一遍各步。
27. **恢复保存的设置之前，不能让任何变化触发保存**：串口参数"重启后丢了"——界面模型构造时「刷新串口列表」会顺手选中第一个串口，这个变化触发保存；此时保存的参数还没恢复，写回去的是默认值，把设置表里的真值覆盖了，随后的"恢复"读到的就只剩默认值。回归测试必须覆盖「改 → 再构造一个（模拟重启）→ 核对值和设置表都没被覆盖」，只测"能存能读"抓不到这个。
28. **Avalonia `Window.Position` 不可靠，窗口关闭后句柄就没了**：`WindowStartupLocation=CenterScreen` 显示之后 `Position` 仍是 (0,0)，拿它存"上次窗口位置"重启就跑到左上角；而 `OnClosed` 那一刻 `TryGetPlatformHandle()` 已经取不到句柄。做法：`OnOpened` 之后用 `GetWindowRect(TryGetPlatformHandle().Handle)` 记外框位置（存和取必须是同一个点：客户区左上角和外框差一圈边框，混用会每次重启漂移 16 像素），关闭时用之前记下的；关闭之后系统还会补发一次 `Deactivated`，用 `_closed` 挡掉。`Window` 没有 `OnDeactivated` 可重写，挂 `Deactivated` 事件。
29. **单文件测试程序（`dotnet run --file`）默认关闭反射式序列化**：产品代码里的 `JsonSerializer` 在它里面全抛 `Reflection-based serialization has been disabled`——加 `#:property JsonSerializerIsReflectionEnabledByDefault=true`。`#:project` 指向带 ProjectReference 的工程时会报 "Could not find project"，改成建一个普通控制台工程引用目标工程。界面模型的保存 / 恢复逻辑**可以在没有界面的控制台里直接构造 VM 来测**（`SerialMcpViewModel` 只需要一个 `IToolHost` 桩）。这类测试写的是本机真实的 `toolkit.db`（库位置是固定的），用完要把自己写的键删掉。
30. **Restart Manager 查不了"整个卷"**：`RmRegisterResources` 只接受文件路径，注册 `C:\` 这种卷根直接返回错误 5。安全弹出的旧版把它翻译成"需要管理员重启"——提权后同样失败。查"谁在占用卷 / U 盘"只能走系统句柄表（Process Explorer / handle.exe 的做法）。老教训的又一次：报错先确认根因，别把一切错误 5 都往权限上引（同第 18 条"别往令牌权限上引"）。先用探针实测再选型：本机一条探针就把"注册文件能查到、注册卷根报错 5"钉死了。
31. **`NtQueryObject(ObjectNameInformation)` 会永久挂住，访问掩码过滤挡不住**：实测 30 万项句柄表里有 1 个句柄（`GetFileType` 是磁盘型、访问掩码 0x00100081 很普通）让查询永不返回，`NtQueryInformationFile(FileNameInformation)` 同样挂。做法：扫描放工作线程，看门狗发现 2 秒没推进就放弃这个线程、从下一个句柄接着扫（被放弃的线程留在内核里等死，用后台线程；带代号让旧线程醒来后自己退出）。"只查磁盘型句柄"的过滤只能少碰管道，不能防挂。
32. **写 P/Invoke 前先 grep 本机 SDK 头文件核对**（`C:\Program Files (x86)\Windows Kits\10\Include\<版本>\um|shared`）：`CM_DRP_CAPABILITIES` 是 0x10（旧代码凭记忆写成 0x15）、`CR_REMOVE_VETOED` 是 0x17（不是 0x33）、`IOCTL_STORAGE_EJECT_MEDIA` 是 0x2D4808。安全弹出实测出的几条：`SP_DEVICE_INTERFACE_DETAIL_DATA.cbSize` 在 x64 上必须是 **8**（C 的 sizeof 含尾部填充，网上常见的 6 报 1784）；`IOCTL_STORAGE_QUERY_PROPERTY` 的输入缓冲要给满 **12 字节**（`STORAGE_PROPERTY_QUERY`，只给 8 字节报 24）；非管理员打不开磁盘接口的读权限（内置盘、USB 盘都报 5），描述符 / 磁盘号 / 热插拔信息在 0 权限句柄上就能查，但 `IOCTL_DISK_GET_DRIVE_GEOMETRY_EX` 被拒、不带 EX 的 `IOCTL_DISK_GET_DRIVE_GEOMETRY` 可以；`GetTokenInformation` 在 advapi32.dll 不在 kernel32。SDK 里没有 `DEVPKEY_Device_BusType`（只有 BusTypeGuid）。
33. **弹出成功 ≠ 设备节点消失**：`CM_Request_Device_Eject` 返回 `CR_SUCCESS` 后，读卡器 / U 盘的节点会带着 `CM_PROB_HELD_FOR_EJECT (0x2F)` 留在设备树里直到物理拔掉（磁盘接口会消失，所以列表里看不到它了）。"节点找不到，或问题码是 HELD_FOR_EJECT / PHANTOM / DEVICE_NOT_THERE"才算弹好。弹出被拒时最常见的是 veto 类型 6（PNP_VetoDevice）+ 名字 `STORAGE\Volume\{…}`——是卷 / 文件系统拒绝（上面还有没关的句柄），不是"设备固件不支持"；可移动磁盘（快速移除型）开着目录句柄也能一次弹成功，NTFS 移动硬盘会拒绝。vetoName 尾巴上可能带乱码，只取开头的可打印 ASCII。
34. **强制关闭别人进程的句柄之前必须核对**：从扫描到操作之间，对方可能已经关掉旧句柄并把同一个句柄值分给了别的东西（实测第一次弹出被拒的过程中 Everything 和资源管理器都换了句柄）——`DUPLICATE_CLOSE_SOURCE` 之前先复制一份查名字，仍指向目标设备才关，否则跳过。另外测试子进程要真的碰句柄：.NET `FileStream.ReadByte` 走内部读缓冲不触系统调用，句柄被关了也不报错，要用 `SetLength` / `Length` 这类真调用。
35. **NT 设备名不能缓存**：同一个读卡器重新枚举后 `\Device\HarddiskVolumeN` 的 N 会变（实测前后两次差了 3 号），每次扫描现查 `QueryDosDevice`；匹配按 `\` 分边界（`HarddiskVolume1` 不能误配 `HarddiskVolume10`）。
36. **计算属性的绑定要手动通知**：`HasPending => PendingText.Length > 0` 这种计算属性，`[ObservableProperty]` 只通知 `PendingText` 本身，绑了 `HasPending` 的 `IsVisible` 不刷新（无界面测试里断言 `HasPending == true` 过了，截图上确认条却没出现）——加 `[NotifyPropertyChangedFor(nameof(HasPending))]`。**用户在用电脑、或没有真机设备时，用 Avalonia.Headless 渲染视图截图看布局**（不弹窗口不抢前台）：`UseHeadless(new() { UseHeadlessDrawing = false }).UseSkia()` + `CaptureRenderedFrame()` 出 PNG；主题用 `FluentTheme`，宿主 `App.axaml` 的全局样式（card / mono / sectionTitle）引用不到要在测试台里复刻；VM 留 `protected virtual` 的扫描入口（枚举设备 / 查占用），测试台子类覆写后注入假设备、假占用就能渲染出有数据的状态。`DispatcherTimer` 要 `Dispatcher.UIThread.MainLoop` 才会跑，场景用定时器按时间推进。
37. **表格里放链接按钮踩的两处**（仓库同步的「上游地址」列，无界面渲染截图才看出来——编译通过、uia 能 Invoke，但格子里是空的）：① 文字放进 `Button.ContentTemplate` 而 `Content` 没有值 → 模板里的绑定找的是 `Content`（null），文字全空；要继承行数据上下文就把 `TextBlock` 直接当 `Button.Content`。② 悬停下划线的样式选择器写成 `Button:pointerover /template/ ContentPresenter#PART_ContentPresenter TextBlock`（模板匹配后再接后代）匹配不到，去掉 `/template/ …` 写成 `Button:pointerover TextBlock` 才生效（按钮确实带着 `:pointerover`、呈现器名字也对，就是选择器不中）。**用户在用电脑时，把真实视图放进 Avalonia.Headless 窗口里渲染截图是检查样式的可行办法**（仓库外的 `harness-render`：引用工具的 Ui 工程 + `StyleInclude` 引 Fluent 与 DataGrid 两套主题，`Dispatcher.UIThread.MainLoop` 驱动，`MouseMove` 能触发 `:pointerover`；注意 VM 构造会按已保存的站点做一次只读的项目检索，别在无界面里点会开浏览器的按钮）。
