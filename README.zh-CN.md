# Waypoint 中文版 · 物品制作器支持国服市集

给 [Waypoint](https://github.com/LocalExile/Waypoint) 的物品制作器（Item crafter）加了一条能力：

**从国服市集 / 编年史复制的中文物品文本，可以直接粘进去。**

原版只认英文，`物品类别: 戒指` 这行会被当成无法识别的字段，下面每一条词缀都匹配不上，整件装备导入失败。

---

## 为什么单独开一个仓库

上游 Waypoint 是 LocalExile 的官方启动器，面向英文客户端。中文导入要带一份 320 万字节的中文词缀目录（20,278 条：物品类别、底材、词缀、词缀描述），并且改动集中在 `ItemImport` 的匹配流程上——那是上游最核心也最敏感的一段代码，直接推上游不现实。

所以这里放的是**完整可编译的 Waypoint 源码**（保留上游 246 条提交历史）+ 一个中文导入提交，以及编好的 `Waypoint.exe`。

上游如果愿意合并，`9bc9beb` 这个提交可以直接摘过去。

---

## 装

**直接用编好的**：下 [Releases](https://github.com/jienile297-lang/waypoint-cn/releases) 里的 `waypoint-cn-*.zip`，解压出 `Waypoint.exe`，替换你现在的 Waypoint。需要 **.NET 10 桌面运行时**（`Microsoft.WindowsDesktop.App 10.x`），没装的话双击会提示。

**自己编**：

```powershell
git clone https://github.com/jienile297-lang/waypoint-cn.git
cd waypoint-cn
dotnet publish src\Waypoint\Waypoint.csproj -c Release -r win-x64 -p:Version=0.0.0-dev
```

`-p:Version=0.0.0-dev` 是为了让内置更新器不去拉官方版覆盖掉这份中文补丁。代价是窗口标题会显示「Waypoint（从源码构建）」，且不会自动检查更新。

---

## 用

1. 在 Waypoint 里打开 **Item crafter**（物品制作器）
2. **Import item**
3. 粘进从市集/编年史复制的中文物品文本

能认的东西：

| | |
|---|---|
| 字段标签 | `物品类别` `稀 有 度` `物品等级` `品 质` `插 槽`，全角冒号也行 |
| 稀有度 | `普通` `魔法` `稀有` `传奇` `圣物` |
| 状态 | `已腐化` `已复制` `已分裂` `已合成` `塑界者物品` 等六种势力 |
| 复制标记 | `（隐式）` `（工艺）` `（附魔）` `（固定）` `（已破裂）` `（灾魇）` |
| 底材 | 中文名，`精良` 前缀会像 `Superior` 一样去掉 |
| 词缀 | 按中文描述匹配，先剥掉客户端的绘制标记（`<DF3>{{12%}}` → `12%`） |

市集文案比客户端旧，有两处会先归一：

- `暴击几率` → `暴击率`、`暴击加成` → `暴击伤害加成`（3.29 客户端改了措辞）
- `出售获得通货`、`非绑定`、`已绑定` 这些页脚行直接跳过

语言判定看**文本本身有没有汉字**，不看 App 设成什么语言——英文 App 里粘中文照样能读，中文 App 里粘英文也一样。

---

## 技术上做了什么

改动 6 个文件，`+20,492 / −247`：

- `src/Waypoint/ItemImport.cs`（+252）— 主体。字段标签表、稀有度/状态/复制标记的中英对照，`Wording()` 措辞归一，`Plain()` 剥绘制标记，`Words()` 按语言取描述，`IndexOf()` 按语言建索引缓存，`FindBase` 支持无空格匹配中文底材。
- `src/Waypoint/CrafterLanguage.cs`（+29）— `Load(catalog, language)` 重载，`BaseNamed()` 按翻译名找底材。
- `src/Waypoint/CrafterCatalog.cs`（+16）— `Text()` 把描述里的 `<DF3>{{...}}` 规整成纯文本。
- `src/Waypoint/ItemCrafterWindow.xaml.cs`（+7）— 剪贴板判定加 `稀 有 度`，否则粘中文时输入框是空的。
- `src/Waypoint/ItemImportWindow.xaml.cs`（+6）— 把当前显示语言的目录传进 `ItemImport.Read`。
- `src/Waypoint/Resources/crafter.zh-CN.jsonl`（+20,429 行）— 中文词缀目录，从 3.29 客户端自己的中文数据导出。

另外加了个 `.gitattributes` 固定 `*.jsonl` 用 LF，防止 Windows 检出时把 CRLF 塞进去。

**依赖**：物品制作器的底材/词缀目录一直是运行时向本机的 `GameServer.Gateway` 要的（`CrafterCatalog.LoadAsync` 跑 `GameServer.Gateway crafter`）。所以这份 Waypoint 仍然需要你本机有 LocalExile。

---

## 没做的

- 没提交 PR 到上游。要提的话 `9bc9beb` 是干净的单独提交。
- 繁中（zh-TW）没做，只有简中。
- 市集文案的措辞对照表目前只有两条，遇到新的不匹配再往里加（`ItemImport.Wording`）。

---

## 许可

上游 Waypoint 是 MIT（`Copyright (c) 2026 Waypoint contributors`），这份衍生同样 MIT，见 [LICENSE](LICENSE)。

`src/Waypoint/Resources/crafter.zh-CN.jsonl` 里的中文词缀文本来自 Path of Exile 客户端的中文数据，版权归 Grinding Gear Games；这里只作为本机运行时的匹配索引使用。
