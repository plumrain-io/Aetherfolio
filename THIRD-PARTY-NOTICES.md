# 第三方数据与归属

[Aetherfolio 的 MIT 许可证](LICENSE) 不替代上游声明。以下数据按固定版本使用；仓库内的 `external/` 路径是相应 Git 子模块，不是运行时插件依赖。发布二进制时请保留 `licenses/` 下的完整许可文本与声明。

## 拼音检索

- [mozillazg/pinyin-data](https://github.com/mozillazg/pinyin-data/tree/9e5e9bdfe8add694300e0cc93a27b803b68377f9)，MIT，Copyright (c) 2016 mozillazg。
- 嵌入 `pinyin.txt`。许可文本：`external/pinyin-data/LICENSE` → `licenses/pinyin-data.LICENSE`。
- 数据集汇集多种来源，包括 Unihan。上游标注的来源及其适用条款不因嵌入而改变。

## 版本标记与商店 NPC 坐标参考

- [ffxiv-teamcraft/ffxiv-teamcraft](https://github.com/ffxiv-teamcraft/ffxiv-teamcraft/tree/f2918cca2b159d05f569e24b5828b5af38444d0a)，MIT，Copyright (c) 2017 Flavien Normand。
- 嵌入 `libs/data/src/lib/json/` 下的 `item-patch.json` 和 `patch-names.json`。`src/Aetherfolio.Core/Resources/vendor-npc-locations.json` 是从同版本的 `npcs.json` 和 `shops-by-npc.json` 提取的 NPC、地图和坐标子集，由 `scripts/update-vendor-location-references.ps1` 维护。
- 许可文本：`external/teamcraft-data/LICENSE` → `licenses/teamcraft-data.LICENSE`。

## 采集点坐标参考

- [FFXIV-CombatReborn/GatherBuddyReborn](https://github.com/FFXIV-CombatReborn/GatherBuddyReborn/tree/5038325beb301bcceb9b1ffbe40b9c973b23ddca)，Apache License 2.0。
- 嵌入未修改的 `GatherBuddy/CustomInfo/world_locations.json`，不包含该插件实现或用户设置。坐标是静态参考，不保证节点当前可采。
- `external/gathering-node-data/LICENSE` 及 数据使用说明 `external/gathering-node-data.NOTICE` 随输出保存在 `licenses/gathering-node-data.LICENSE` 和 `licenses/gathering-node-data.NOTICE`。

## 宿主与名称

Dalamud、Dalamud.Bindings.ImGui、Lumina、Lumina.Excel、FFXIVClientStructs 和 InteropGenerator.Runtime 由宿主环境提供，不作为 AF 的 DLL 分发。测试所需的宿主文件也不属于插件安装包。游戏内容、第三方名称和商标归相应权利人；项目标识不代表相关方的背书。
