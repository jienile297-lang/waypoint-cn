using System.Globalization;
using System.Text.RegularExpressions;

namespace Waypoint;

/// <summary>How the import took a line of the text.</summary>
enum ImportStatus { Skipped, Used, Mod, Unmatched }

/// <summary>A line of the text (0-based, as a text box counts them), how the import took it, and a word on it.</summary>
sealed record ImportLine(int Number, string Text, ImportStatus Status, string Note);

/// <summary>Why the text gives no item, and the line that says so (-1 for the whole text).</summary>
sealed class ImportException(string message, int line = -1) : FormatException(message)
{
    public int Line { get; } = line;
}

/// <summary>An imported item: what the crafter opens, its name, and every line of the text with how it was taken.</summary>
sealed record ImportedItem(CraftedItem Item, string Name, IReadOnlyList<ImportLine> Lines)
{
    public IReadOnlyList<ImportLine> Unmatched => [.. Lines.Where(l => l.Status == ImportStatus.Unmatched)];
}

/// <summary>
/// Reads an item copied as text, in either of two forms.
/// <list type="bullet">
/// <item>Path of Building's (Ctrl+C on an item): "Rarity: RARE", the name and base, "Key: value" lines (Prefix and Suffix
/// with the Mods.dat Id when the item was crafted in PoB, Quality, Sockets, Item Level), "Implicits: N", then the implicit
/// and explicit lines with PoB's {tags} in front and (min-max) rolled at their {range}.</item>
/// <item>The game's (Ctrl+C on an item): "Item Class:", "Rarity:", the name and base, sections between "--------" lines,
/// "Item Level:", then the modifiers, implicits marked "(implicit)". With Ctrl+Alt+C each modifier has a header
/// ("{ Prefix Modifier "Virile" (Tier: 1) — Life }") and each value its tier's range ("+105(100-114) to maximum Life").</item>
/// </list>
/// Every modifier line is matched against the catalog's mods as the game words them: the Ids PoB gave and the game's
/// ranges and affix names first, then the base's own pools, then any mod; the values are the ones that give the line's
/// numbers. Uniques are not read: the crafter makes normal, magic and rare items.
/// </summary>
static class ItemImport
{
    /// <summary>A line with its numbers taken out: its words with # for each number, and the numbers.</summary>
    internal readonly record struct Shape(string Words, double[] Numbers);

    /// <summary>A modifier line: where it is in the text, its words and numbers, the tier's ranges the game showed for it,
    /// the game's block of lines that make one modifier (-1 when the text has none), and what the text says of it.</summary>
    sealed record ModLine(int Number, string Text, Shape Shape, string? Range, int Block, bool Implicit, bool Crafted, bool Enchant,
        string? Affix, string? Kind);

    sealed record Candidate(CraftMod Mod, int[] Values, double Distance, bool Outside, int Rank, int Count, List<Shape> Window, bool Ranges);

    static readonly Regex Number = new(@"[+-]?\d+(?:\.\d+)?", RegexOptions.Compiled);
    static readonly Regex Range = new(@"([+-]?)\((-?\d+(?:\.\d+)?)-(-?\d+(?:\.\d+)?)\)", RegexOptions.Compiled);
    static readonly Regex Tag = new(@"^\{([^}]*)\}", RegexOptions.Compiled);
    // A field's label is letters, or Chinese: the game's own labels in a Chinese client ("物品类别", "稀 有 度"), and in
    // the trade site's copy ("物品类别: 戒指"). The value is what follows the colon, half or full width. A Chinese label is
    // padded with spaces ("稀 有 度"), which the Latin block covers, so both scripts fit one class.
    static readonly Regex Field = new(@"^((?:\p{IsCJKUnifiedIdeographs}|\p{IsBasicLatin}){1,24}?)[:：]\s*(.*)$", RegexOptions.Compiled);
    // The game's Ctrl+Alt+C: a modifier's header, and a value with its tier's range ("105(100-114)", "10(10)").
    static readonly Regex Header = new(@"^\{\s*(?<kind>[^""(—}]+?)\s*(?:""(?<affix>[^""]*)"")?\s*(?:\((?<grade>[^)]*)\))?\s*(?:—[^}]*)?\}$", RegexOptions.Compiled);
    static readonly Regex GameValue = new(@"([+-]?)(\d+(?:\.\d+)?)\((-?\d+(?:\.\d+)?)(?:-(-?\d+(?:\.\d+)?))?\)", RegexOptions.Compiled);
    // The game's plain Ctrl+C marks a line's kind after it; a Chinese client words it in Chinese.
    static readonly Regex Marker = new(@"\s+\((implicit|crafted|enchant|fractured|scourge)\)$", RegexOptions.Compiled);
    static readonly Regex ChineseMarker = new(@"\s*[（(](?:隐式|固定|工艺|附魔|已破裂|灾魇)[)）]\s*$", RegexOptions.Compiled);
    // The client's own drawing markup around a modifier's numbers ("格挡几率提高 <DF3>{{12%}}"), which a Chinese client
    // and the trade site's copy both carry: the tag is what colour it is drawn in, the braces the value. A name with an
    // internal id in front of its words ("[PhysicalThorns|Physical Thorns]") is the words after the bar.
    static readonly Regex Markup = new(@"<[A-Za-z]{1,4}\d*>\s*\{\{(.*?)\}\}", RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex ChineseMarkup = new(@"<[A-Za-z]{1,4}\d*>\s*\{(.*?)\}", RegexOptions.Singleline | RegexOptions.Compiled);
    static readonly Regex ColourTag = new(@"</?[A-Za-z]{1,4}\d*>", RegexOptions.Compiled);
    static readonly Regex InternalId = new(@"\[[^\]|]*\|([^\]]*)\]", RegexOptions.Compiled);

    /// <summary>
    /// The wordings the trade site prints and the client does not, mapped to the client's own. The trade site is older
    /// than the client it serves: it still says "法术暴击几率提高" where 3.29's client says "法术暴击率提高", and it writes
    /// "出售获得通货" where the client says nothing at all. A line is translated word for word before it is matched, so
    /// one wording of a modifier still finds the one mod behind it.
    /// </summary>
    static readonly (string Site, string Client)[] Wording =
    [
        ("暴击几率", "暴击率"),
        ("暴击加成", "暴击伤害加成"),
    ];

    /// <summary>The lines a Chinese copy carries that say nothing about the item: the trade site's own footer.</summary>
    static readonly string[] ChineseInstructions = ["出售获得通货", "非绑定", "已绑定", "物品已绑定"];

    static string Worded(string line)
    {
        foreach (var (site, client) in Wording)
            if (!string.Equals(site, client, StringComparison.Ordinal)) line = line.Replace(site, client, StringComparison.Ordinal);
        return line;
    }

    static readonly string[] Influences = ["shaper", "elder", "crusader", "redeemer", "hunter", "warlord"];
    static readonly string[] Instructions = ["Right click", "Place into", "Note:", "Travel to", "Can only"];

    /// <summary>
    /// The labels a Chinese client and the trade site's copy use, by the English label the import knows. The trade site
    /// copies the game's own wording, so one table serves both; a label is compared without its spaces, because the game
    /// pads a two-character label ("稀 有 度").
    /// </summary>
    static readonly Dictionary<string, string> ChineseLabels = new(StringComparer.Ordinal)
    {
        ["物品类别"] = "Item Class",
        ["稀 有 度"] = "Rarity",
        ["稀有度"] = "Rarity",
        ["物品等级"] = "Item Level",
        ["品 质"] = "Quality",
        ["品质"] = "Quality",
        ["插 槽"] = "Sockets",
        ["插槽"] = "Sockets",
    };

    /// <summary>A rarity in the words a Chinese client prints it in.</summary>
    static readonly Dictionary<string, string> ChineseRarities = new(StringComparer.Ordinal)
    {
        ["普通"] = "normal",
        ["魔法"] = "magic",
        ["稀有"] = "rare",
        ["传奇"] = "unique",
        ["传 奇"] = "unique",
        ["圣物"] = "relic",
    };

    /// <summary>The item states a Chinese client names, by the English state.</summary>
    static readonly Dictionary<string, string> ChineseStates = new(StringComparer.Ordinal)
    {
        ["已腐化"] = "corrupted",
        ["已复制"] = "mirrored",
        ["已分裂"] = "split",
        ["已合成"] = "synthesised",
        ["塑界者物品"] = "shaper",
        ["裂界者物品"] = "elder",
        ["圣战者物品"] = "crusader",
        ["救赎者物品"] = "redeemer",
        ["狩猎者物品"] = "hunter",
        ["督军物品"] = "warlord",
    };

    /// <summary>The label a line opens with, or "" when the line is no field.</summary>
    static string Label(string line) => Field.Match(line) is { Success: true } field ? field.Groups[1].Value : "";

    /// <summary>A field's label as the import knows it: the English one, or the Chinese one's English.</summary>
    static string Labelled(string label)
    {
        string tight = label.Replace(" ", "");
        if (ChineseLabels.TryGetValue(tight, out string? english)) return english;
        return label.Trim();
    }

    /// <summary>A rarity's English word: what a Chinese client printed, or the text as it is.</summary>
    static string Rarity(string value)
    {
        string tight = value.Replace(" ", "").ToLowerInvariant();
        return ChineseRarities.TryGetValue(tight, out string? english) ? english : tight;
    }

    /// <summary>The Chinese translations, loaded once: a copy taken from a Chinese client is read in them whatever the
    /// app is set to, since the text is Chinese and the Gateway's own descriptions are English.</summary>
    static (CrafterCatalog Catalog, CrafterLanguage Language)? _chinese;
    static CrafterLanguage Chinese(CrafterCatalog catalog)
    {
        if (_chinese is not { } cached || cached.Catalog != catalog) _chinese = (catalog, CrafterLanguage.Load(catalog, "zh-CN"));
        return _chinese.Value.Language;
    }

    /// <summary>The item in the text; an <see cref="ImportException"/> says why there is none.</summary>
    /// <param name="display">The words the text is in, when it is not the Gateway's own English. Null reads it in
    /// whichever language the text is written in.</param>
    public static ImportedItem Read(string text, CrafterCatalog catalog, CrafterLanguage? display = null)
    {
        // The text says which words it was copied in, not the app's language: a Chinese copy in an English app, and the
        // other way round, must both read as what they are, or every modifier line fails to match.
        bool chineseText = text.Any(c => c is >= '\u4e00' and <= '\u9fff');
        if (chineseText) display = Chinese(catalog);
        else if (display is { HasDescriptions: true }) display = null;
        Func<string, StatDescription?> describe = display is { HasDescriptions: true } ? display.Description : catalog.Description;
        var source = text.ReplaceLineEndings("\n").Split('\n');
        var notes = new (ImportStatus Status, string? Note)[source.Length];
        string Line(int i) => Worded(Plain(source[i].Trim()));
        void Note(int i, ImportStatus status, string note = "") => notes[i] = (status, note);

        int at = 0;
        while (at < source.Length && Line(at).Length == 0) at++;
        if (at >= source.Length) throw new ImportException(NoItem);
        bool game = Labelled(Label(Line(at))) == "Item Class" || source.Any(l => l.Trim() == "--------");
        if (Labelled(Label(Line(at))) == "Item Class") Note(at++, ImportStatus.Used, L.Text("Item class"));
        // PoB writes no rarity for a unique from its list.
        string rarity = "unique";
        if (at < source.Length && Labelled(Label(Line(at))) == "Rarity")
        {
            rarity = Rarity(Field.Match(Line(at))!.Groups[2].Value);
            Note(at++, ImportStatus.Used, L.Text("Rarity"));
        }
        else if (game) throw new ImportException(NoItem, at);
        if (at >= source.Length) throw new ImportException(NoItem);
        if (rarity is not ("normal" or "magic" or "rare"))
            throw rarity is "unique" or "relic" ? new ImportException(L.Text("{0} is a unique: the crafter makes normal, magic and rare items.", Line(at)), at)
                : new ImportException(NoItem, at - 1);
        string name = "";
        if (rarity == "rare" && at + 1 < source.Length)
        {
            name = Line(at);
            Note(at++, ImportStatus.Used, L.Text("Name"));
        }
        string baseLine = Line(at);
        // A base copied in Chinese is named in the crafter's display language, not as the Gateway words it.
        var b = FindBase(catalog, baseLine) ?? display?.BaseNamed(baseLine)
            ?? throw new ImportException(L.Text("This Gateway has no base for \"{0}\".", baseLine), at);
        Note(at++, ImportStatus.Used, L.Text("Base: {0}", b.Name));

        var item = new CraftedItem { Base = b.Id, Rarity = rarity, Sockets = null };
        var ids = new Dictionary<string, (double Range, int Line)>(StringComparer.Ordinal);
        var lines = new List<ModLine>();
        int levelGiven = 0;

        // A line the crafter takes as it is: a state, the item level, quality, sockets, PoB's modifier Ids.
        bool Take(int i, string line)
        {
            if (State(line) is { } state)
            {
                if (!item.States.Contains(state)) item.States.Add(state);
                Note(i, ImportStatus.Used, L.Text("State"));
                return true;
            }
            if (line.Equals("Unidentified", StringComparison.OrdinalIgnoreCase) || line == "无法识别")
            {
                item.Identified = false;
                Note(i, ImportStatus.Used, L.Text("State"));
                return true;
            }
            if (Field.Match(line) is not { Success: true } field) return false;
            string value = field.Groups[2].Value.Trim();
            switch (Labelled(field.Groups[1].Value))
            {
                case "Item Level":
                    levelGiven = Math.Clamp(Int(value), 1, 100);
                    Note(i, ImportStatus.Used, L.Text("Item level {0}", levelGiven));
                    return true;
                case "Quality":
                    item.Quality = Math.Clamp(Int(value), 0, 30);
                    Note(i, ImportStatus.Used, L.Text("Quality {0}", item.Quality));
                    return true;
                case "Sockets":
                    item.Sockets = string.Concat(value.ToUpperInvariant().Where(c => c is 'R' or 'G' or 'B' or 'W' or '-' or ' ')).Trim();
                    Note(i, ImportStatus.Used, L.Text("Sockets"));
                    return true;
                case "Prefix" or "Suffix" when !game && value != "None":
                    var (range, id) = Tags(value, out _, out _);
                    ids[id] = (range ?? .5, i);
                    Note(i, ImportStatus.Used, L.Text("Modifier Id"));
                    return true;
            }
            return false;
        }

        if (game)
        {
            // Sections up to the one with the item level describe the item; the modifiers come after it.
            bool modifiers = false, levelSection = false;
            int block = -1;
            string? kind = null, affix = null;
            for (; at < source.Length; at++)
            {
                string line = Line(at);
                if (line.Length == 0) continue;
                if (line == "--------")
                {
                    modifiers |= levelSection;
                    kind = affix = null;
                    continue;
                }
                if (Header.Match(line) is { Success: true } header)
                {
                    modifiers = true;
                    block++;
                    kind = header.Groups["kind"].Value;
                    affix = header.Groups["affix"].Success ? header.Groups["affix"].Value : null;
                    continue;
                }
                if (!modifiers)
                {
                    if (Take(at, line) && Labelled(Label(line)) == "Item Level") levelSection = true;
                    continue;
                }
                // Reminder text, and what to do with the item ("右键点击…" on a Chinese client).
                if ((line.StartsWith('(') && line.EndsWith(')')) || line.StartsWith('（') && line.EndsWith('）')
                    || Instructions.Any(s => line.StartsWith(s, StringComparison.OrdinalIgnoreCase)) || line.StartsWith("右键点击")
                    || ChineseInstructions.Any(s => line.StartsWith(s, StringComparison.Ordinal))) continue;
                if (Take(at, line)) continue;
                bool isImplicit = kind?.Contains("Implicit", StringComparison.OrdinalIgnoreCase) == true;
                bool crafted = kind?.Contains("Crafted", StringComparison.OrdinalIgnoreCase) == true;
                bool enchant = kind?.Contains("Enchant", StringComparison.OrdinalIgnoreCase) == true;
                if (Marker.Match(line) is { Success: true } marker)
                {
                    line = line[..marker.Index];
                    isImplicit |= marker.Groups[1].Value == "implicit";
                    crafted |= marker.Groups[1].Value == "crafted";
                    enchant |= marker.Groups[1].Value == "enchant";
                }
                else if (ChineseMarker.Match(line) is { Success: true } chinese)
                {
                    // The same marker as a Chinese client words it: 隐式 for an implicit, 工艺 for a crafted modifier.
                    line = line[..chinese.Index];
                    string kindWord = chinese.Value.Trim('（', '(', ')', '）');
                    isImplicit |= kindWord is "隐式" or "固定";
                    crafted |= kindWord == "工艺";
                    enchant |= kindWord == "附魔";
                }
                string values = GameValue.Replace(line, m => m.Groups[1].Value + m.Groups[2].Value);
                string? ranges = GameValue.IsMatch(line)
                    ? GameValue.Replace(line, m => m.Groups[1].Value + (m.Groups[4].Success ? $"({m.Groups[3].Value}-{m.Groups[4].Value})" : m.Groups[3].Value))
                    : null;
                lines.Add(new ModLine(at, values, ShapeOf(values), ranges, kind is null ? -1 : block, isImplicit, crafted, enchant, affix, kind));
            }
        }
        else
        {
            int implicitCount = -1, implicits = 0;
            for (; at < source.Length; at++)
            {
                string line = Line(at);
                if (line.Length == 0) continue;
                if (implicitCount < 0)
                {
                    // Before "Implicits: N" every line is a field; what the crafter does not take is skipped.
                    if (Field.Match(line) is { Success: true } field && Labelled(field.Groups[1].Value) == "Implicits") implicitCount = Math.Max(0, Int(field.Groups[2].Value));
                    else Take(at, line);
                    continue;
                }
                if (State(line) is not null) { Take(at, line); continue; }
                var (range, rest) = Tags(line, out bool crafted, out bool enchant);
                rest = Rolled(rest, range ?? .5);
                bool isImplicit = implicits++ < implicitCount;
                // PoB marks an enchantment it does not know as a crafted implicit.
                lines.Add(new ModLine(at, rest, ShapeOf(rest), null, -1, isImplicit, crafted, enchant || (isImplicit && crafted), null, null));
            }
            if (implicitCount < 0) throw new ImportException(NoItem);
        }

        // The base's own enchantments (a cluster jewel's passives come from them) go on as a new item has them, each with
        // the values of the item's line it words ("Adds 10 Passive Skills"). Other enchantments stay left out.
        var enchants = catalog.NewMods(b).Where(m => m.Section == "enchant").ToList();
        var enchantLines = lines.Where(l => l.Enchant).ToList();
        ModLine? Reads(string text) => enchantLines.FirstOrDefault(l => string.Equals(l.Text.Trim(), text, StringComparison.OrdinalIgnoreCase));
        foreach (var enchant in enchants)
            if (catalog.Mods.GetValueOrDefault(enchant.Id) is { } mod && Worded(catalog, describe, b, enchant, mod, enchantLines) is var (line, values))
            {
                enchant.Values = values;
                enchantLines.Remove(line);
                Note(line.Number, ImportStatus.Mod, Describe(mod, false));
            }
        if (b.Cluster is { } cluster)
        {
            // Its theme is the one whose lines the item has ("Added Small Passive Skills grant: 12% increased Fire Damage").
            if (catalog.ThemeIndex(b) is var themeAt and >= 0 && enchants.FirstOrDefault(e => e.Id == cluster.Passives) is { } passives && themeAt < passives.Values.Count)
                foreach (var theme in cluster.Themes)
                {
                    var found = catalog.ThemeLines(theme).Select(Reads).ToList();
                    if (found.Count == 0 || found.Any(l => l is null)) continue;
                    passives.Values[themeAt] = theme.Value;
                    foreach (var l in found.OfType<ModLine>())
                    {
                        enchantLines.Remove(l);
                        Note(l.Number, ImportStatus.Mod, theme.Name);
                    }
                    break;
                }
            // Its jewel sockets are one mod per count: the one the item's line words takes the new jewel's place.
            int socket = enchants.FindIndex(e => cluster.Sockets.Any(s => s.Mod == e.Id));
            foreach (var (_, id) in cluster.Sockets)
                if (socket >= 0 && enchants[socket].Id != id && catalog.Mods.GetValueOrDefault(id) is { } other
                    && other.Stats.Select(s => Math.Max(s.Min, s.Max)).ToList() is var top
                    && Words(describe, other, top).Where(l => l.Length > 0).ToList() is [{ } worded] && Reads(worded) is { } l)
                {
                    enchants[socket] = new CraftedMod { Id = id, Section = "enchant", Values = top };
                    enchantLines.Remove(l);
                    Note(l.Number, ImportStatus.Mod, Describe(other, false));
                }
        }

        var mods = new List<CraftedMod>();
        var pools = b.Pools.ToDictionary(p => p.Key, p => catalog.Pool(b, p.Key, enchants).Select(m => m.Id).ToHashSet(StringComparer.Ordinal));
        HashSet<string> Pool(string key) => pools.GetValueOrDefault(key) ?? [];
        var baseImplicits = b.Implicits.ToHashSet(StringComparer.Ordinal);
        // A plain Ctrl+C leaves out "(implicit)", which the game only adds with Ctrl+Alt+C, and the trade site's copy has
        // no marker at all: a line the base words itself among its own implicits is one. An explicit modifier worded the
        // same as a base implicit is not a thing, so the wording alone tells them apart.
        if (b.Implicits.Count > 0)
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (line.Implicit || line.Crafted || line.Enchant) continue;
                if (b.Implicits.Any(id => catalog.Mods.GetValueOrDefault(id) is { } mod
                    && Words(describe, mod, [.. mod.Stats.Select(s => Math.Max(s.Min, s.Max))])
                        .Where(w => w.Length > 0).Select(w => ShapeOf(w).Words)
                        .Any(words => string.Equals(words, line.Shape.Words, StringComparison.OrdinalIgnoreCase))))
                    lines[i] = line with { Implicit = true };
            }
        // The game's header names the affix and whether it is a prefix or a suffix.
        static int Hint(CraftMod mod, ModLine line) =>
            (line.Affix is { Length: > 0 } affix && !string.Equals(affix, mod.Name, StringComparison.OrdinalIgnoreCase) ? 20 : 0)
            + (line.Kind is { } kind && ((kind.Contains("Prefix", StringComparison.Ordinal) && !mod.Prefix) || (kind.Contains("Suffix", StringComparison.Ordinal) && !mod.Suffix)) ? 20 : 0);

        // An enchantment line the base's own enchantments took is done; the others are told they are left out.
        bool Left(ModLine l) => !l.Enchant || enchantLines.Contains(l);
        Match(catalog, describe, [.. lines.Where(l => l.Implicit && Left(l))], "implicit", mods, Note, (mod, line) =>
            (baseImplicits.Contains(mod.Id) ? 1 : Pool("corrupted").Contains(mod.Id) ? 2 : Pool("eldritch").Contains(mod.Id) ? 3
            : mod.Generation is 3 or 5 or 28 or 29 ? 4 : 5) + Hint(mod, line));
        Match(catalog, describe, [.. lines.Where(l => !l.Implicit && Left(l))], "explicit", mods, Note, (mod, line) =>
            (ids.ContainsKey(mod.Id) ? 0
            : line.Crafted && Pool("crafted").Contains(mod.Id) ? 1
            : Pool("pool").Contains(mod.Id) ? 2
            : Pool("crafted").Contains(mod.Id) ? 3
            : Influences.Any(i => Pool(i).Contains(mod.Id)) ? 4
            : mod.Generation is 1 or 2 ? 5 : 6) + Hint(mod, line));
        foreach (var m in mods) ids.Remove(m.Id);
        // Ids PoB gave whose lines were not found (a mod the game shows no line for): rolled where PoB rolled them.
        foreach (var (id, (range, line)) in ids)
        {
            if (catalog.Mods.GetValueOrDefault(id) is not { } mod)
            {
                Note(line, ImportStatus.Unmatched, L.Text("This Gateway has no modifier {0}", id));
                continue;
            }
            mods.Add(new CraftedMod { Id = id, Values = [.. mod.Stats.Select(s => (int)Math.Round(s.Min + range * (s.Max - s.Min)))] });
            Note(line, ImportStatus.Mod, Describe(mod, false));
        }
        // A mod only an influence brings makes the item that influence's.
        foreach (var m in mods.Where(m => m.Section == "explicit" && !Pool("pool").Contains(m.Id)))
            if (Influences.FirstOrDefault(i => Pool(i).Contains(m.Id)) is { } influence && !item.States.Contains(influence)) item.States.Add(influence);
        item.Mods = [.. enchants, .. mods];

        // Without an item level the item gets one every modifier fits.
        int needed = mods.Select(m => catalog.Mods.GetValueOrDefault(m.Id)?.Level ?? 1).DefaultIfEmpty(1).Max();
        item.ItemLevel = levelGiven > 0 ? levelGiven : Math.Clamp(Math.Max(item.ItemLevel, needed), 1, 100);
        if (rarity == "rare" && name.Length > 0)
        {
            item.Label = name;
            item.Name = RareName(catalog, name);
        }
        var report = Enumerable.Range(0, source.Length).Where(i => Line(i).Length > 0)
            .Select(i => new ImportLine(i, source[i].TrimEnd(), notes[i].Status, notes[i].Note ?? "")).ToList();
        return new ImportedItem(item, name.Length > 0 ? name : baseLine, report);
    }

    /// <summary>The line that words one of the base's enchantments, with the values that give its numbers: the ones a new
    /// item has, or one of them anywhere in the range the base gives it. Null when no line does.</summary>
    static (ModLine Line, List<int> Values)? Worded(CrafterCatalog catalog, Func<string, StatDescription?> describe, CraftBase b, CraftedMod enchant, CraftMod mod, List<ModLine> lines)
    {
        var tries = new List<List<int>> { enchant.Values };
        for (int s = 0; s < enchant.Values.Count && s < mod.Stats.Count; s++)
        {
            var (min, max) = CrafterCatalog.Range(b, enchant, mod, s);
            for (int v = min; v <= max && max - min <= 100; v++)
                if (v != enchant.Values[s]) tries.Add([.. enchant.Values.Select((old, i) => i == s ? v : old)]);
        }
        foreach (var values in tries)
        {
            if (Words(describe, mod, values).Where(l => l.Length > 0).ToList() is not [var text]) continue;
            var shape = ShapeOf(text);
            if (lines.FirstOrDefault(l => Same(shape, l.Shape) && shape.Numbers.SequenceEqual(l.Shape.Numbers)) is { } line) return (line, values);
        }
        return null;
    }

    static string NoItem => L.Text("This is not an item: copy one with Ctrl+C in Path of Building or in the game.");

    static int Int(string value) => Number.Match(value) is { Success: true } m && int.TryParse(m.Value.TrimStart('+'), out int n) ? n : 0;

    static string Describe(CraftMod mod, bool outside) =>
        string.Join(" · ", new[] { mod.Name, mod.Id, outside ? L.Text("values outside its tier") : "" }.Where(s => s.Length > 0));

    /// <summary>
    /// The lines a mod is worded with in the language the item was copied in, and without the client's drawing markup:
    /// a Chinese description keeps its colour tags ("格挡几率提高 <DF3>{{12%}}"), which the item's own lines do not carry.
    /// </summary>
    static List<string> Words(Func<string, StatDescription?> describe, CraftMod mod, IReadOnlyList<int>? values) =>
        [.. ModText.Lines(mod, describe, values).Where(l => l.Length > 0).Select(Plain).Select(Worded)];

    /// <summary>The state an item's line stands for ("Corrupted", "Shaper Item" …), or null.</summary>
    static string? State(string line)
    {
        string state = line.EndsWith(" Item", StringComparison.OrdinalIgnoreCase) ? line[..^" Item".Length] : line;
        state = state.ToLowerInvariant();
        if (ChineseStates.TryGetValue(state.Replace(" ", ""), out string? english)) return english;
        return state is "corrupted" or "mirrored" or "split" or "synthesised" || Influences.Contains(state) ? state : null;
    }

    /// <summary>
    /// The line without the client's drawing markup: a colour tag around a value keeps the value, a name with its internal
    /// id keeps the words. Both come with a copied item in Chinese; English text has neither, and is returned as it is.
    /// </summary>
    internal static string Plain(string line)
    {
        if (line.IndexOfAny(['<', '[']) < 0) return line;
        line = Markup.Replace(line, m => m.Groups[1].Value);
        line = InternalId.Replace(line, m => m.Groups[1].Value);
        return ColourTag.Replace(line, "").Trim();
    }

    /// <summary>The base the line names: exactly, without "Superior" or "Synthesised", or the longest base name in it (a
    /// magic item's name has its affixes around the base).</summary>
    internal static CraftBase? FindBase(CrafterCatalog catalog, string line)
    {
        line = Plain(line);
        foreach (string word in (string[])["Superior ", "Synthesised ", "精良 ", "精 良 ", "已腐化 "])
            if (line.StartsWith(word, StringComparison.OrdinalIgnoreCase)) line = line[word.Length..];
        if (catalog.Bases.FirstOrDefault(b => string.Equals(b.Name, line, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact;
        // A Chinese name is not "separated by spaces" the way an English one is: any base whose name the line holds.
        var found = catalog.Bases.Where(b => Regex.IsMatch(line, $@"(^|\s){Regex.Escape(b.Name)}($|\s)", RegexOptions.IgnoreCase))
            .OrderByDescending(b => b.Name.Length).FirstOrDefault();
        return found ?? catalog.Bases.Where(b => b.Name.Length > 1 && line.Contains(b.Name, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(b => b.Name.Length).FirstOrDefault();
    }

    /// <summary>The two Words.dat keys a rare's name is made of, or null when it is not two of the game's words.</summary>
    static List<uint>? RareName(CrafterCatalog catalog, string name)
    {
        foreach (var first in catalog.Words.Where(w => w.List == 1 && name.StartsWith(w.Text, StringComparison.OrdinalIgnoreCase)))
            if (catalog.Words.FirstOrDefault(w => w.List == 2 && string.Equals(first.Text + w.Text, name, StringComparison.OrdinalIgnoreCase)) is { } second)
                return [first.Key, second.Key];
        return null;
    }

    /// <summary>PoB's {tags} in front of a line: its {range:r}, whether it is crafted or an enchantment, and the rest.</summary>
    static (double? Range, string Text) Tags(string line, out bool crafted, out bool enchant)
    {
        double? range = null;
        crafted = enchant = false;
        while (Tag.Match(line) is { Success: true } tag)
        {
            string value = tag.Groups[1].Value;
            if (value.StartsWith("range:", StringComparison.Ordinal) && double.TryParse(value[6..], CultureInfo.InvariantCulture, out double r)) range = r;
            else if (value == "crafted") crafted = true;
            else if (value == "enchant") enchant = true;
            line = line[tag.Length..];
        }
        return (range, line.Trim());
    }

    /// <summary>The line with each "(min-max)" rolled where PoB rolls it: at the line's range, 0.5 without one.</summary>
    internal static string Rolled(string line, double range) => Range.Replace(line, m =>
    {
        double min = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), max = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        double value = min + range * (max - min);
        if (m.Groups[1].Value == "-") value = -value;
        string number = value.ToString("0.##", CultureInfo.InvariantCulture);
        return m.Groups[1].Value == "+" && value > 0 ? "+" + number : number;
    });

    internal static Shape ShapeOf(string line)
    {
        var numbers = new List<double>();
        string words = Number.Replace(line, m =>
        {
            numbers.Add(double.Parse(m.Value.TrimStart('+'), CultureInfo.InvariantCulture));
            return "#";
        });
        return new Shape(words, [.. numbers]);
    }

    static bool Same(Shape a, Shape b) => a.Numbers.Length == b.Numbers.Length && string.Equals(a.Words, b.Words, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the game showed these lines with the mod's own ranges: then it is that tier.</summary>
    static bool SameRanges(CrafterCatalog catalog, Func<string, StatDescription?> describe, CraftMod mod, List<ModLine> window)
    {
        if (window.Any(l => l.Range is null)) return false;
        var mine = Words(describe, mod, null).Where(l => l.Length > 0).Select(l => l.ToLowerInvariant()).Order(StringComparer.Ordinal);
        return mine.SequenceEqual(window.Select(l => l.Range!.ToLowerInvariant()).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The lines as mods of the section: at each line, of the mods that word it, the one whose lines with the best values
    /// are nearest the item's (a mod of several lines takes them together, in any order; a block of the game's is one mod),
    /// then the lowest rank, then the most lines. When the game showed the tiers' ranges only the mods with those ranges
    /// count. Values outside a mod's ranges are tried only when none in them comes within 1 (PoB rolls 7.5 between two
    /// whole numbers), and then come after the mods that give the line within theirs.
    /// </summary>
    static void Match(CrafterCatalog catalog, Func<string, StatDescription?> describe, List<ModLine> lines, string section, List<CraftedMod> into, Action<int, ImportStatus, string> note,
        Func<CraftMod, ModLine, int> rank)
    {
        var index = IndexOf(catalog, describe);
        int i = 0;
        while (i < lines.Count)
        {
            var line = lines[i];
            int block = line.Block < 0 ? 0 : lines.Skip(i).TakeWhile(l => l.Block == line.Block).Count();
            var found = new List<Candidate>();
            IEnumerable<(CraftMod Mod, int Count)> candidates = line.Enchant ? [] : index.GetValueOrDefault(line.Shape.Words.ToLowerInvariant(), []);
            foreach (var (mod, count) in candidates)
            {
                if (block > 0 ? count != block : i + count > lines.Count) continue;
                var window = lines.GetRange(i, count);
                var shapes = window.Select(l => l.Shape).ToList();
                var (values, distance) = Solve(catalog, describe, mod, shapes, [.. mod.Stats.Select(s => Math.Max(s.Min, s.Max))], 0);
                if (!double.IsInfinity(distance)) found.Add(new Candidate(mod, values, distance, false, rank(mod, line), count, shapes, SameRanges(catalog, describe, mod, window)));
            }
            if (found.Any(f => f.Ranges)) found.RemoveAll(f => !f.Ranges);
            if (found.Count > 0 && found.Min(f => f.Distance) >= 1)
                foreach (var f in found.OrderBy(f => (f.Rank, -f.Count)).ToList())
                {
                    int wider = (int)Math.Min(1_000_000, f.Window.SelectMany(w => w.Numbers).Select(Math.Abs).DefaultIfEmpty(0).Max() * 1000 + 100);
                    var (values, distance) = Solve(catalog, describe, f.Mod, f.Window, [.. f.Values], wider);
                    if (distance < f.Distance) found.Add(f with { Values = values, Distance = distance, Outside = true });
                    if (distance == 0) break;
                }
            if (found.Count == 0)
            {
                for (int k = 0; k < Math.Max(1, block); k++)
                    note(lines[i + k].Number, ImportStatus.Unmatched, line.Enchant ? L.Text("The crafter makes no enchantments") : L.Text("No modifier is worded like this"));
                i += Math.Max(1, block);
                continue;
            }
            var best = found.MinBy(f => (f.Distance, f.Outside, f.Rank, -f.Count))!;
            into.Add(new CraftedMod { Id = best.Mod.Id, Section = section, Values = [.. best.Values] });
            for (int k = 0; k < best.Count; k++) note(lines[i + k].Number, ImportStatus.Mod, Describe(best.Mod, best.Outside));
            i += best.Count;
        }
    }

    /// <summary>The values nearest these lines, in the mod's ranges widened by <paramref name="wider"/> on each side: a
    /// stat at a time from <paramref name="values"/>, its whole range tried (in steps first when it is wide), twice over.
    /// Infinity when the mod never words them so.</summary>
    static (int[] Values, double Distance) Solve(CrafterCatalog catalog, Func<string, StatDescription?> describe, CraftMod mod, IReadOnlyList<Shape> lines, int[] values, int wider)
    {
        double best = Distance(catalog, describe, mod, values, lines);
        for (int pass = 0; pass < 2 && best > 0; pass++)
            for (int s = 0; s < values.Length && best > 0; s++)
            {
                int lo = Math.Min(mod.Stats[s].Min, mod.Stats[s].Max) - wider, hi = Math.Max(mod.Stats[s].Min, mod.Stats[s].Max) + wider;
                int step = Math.Max(1, (hi - lo) / 500);
                for (; ; step = Math.Max(1, step / 10))
                {
                    int keep = values[s];
                    for (int v = Math.Max(lo, keep - step * 500); v <= Math.Min(hi, keep + step * 500); v += step)
                    {
                        values[s] = v;
                        double d = Distance(catalog, describe, mod, values, lines);
                        if (d < best) { best = d; keep = v; }
                    }
                    values[s] = keep;
                    if (step == 1) break;
                }
            }
        return (values, best);
    }

    /// <summary>How far the mod's lines with these values are from the item's: the difference of their numbers, infinity
    /// when their words differ.</summary>
    static double Distance(CrafterCatalog catalog, Func<string, StatDescription?> describe, CraftMod mod, int[] values, IReadOnlyList<Shape> lines)
    {
        var mine = Words(describe, mod, values).Where(l => l.Length > 0).ToList();
        if (mine.Count != lines.Count) return double.PositiveInfinity;
        var used = new bool[lines.Count];
        double total = 0;
        foreach (string text in mine)
        {
            var shape = ShapeOf(text);
            int at = Enumerable.Range(0, lines.Count).FirstOrDefault(i => !used[i] && Same(shape, lines[i]), -1);
            if (at < 0) return double.PositiveInfinity;
            used[at] = true;
            for (int n = 0; n < shape.Numbers.Length; n++) total += Math.Abs(shape.Numbers[n] - lines[at].Numbers[n]);
        }
        return total;
    }

    static readonly Lock IndexLock = new();
    static (CrafterCatalog Catalog, Func<string, StatDescription?> Describe, Dictionary<string, List<(CraftMod, int)>> Index)? _index;

    /// <summary>Every mod by the words of each of its lines (at its highest and lowest values, which may word it apart:
    /// "increased" and "reduced"), with how many lines it has. Made once per catalog and set of descriptions: an item in
    /// Chinese is read against the Chinese wording, so its index is a different one.</summary>
    static Dictionary<string, List<(CraftMod Mod, int Count)>> IndexOf(CrafterCatalog catalog, Func<string, StatDescription?> describe)
    {
        lock (IndexLock)
        {
            if (_index is { } cached && cached.Catalog == catalog && cached.Describe == describe) return cached.Index;
            var index = new Dictionary<string, List<(CraftMod, int)>>(StringComparer.Ordinal);
            foreach (var mod in catalog.Mods.Values)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var values in (int[][])[[.. mod.Stats.Select(s => Math.Max(s.Min, s.Max))], [.. mod.Stats.Select(s => Math.Min(s.Min, s.Max))]])
                {
                    var lines = Words(describe, mod, values).Where(l => l.Length > 0).ToList();
                    foreach (string line in lines)
                    {
                        string words = ShapeOf(line).Words.ToLowerInvariant();
                        if (!seen.Add(words)) continue;
                        if (!index.TryGetValue(words, out var list)) index[words] = list = [];
                        list.Add((mod, lines.Count));
                    }
                }
            }
            _index = (catalog, describe, index);
            return index;
        }
    }
}
