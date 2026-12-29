# Aetherfolio · 以太手札（AF）

Aetherfolio 是一款面向《最终幻想 XIV》国服的 Dalamud 个人游戏助手。

项目源于开发者日常游戏中的实际需求。AF 将游戏资料与角色数据、个人规则和资源规划结合起来，让物品查找、库存整理、制作备料及其他日常事务能够更方便地在游戏内完成。

## 主要功能

### 物品资料与检索

在游戏内通过名称、拼音、ID 等方式查找物品，查看物品属性、已知获取途径、NPC 购买与兑换信息、关联配方及外部资料。

### 持有物品与个人标记

查询背包、兵装库、鞍囊、雇员等位置的物品数量与分布，区分品质、持有记录和在售记录。支持个人标签、批量标记和保存筛选条件，方便管理长期保留的物品及各类游戏资源。

### 物品栏优化

结合物品用途、保留数量、个人保护规则及制作需求，分析库存中的分散堆叠、占格和潜在整理空间。支持合堆、减量、分仓整理方案的试算，并在有资料依据时参考物品的补回成本。

装备实例及收藏柜收录信息也可用于辅助核对和整理装备。

### 配方检索与制作清单

支持按配方及首次制作记录进行检索和筛选，便于补全首次制作记录、批量制作同系列装备或创建其他制作清单。

根据制作目标、配方产量及现有材料计算制作需求与缺口，支持预览材料提取清单和导出 Artisan 制作清单。

### 雇员与资源

查看雇员库存、在售情况，以及探险任务的条件与资源信息。支持规划取物清单，并由玩家明确发起雇员库存刷新和材料提取操作。

### 采集图鉴与成就检索

查询采集物品的地点、节点及时段等资料，检索成就、关联奖励和已读取的进度信息，并支持导出成就筛选结果。

## 快速访问

除主工作台外，AF 还提供独立物品检索、持有检索、物品详情等窗口，并支持按需开启游戏内物品提示、右键菜单及悬浮入口。

| 命令 | 用途 |
| --- | --- |
| `/af` | 打开主工作台 |
| `/afitem [查询内容]` | 打开物品检索 |
| `/afsearch [查询内容]` | 打开持有物品检索 |
| `/af help` | 查看主命令帮助 |

## 安装与更新（国服）

1. 打开 Dalamud 设置，将以下地址添加到自定义插件仓库列表并保存。如果已添加 [Plumrain 国服仓库](https://github.com/plumrain-io/dalamud-repo)，可跳过此步。

   ```text
   https://repo.plumrain.io/dalamud/cn/pluginmaster.json
   ```

2. 打开插件安装器，搜索 `Aetherfolio` 或 `以太手札`，点击安装。
3. 安装后，在游戏聊天框输入 `/af` 打开主工作台。

后续可直接在插件安装器中更新。各版本的更新说明和安装包见 [GitHub Releases](https://github.com/plumrain-io/Aetherfolio/releases)。

## 使用说明

- 库存与角色进度依赖游戏实际可读取的信息，注意区分历史快照、估算结果及尚未采集的信息。
- 整理与备料方案用于分析和试算。雇员取物等主动操作需由玩家明确发起。
- AF 支持 Artisan 清单导出，并在雇员主动操作时检查 Artisan 和 AutoRetainer 的忙碌状态；两者均不是安装 AF 的前提。

## 开发者快速开始

下面是新检出仓库时的最小流程；完整的依赖、宿主选择、候选包和发版说明见[本地构建与验证](BUILDING.md)。

1. 在 Windows x64 环境准备 Git、PowerShell 7.4+、[global.json](global.json) 指定的 .NET SDK，以及与当前构建配置匹配的 Dalamud 宿主目录。
2. 初始化仓库锁定的数据子模块：

   ```powershell
   git submodule update --init --depth 1 -- external/pinyin-data external/teamcraft-data external/gathering-node-data
   ```

3. 在仓库根目录运行构建、格式检查和四套回归测试：

   ```powershell
   .\scripts\build.ps1
   ```

   如果存在多套 Dalamud 环境，可显式传入 `-DalamudHome <目录>`；也可以设置 `AETHERFOLIO_DALAMUD_HOME`。
4. 需要在开发宿主中试载入时，再显式使用：

   ```powershell
   .\scripts\build.ps1 -Deploy
   ```

   这会把插件文件复制到仓库根目录的 `.local/dev-plugin/`。该目录是本地开发暂存区，已被 Git 忽略；只有在 Dalamud 的开发插件位置配置为此目录时，更新主程序集才可能触发宿主重载。脚本不会修改宿主配置，也不会自动执行游戏内验证。

日常改动不需要手动复制 `bin/`、`obj/` 或 `.local/` 内容，也不应提交这些目录。发布候选包使用 `scripts/release/` 下的流程，不属于日常开发部署；请按 [BUILDING.md](BUILDING.md) 的候选包和发版章节操作。

常用脚本的职责如下：

| 脚本 | 用途 | 日常是否需要 |
| --- | --- | --- |
| [`scripts/build.ps1`](scripts/build.ps1) | 构建、格式检查、回归测试；可选 `-Deploy` 复制到本地开发插件目录 | 是 |
| [`scripts/release/prepare.ps1`](scripts/release/prepare.ps1) | 按国服构建配置准备候选包所需的宿主输入 | 仅候选包/发版 |
| [`scripts/release/cli.mjs`](scripts/release/cli.mjs) | 候选包构建、预检和发布流程入口 | 仅候选包/发版 |
| [`scripts/update-vendor-location-references.ps1`](scripts/update-vendor-location-references.ps1) | 维护商店 NPC 坐标引用 | 否；仅在数据版本维护时使用 |

## 公开文档

公开文档只描述玩家可使用的能力、设计目的、数据边界、来源归属和可复验的开发流程；一次性的扫描输出、分诊台账、部署记录和本机环境信息不放在这里。

### 功能与使用

| 主题 | 说明 |
| --- | --- |
| [功能概览与边界](docs/resource-features.md) | 当前能力、可确认范围和非目标 |
| [库存与物品检索](docs/inventory-search.md) · [物品信息](docs/item-information.md) · [物品栏优化](docs/inventory-optimization.md) | 搜索语法、来源证据、详情和人工整理 |
| [雇员库存](docs/retainer-inventory.md) · [鞍囊](docs/saddlebag-inventory.md) · [成就](docs/achievements.md) · [笔记入口](docs/notebook-navigation.md) | 数据采集范围、状态与玩家触发动作 |
| [快捷指令](docs/commands.md) | 使用入口、命令前缀和可用子命令 |

### 设计与开发

| 主题 | 说明 |
| --- | --- |
| [架构与数据边界](docs/architecture.md) · [数据来源与许可](docs/data-sources.md) · [静态索引](docs/static-game-index.md) | 设计原则、公共数据和持久化边界 |
| [UI 信息架构](docs/ui-information-architecture.md) · [公共组件](docs/ui-components.md) · [视图恢复](docs/view-state.md) | 页面布局、筛选、输入和状态所有权 |
| [可选开发接口](docs/developer-api.md) · [质量与追踪](docs/quality-and-trace.md) | 本地开发接口、异常边界、诊断脱敏和恢复语义 |
| [测试与验证](docs/testing-and-verification.md) · [源码目录](docs/source-layout.md) | 本地/CI 可复验流程与目录约定 |

## 开发与反馈

- [项目仓库](https://github.com/plumrain-io/Aetherfolio) · [更新记录](CHANGELOG.md)
- [本地构建与验证](BUILDING.md)
- [第三方数据与归属](THIRD-PARTY-NOTICES.md)
- [问题反馈](https://github.com/plumrain-io/Aetherfolio/issues)

反馈问题时，请对角色数据、个人配置及库存导出等信息进行脱敏，勿提交凭据。

## 许可证

Aetherfolio 项目代码采用 [MIT License](LICENSE)。第三方数据与资源的来源及许可证见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

本项目为非官方插件，与 Square Enix 或 Dalamud 官方无关。
