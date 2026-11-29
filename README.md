# Waypoint CN · item crafter reads the Chinese trade site

A fork of [Waypoint](https://github.com/LocalExile/Waypoint) whose **Item crafter** can import an item copied from the
Chinese client, poedb, or the Chinese trade site.

Upstream only reads English. Paste a Chinese copy and the `物品类别: 戒指` line is not a field it knows, so every
modifier line below it fails to match and the whole item fails to import.

---

## Why a separate repository

Upstream Waypoint is LocalExile's official launcher and is written for the English client. Chinese import needs a
3.2 MB Chinese modifier catalog (20,278 lines: classes, bases, mods and their descriptions) and changes concentrated in
`ItemImport`'s matching loop, which is the most load-bearing code upstream has. Not something to push upstream as it is.

So this holds the **complete, buildable Waypoint source** (upstream's 246 commits kept) with one Chinese-import commit on
top, plus a built `Waypoint.exe`.

If upstream wants it, `9bc9beb` is a clean single commit that can be cherry-picked.

---

## Install

**Prebuilt**: take `waypoint-cn-*.zip` from [Releases](https://github.com/jienile297-lang/waypoint-cn/releases), unpack
`Waypoint.exe`, replace the Waypoint you have. Needs the **.NET 10 desktop runtime**
(`Microsoft.WindowsDesktop.App 10.x`); without it Windows says so when you double-click.

**Build**:

```powershell
git clone https://github.com/jienile297-lang/waypoint-cn.git
cd waypoint-cn
dotnet publish src\Waypoint\Waypoint.csproj -c Release -r win-x64 -p:Version=0.0.0-dev
```

`-p:Version=0.0.0-dev` keeps the built-in updater from replacing this fork with the official build. The cost is a title
bar that reads "Waypoint (built from source)" and no automatic update check.

---

## Use

1. Open **Item crafter** in Waypoint
2. **Import item**
3. Paste the Chinese item text copied from the trade site or poedb

What it reads:

| | |
|---|---|
| Field labels | `物品类别` `稀 有 度` `物品等级` `品 质` `插 槽`, full-width colon included |
| Rarities | `普通` `魔法` `稀有` `传奇` `圣物` |
| States | `已腐化` `已复制` `已分裂` `已合成`, and the six influences (`塑界者物品` …) |
| Copy markers | `（隐式）` `（工艺）` `（附魔）` `（固定）` `（已破裂）` `（灾魇）` |
| Bases | by Chinese name; a `精良` prefix is dropped the way `Superior` is |
| Modifiers | matched against the Chinese descriptions, after the client's drawing markup is stripped (`<DF3>{{12%}}` → `12%`) |

The trade site's wording is older than the client's, so two pairs are normalised first:

- `暴击几率` → `暴击率`, `暴击加成` → `暴击伤害加成` (3.29 changed the wording)
- the site's footer lines `出售获得通货`, `非绑定`, `已绑定` are skipped

Which language to read is decided by **whether the text holds Chinese characters**, not by the app's language setting:
a Chinese copy in an English app reads fine, and the other way round too.

---

## What changed

Six files, `+20,492 / −247`:

- `src/Waypoint/ItemImport.cs` (+252) — the bulk. Label table, rarity/state/marker tables, `Wording()` to normalise the
  site's wording, `Plain()` to strip markup, `Words()` to word a line in the text's language, `IndexOf()` caching an
  index per language, `FindBase` matching a Chinese base with no word boundaries.
- `src/Waypoint/CrafterLanguage.cs` (+29) — a `Load(catalog, language)` overload, and `BaseNamed()` to find a base by
  its translated name.
- `src/Waypoint/CrafterCatalog.cs` (+16) — `Text()` turns `<DF3>{{…}}` into plain text for the crafter's own display.
- `src/Waypoint/ItemCrafterWindow.xaml.cs` (+7) — the clipboard check also accepts `稀 有 度`, or pasting Chinese left
  the box empty.
- `src/Waypoint/ItemImportWindow.xaml.cs` (+6) — passes the display language's catalog into `ItemImport.Read`.
- `src/Waypoint/Resources/crafter.zh-CN.jsonl` (+20,429 lines) — the Chinese catalog, exported from the 3.29 client's own
  Chinese data.

Plus a `.gitattributes` pinning `*.jsonl` to LF, so a Windows checkout cannot put CRLF into it.

**Dependency**: the crafter's bases and modifiers have always come from the machine's own `GameServer.Gateway` at run
time (`CrafterCatalog.LoadAsync` runs `GameServer.Gateway crafter`). This fork still needs a LocalExile install.

---

## Not done

- No pull request upstream. `9bc9beb` is the clean commit if that changes.
- Simplified Chinese only, no zh-TW.
- The trade-site wording table has two entries; add to `ItemImport.Wording` when a new mismatch shows up.

---

## Tests

`dotnet build` is clean. Of `CrafterCatalogTests`, 9 pass and 1 fails:

```
Expected: <generated>  ["最大生命 +85"]
Actual:   List<string> ["+85 最大生命"]
```

That failure is upstream's, not this fork's: the same test fails on unmodified `61e6c8e`. The bundled catalog words the
description "最大生命 +85" where the test expects "+85 最大生命".

---

## License

Upstream Waypoint is MIT (`Copyright (c) 2026 Waypoint contributors`); this fork is MIT too, see [LICENSE](LICENSE).

The Chinese modifier text in `src/Waypoint/Resources/crafter.zh-CN.jsonl` comes from Path of Exile's Chinese client data,
copyright Grinding Gear Games; it is used here only as a matching index at run time.
