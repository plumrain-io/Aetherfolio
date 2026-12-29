# Windows 本地构建与验证

这是开发者构建说明，不是插件安装或发布指南。请在仓库根目录使用 Windows x64、PowerShell 7.4+（pwsh 在 PATH 中）与 Git。

## 准备依赖

1. 安装 [global.json](global.json) 指定的 Windows x64 .NET SDK（当前为 `10.0.402`，禁止版本滚动，仅安装运行时不够）。脚本优先使用 `AETHERFOLIO_DOTNET_ROOT` 指向的 SDK 根目录，其次为工作区内可选的 `.local/dotnet-win-x64`，再查系统安装。`NuGet.Config` 清空了包源，宿主程序集不从 NuGet 还原。
2. 准备与 [国服构建配置](scripts/release/cn.json) API 级别匹配的国服 Dalamud 目录。需有 `Dalamud.dll`、`Dalamud.Bindings.ImGui.dll`、`Lumina.dll`、`Lumina.Excel.dll`、`FFXIVClientStructs.dll`、`InteropGenerator.Runtime.dll`。原生测试也使用同套环境的 `HexaGen.Runtime.dll` 和 `cimgui.dll`。不要将宿主文件提交到仓库。
3. 三项数据依赖及其许可见 [第三方说明](THIRD-PARTY-NOTICES.md)。从**已记录子模块版本的 Git 提交**检出后，在根目录执行：

```powershell
git submodule update --init --depth 1 -- external/pinyin-data external/teamcraft-data external/gathering-node-data
git submodule status
```

只用父仓锁定的提交，不要用 `--remote` 追踪上游最新分支，也不需要递归检出其他依赖。浅克隆限制历史深度，不限制单个版本的文件体积，特别是 Teamcraft。仅下载父仓源码压缩包不包含子模块内容。若网络或上游限制浅取固定提交，需取得相同提交再构建，不能用空文件代替。

常规构建只读取三个子模块的根 `LICENSE`，以及 `pinyin.txt`、`libs/data/src/lib/json/item-patch.json`、`libs/data/src/lib/json/patch-names.json`、`GatherBuddy/CustomInfo/world_locations.json`（分别位于对应子模块）。商店 NPC 坐标已随源码提供。`scripts/update-vendor-location-references.ps1` 仅用于维护时重新生成坐标，需要固定版本中的额外 Teamcraft 数据，不是日常构建步骤。

## 推荐验证入口

```powershell
# 已设置 AETHERFOLIO_DALAMUD_HOME 时直接使用；也可以显式传入 -DalamudHome。
.\scripts\build.ps1
```

脚本未收到路径时会在当前用户的 XIVLauncherCN Hooks 中查找匹配 API 的目录。存在多套环境时，建议明确指定。脚本以 Release 构建插件，再依次运行 Core、Boundary、DeveloperApi 和 Native 四个可执行测试项目。Native 会先核对本次宿主与实际复制到测试输出的八个文件，再以 `--no-build` 运行。只运行 `dotnet test` 不能替代这四套回归。DeveloperApi 测试使用本机回环地址。

如要单独检查整套解决方案的还原与编译，先保证 `dotnet` 指向上述 SDK，且已设置 `AETHERFOLIO_DALAMUD_HOME`：

```powershell
$dk = $env:AETHERFOLIO_DALAMUD_HOME
dotnet --version
dotnet restore Aetherfolio.slnx --configfile NuGet.Config --no-http-cache --force "-p:DalamudHome=$dk"
dotnet build Aetherfolio.slnx -c Release --no-restore "-p:DalamudHome=$dk" --disable-build-servers
.\scripts\build.ps1 -DalamudHome $dk
```

## C# 格式检查

构建与回归通过后，脚本执行只读的 `.editorconfig` 空白格式检查；CI 也会对整个解决方案执行同一检查：

```powershell
$env:DalamudHome = $env:AETHERFOLIO_DALAMUD_HOME
dotnet format whitespace Aetherfolio.slnx --verify-no-changes --no-restore
```

若格式检查失败，它只报告差异，不会改写源码。确认工作区来源后，可由开发者显式运行 `dotnet format whitespace Aetherfolio.slnx --no-restore` 进行全量空白格式化，再执行只读验证。该命令只处理空白格式，不应用额外的代码自动修复，也不改动第三方、生成代码或构建产物。详细验证边界见 [`docs/testing-and-verification.md`](docs/testing-and-verification.md)。

## 产物边界

插件输出位于 `src/Aetherfolio/bin/Release/net10.0-windows7.0/`。保留主程序集、Core、依赖描述、清单、图标、项目许可证、第三方说明和 `licenses/`。不要把测试目录、宿主 DLL、个人配置、库存导出或整个构建目录当作分发包。Release 构建默认将仓库内调试路径映射至 `/_/`。

普通验证不传 `-Deploy`。该选项会写入仓库根目录的 `.local/dev-plugin/` 本地开发暂存目录（已由 Git 忽略）；若将 Dalamud 的开发插件位置配置到此处，更新主程序集可能触发重新加载。脚本不会修改该配置，也不生成正式安装 ZIP；本地回归不验证游戏内操作、客户端兼容性或插件安装。

## 国服候选包

版本只改 [项目文件](src/Aetherfolio/Aetherfolio.csproj) 内的三段数字 Version。发版前把 [更新记录](CHANGELOG.md) 整理成唯一的 `## [主.次.修订]` 章节。产品文案和加载设置维护在[源清单](src/Aetherfolio/Aetherfolio.json)，不要填写程序集名、版本和 API。普通构建使用 PowerShell 从实际 DLL 和宿主配置生成输出清单；发布再从 ZIP 读回验证。上游正常换版无需修改源码。API 变化、依赖缺失、结构或测试不兼容均应停下排查，不能只改 API 数字。

安装 Node.js 24（CI 使用 24.11.1）、7-Zip（7z.exe 在 PATH）并准备好上面的数据输入。以下命令在全新检出中运行，不需要 GitHub 写权限；输出目录必须不存在。

```powershell
# 也可跳过准备步骤，直接将 $dk 指向一套完整的本地 SDK（仅本地验证）。
$dk = Join-Path $env:TEMP ("af-sdk-" + [guid]::NewGuid())
./scripts/release/prepare.ps1 -Destination $dk
node scripts/release/cli.mjs build $dk artifacts/candidate
$env:AF_BUNDLE = 'artifacts/candidate'
node --test scripts/release/sdk.test.mjs scripts/release/release.test.mjs
```

[prepare.ps1](scripts/release/prepare.ps1) 读取 [cn.json](scripts/release/cn.json) 的默认来源及目标 API；不在配置中维护版本、Tag 或摘要。手动运行 Validate CN 可以选择来源、历史版本和原始 SHA-256，仅作验证。Release CN 复用同一入口，仅默认来源可以发布。

- `soil`（默认）：从 [稳定 Release](https://github.com/Dalamud-DailyRoutines/Dalamud/releases/latest) 唯一选择已上传的 `latest.7z`，核实实际地址、大小和 SHA-256。没有上游摘要时按资产 ID 下载，不单独信任缓存。
- `ottercorp`（按需）：`-Provider ottercorp`。先解析 [main](https://github.com/ottercorp/dalamud-distrib/tree/main)，再按同一提交读取 version 和 latest.7z；验证归档 Git blob ID，另外记录实际 SHA-256。两条来源可单独验证，不能据此推断一份 ZIP 已能在两种宿主中运行。
- 默认一次完成。CI 先 `-Mode resolve` 写入目标目录旁的 `.plan.json`，再按来源和实际资产标识、摘要生成的精确键恢复 `.cache/af-sdk` 下的归档，`-Mode prepare` 只消费这次计划。命中也重新验内容，不回退旧版。损坏时排查并清除该键后重试。每次使用新目标目录；只解出根目录 DLL，`af-sdk.json` 记录本次快照，构建前后复核。CI 在全新父仓检出时另传 `-FetchData`，按三个 gitlink 和指定换行方式稀疏检出七项输入；已初始化子模块不要传。
- 未准备过的本地目录仅按实际文件、API 和测试结果生成本地验证记录，不套用默认来源。旧版游戏读取器仍可能因 FFCS 或结构变化导致用例失败；这类失败不会被跳过。

复现历史包使用原提交、原发行的 `build.json` 和新目录。Soil 的 `-Revision` 是稳定 Tag，OtterCorp 是完整分发提交 SHA。指定 `-ExpectedSha256` 可防止同名资产发生变化；`-Archive` 可改用本地归档，仍要解析指定版本并校验，不保证已删除的上游可恢复。

```powershell
$hostRecord = (Get-Content ./build.json -Raw | ConvertFrom-Json).host
$revision = if ($hostRecord.plan.provider -eq 'soil') { $hostRecord.plan.tag } else { $hostRecord.plan.commit }
$dk = Join-Path $env:TEMP ("af-replay-" + [guid]::NewGuid())
./scripts/release/prepare.ps1 -Destination $dk -Provider $hostRecord.plan.provider -Revision $revision -ExpectedSha256 $hostRecord.archiveSha256
```

产物为 latest.zip、latest.zip.sha256、build.json；后两者是核验材料，不是安装文件。build.json 记录宿主来源、实际版本、归档及文件摘要；独立同步只核对历史发行提交和已发布资产，不解析新的宿主。本地非 Actions 构建不声明发布提交，不能拿来冒充正式发版。验证只代表候选包满足工程约束，不代表游戏内兼容性。请先在实际目标宿主确认安装、配置读写、主要页面、卸载和重载。

## 发版与故障恢复

- PR 和 main push 仅执行 Validate CN。可发行候选来自 **main push 的 Validate CN**，或从 main 手动运行 **Release CN**（默认 `publish=false`，`candidate_id` 留空）生成的新预检包。PR、手动 Validate CN（含历史复现）仅供验证。每次生成候选只解析一次宿主、构建一次解决方案，四套测试直接运行其输出。
- 在成功运行的 Summary 下载 `af-<提交 SHA>-<运行尝试序号>`，记下下载链接末尾的 **Artifact ID**（不是 Run ID）。解开外层归档，核对 `build.json` 的 commit、host 和 `Get-FileHash ./latest.zip -Algorithm SHA256` 与 `latest.zip.sha256`，实机验证内层 `latest.zip`。用同一 ID 手动运行 Release CN、保持 `publish=false` 可只预检，不重建。
- 正式发布时在 main 的 Release CN 填入已验的同一 `candidate_id` 并选 `publish=true`。预检和发布按 ID 读取同一不可变产物，核对源码、构建记录和 ZIP，不再解析宿主或编译。缺 ID、产物过期（保留 7 天）、来源运行被重跑后尝试序号不匹配或 main 变化时停止，不自动改用其他包。需要新包时重新验证；禁止直接修改同版资产、移动 Tag 或把草稿写入索引。
- AF 自身使用 GitHub 提供的令牌，仅 publish 作业申请 Contents 写。将只对 plumrain-io/dalamud-repo 有 Contents 读写权限的细粒度令牌配置为 AF 的 Actions Secret `DALAMUD_REPO_TOKEN`，并确认组织批准、有效期和 main 写入规则。正式发布前检查是否已配置，实际权限仍由 GitHub 判断。不要把值放入命令、配置或日志。
- 草稿中断：确认 main 未变且已有文件摘要一致，重试失败作业。公开成功但索引未同步：从当前 main 手动运行 Sync CN repository，输入已公开的稳定 tag，默认 apply=false 预览，核实后用 apply=true 重跑。仅从该版本的公开资产和对应提交读取数据，不构建、不创建 Release。
- 跨仓同步只对已有 public/cn/pluginmaster.json 发出带旧文件 SHA 的单文件更新；冲突时最多三轮重新读取并计算。分发提交说明保留版本、源 SHA 和 ZIP 摘要。同版缺证明、元数据冲突、测试策略、权限或分支保护阻止更新时停止，需人工审查；纠错走有审计的独立变更，不能强推或覆盖同版包。分发提交成功后还要单独核对 GitHub Raw 和自定义域名的版本、下载地址和时间，不能用提交成功代替 Cloudflare 部署结果。
