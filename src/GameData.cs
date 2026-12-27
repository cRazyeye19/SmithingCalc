using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using TaleWorlds.Core;
using TaleWorlds.ObjectSystem;

namespace SmithingCalc;

/// <summary>A crafted item as defined in an Items XML (a &lt;CraftedItem&gt; entry).</summary>
internal sealed class CraftedItemDef
{
    public string Id, Name, Template, Module;
    public readonly string[] PieceIds = new string[4];   // indexed by CraftingPiece.PieceTypes
    public readonly int[] Scales = { 100, 100, 100, 100 };
}

/// <summary>Loads the smithing data the same way the game does, from the enabled modules.</summary>
internal sealed class GameData
{
    public MBObjectManager Objects { get; private set; }
    public readonly List<string> LoadedModules = new List<string>();
    public readonly Dictionary<string, CraftedItemDef> Items = new Dictionary<string, CraftedItemDef>(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Warnings = new List<string>();

    private static readonly string[] ObjectLists = { "CraftingPieces", "WeaponDescriptions", "CraftingTemplates" };

    public static GameData Load(string gameFolder, bool nativeOnly)
    {
        var data = new GameData();
        GameTexts.Initialize(new GameTextManager());
        var om = MBObjectManager.Init();
        om.RegisterType<BasicCultureObject>("Culture", "Cultures", 17u);
        om.RegisterType<CraftingPiece>("CraftingPiece", "CraftingPieces", 50u);
        om.RegisterType<WeaponDescription>("WeaponDescription", "WeaponDescriptions", 51u);
        om.RegisterType<CraftingTemplate>("CraftingTemplate", "CraftingTemplates", 52u);
        data.Objects = om;

        var modules = DiscoverModules(gameFolder, nativeOnly, data.Warnings);
        data.LoadedModules.AddRange(modules.Select(m => m.Id));

        // Same order as the game: every module's pieces, then descriptions, then templates.
        foreach (string list in ObjectLists)
            foreach (var m in modules)
                foreach (string file in m.FilesFor(list))
                    data.LoadObjects(file, list);

        foreach (var m in modules)
            foreach (string file in m.FilesFor("Items"))
                data.LoadItems(file, m.Id);
        return data;
    }

    private void LoadObjects(string file, string list)
    {
        try
        {
            var doc = new XmlDocument();
            doc.Load(file);
            if (doc.DocumentElement == null || doc.DocumentElement.Name != list) return;
            // A modifier group needs a running campaign to resolve. It only affects
            // quality modifiers, never the base stats, so it is dropped here.
            foreach (XmlNode n in doc.SelectNodes("//CraftingTemplate"))
                n.Attributes?.RemoveNamedItem("modifier_group");
            Objects.LoadXml(doc);
        }
        catch (Exception e)
        {
            Warnings.Add($"Skipped {file}: {e.Message}");
        }
    }

    private void LoadItems(string file, string module)
    {
        try
        {
            var doc = new XmlDocument();
            doc.Load(file);
            foreach (XmlElement e in doc.SelectNodes("//CraftedItem"))
            {
                var def = new CraftedItemDef
                {
                    Id = e.GetAttribute("id"),
                    Name = Text.Clean(e.GetAttribute("name")),
                    Template = e.GetAttribute("crafting_template"),
                    Module = module,
                };
                foreach (XmlElement p in e.SelectNodes("Pieces/Piece"))
                {
                    if (!Enum.TryParse(p.GetAttribute("Type"), true, out CraftingPiece.PieceTypes type) || type < 0 || (int)type > 3) continue;
                    def.PieceIds[(int)type] = p.GetAttribute("id");
                    string sf = p.GetAttribute("scale_factor");
                    def.Scales[(int)type] = string.IsNullOrEmpty(sf) ? 100 : (int)Math.Round(float.Parse(sf, System.Globalization.CultureInfo.InvariantCulture));
                }
                if (!string.IsNullOrEmpty(def.Id)) Items[def.Id] = def;   // later modules override
            }
        }
        catch (Exception e)
        {
            Warnings.Add($"Skipped {file}: {e.Message}");
        }
    }

    // ---- module discovery -------------------------------------------------

    private sealed class ModuleInfo
    {
        public string Id, Folder;
        public readonly List<(string list, string path)> Nodes = new List<(string, string)>();

        public IEnumerable<string> FilesFor(string list)
        {
            foreach (var (l, path) in Nodes)
            {
                if (l != list) continue;
                string baseDir = Path.Combine(Folder, "ModuleData");
                string asFile = Path.Combine(baseDir, path + ".xml");
                string asDir = Path.Combine(baseDir, path);
                if (File.Exists(asFile)) yield return asFile;
                else if (Directory.Exists(asDir))
                    foreach (string f in Directory.GetFiles(asDir, "*.xml", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                        yield return f;
            }
        }
    }

    private static List<ModuleInfo> DiscoverModules(string gameFolder, bool nativeOnly, List<string> warnings)
    {
        var all = new Dictionary<string, ModuleInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in Directory.GetDirectories(Path.Combine(gameFolder, "Modules")))
        {
            string sub = Path.Combine(dir, "SubModule.xml");
            if (!File.Exists(sub)) continue;
            try
            {
                var doc = new XmlDocument();
                doc.Load(sub);
                string id = (doc.SelectSingleNode("//Module/Id") as XmlElement)?.GetAttribute("value");
                if (string.IsNullOrEmpty(id)) continue;
                var m = new ModuleInfo { Id = id, Folder = dir };
                foreach (XmlElement node in doc.SelectNodes("/Module/Xmls/XmlNode"))
                {
                    var name = node.SelectSingleNode("XmlName") as XmlElement;
                    if (name == null) continue;
                    var types = node.SelectNodes("IncludedGameTypes/GameType").Cast<XmlElement>().Select(g => g.GetAttribute("value")).ToList();
                    if (types.Count > 0 && !types.Contains("Campaign") && !types.Contains("CampaignStoryMode")) continue;
                    m.Nodes.Add((name.GetAttribute("id"), name.GetAttribute("path")));
                }
                all[id] = m;
            }
            catch (Exception e)
            {
                warnings.Add($"Skipped module {dir}: {e.Message}");
            }
        }

        if (nativeOnly)
            return new[] { "Native", "SandBoxCore", "SandBox", "StoryMode" }.Where(all.ContainsKey).Select(k => all[k]).ToList();

        var order = ReadLauncherOrder();
        if (order == null)
        {
            warnings.Add("Launcher mod list not found; using every installed module (official ones first).");
            var official = new[] { "Native", "SandBoxCore", "SandBox", "StoryMode", "CustomBattle", "NavalDLC" };
            return official.Where(all.ContainsKey).Select(k => all[k])
                .Concat(all.Values.Where(m => !official.Contains(m.Id)).OrderBy(m => m.Id)).ToList();
        }
        return order.Where(all.ContainsKey).Select(k => all[k]).ToList();
    }

    /// <summary>Enabled singleplayer modules, in launcher order, from LauncherData.xml.</summary>
    private static List<string> ReadLauncherOrder()
    {
        var candidates = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OneDrive", "Documents"),
        };
        foreach (string docs in candidates.Distinct())
        {
            string file = Path.Combine(docs, "Mount and Blade II Bannerlord", "Configs", "LauncherData.xml");
            if (!File.Exists(file)) continue;
            var doc = new XmlDocument();
            doc.Load(file);
            return doc.SelectNodes("//SingleplayerData/ModDatas/UserModData").Cast<XmlElement>()
                .Where(e => e["IsSelected"]?.InnerText == "true")
                .Select(e => e["Id"]?.InnerText).Where(s => !string.IsNullOrEmpty(s)).ToList();
        }
        return null;
    }
}

internal static class Text
{
    /// <summary>Strips the "{=xxxx}" localization key from a name.</summary>
    public static string Clean(string s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        if (s.StartsWith("{=")) { int i = s.IndexOf('}'); if (i >= 0) return s.Substring(i + 1); }
        return s;
    }
}
