using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

namespace OpennessDesk
{
    // Only address objects in the PLC selected by Portal. No reflection,
    // generic method calls or caller-controlled file paths in the native API.
    internal sealed partial class ProgramOps
    {
        private static readonly string[] Groups = { "BlockGroup", "TypeGroup", "TagGroup", "SourceGroup" };
        private static readonly string[] Commands = { "plc-list", "plc-show", "plc-set", "plc-create", "plc-remove",
            "rename", "source-add", "source-generate", "move-recreate", "db-start" };
        private readonly string action, target, kind, name, folder;
        private readonly string[] values = Array.Empty<string>();
        private readonly DirectDelete selection;
        private byte[] content;
        internal string Summary => action + " " + target + " " + string.Join(" ", (action == "plc-set" || action == "db-start" ?
            values.Take(1) : values).Select(Uri.EscapeDataString)) + (action == "move-recreate" ?
            "\r\n将导出并删除原对象，在目标组重建。内部对象标识可能改变，未验证外部引用。" : "");
        internal string ConfirmationValue => action == "plc-set" || action == "db-start" ? "\r\n拟写入值   " + values[1] : "";
        internal bool Writes => action != "plc-list" && action != "plc-show";
        internal static bool Handles(string command) => Commands.Contains(command);
        internal static ProgramOps Parse(string command, string[] rest) => new ProgramOps(command, rest);

        private static bool Safe(string text) => !string.IsNullOrWhiteSpace(text) && text == text.Trim() &&
            !text.Any(ImportSyntax.UnsafeChar) && !text.StartsWith("--", StringComparison.Ordinal);
        private static bool Name(string text) => Safe(text) && text != "." && text != ".." &&
            text.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"' }) < 0;
        private static void Require(bool ok)
        {
            if (!ok) throw new ArgumentException("请核对操作、对象路径和参数。使用 help 查看 plc-create、plc-set 等命令格式。");
        }

        private ProgramOps(string cmd, string[] args)
        {
            Require(Handles(cmd) && args.All(Safe));
            action = cmd;
            if (cmd == "plc-list") { Require(args.Length == 0); return; }
            Require(args.Length > 0);
            target = args[0];
            var fields = target.Split(':');
            kind = fields[0];
            values = args.Skip(1).ToArray();
            bool group = Groups.Contains(kind), item = kind == "Constant" || kind == "Tag";
            bool extra = group || kind == "Table" || kind == "Constant" || kind == "Source" || kind == "Member";
            if (extra || (cmd == "plc-create" && kind == "Tag"))
            {
                Require(fields.Length == (item ? 3 : kind == "Member" ? 5 : 2));
                if (kind == "Member")
                {
                    Require(fields[1] == "GlobalDB" || fields[1] == "InstanceDB");
                    selection = DirectDelete.Parse(new[] { "--object", string.Join(":", fields.Skip(1).Take(3)) });
                    Require(Safe(fields[4]) && fields[4].IndexOfAny(new[] { '*', '?' }) < 0);
                    name = fields[4];
                }
                else
                {
                    var path = fields[1].Split('/');
                    Require(path.All(Name));
                    name = item ? fields[2] : path.Last();
                    Require(Name(name));
                    folder = item ? fields[1] : string.Join("/", path.Take(path.Length - 1));
                }
            }
            else selection = DirectDelete.Parse(new[] { "--object", target });
            switch (cmd)
            {
                case "db-start":
                    Require(kind == "GlobalDB" && fields.Length == 3 && values.Length == 2 && values[0].Split('/').All(Name));
                    break;
                case "move-recreate":
                    Require(selection != null && (kind == "UDT" || (!extra && kind != "Tag" && fields.Length == 3))
                        && values.Length == 1 && (values[0] == "/" || values[0].Split('/').All(Name)));
                    folder = values[0] == "/" ? "" : values[0];
                    break;
                case "plc-create":
                    if (kind == "FB" || kind == "InstanceDB")
                    {
                        Require(fields.Length == 3 && (values.Length == 1 || values.Length == 2));
                        if (kind == "FB") Require(new[] { "SCL", "LAD", "FBD", "STL" }.Contains(values[0]));
                        else Require(Name(values[0]));
                        if (values.Length == 2) Require(values[1].Split('/').All(Name));
                        folder = values.ElementAtOrDefault(1) ?? "";
                        name = fields[2];
                    }
                    else Require(((group || kind == "Table") && values.Length == 0) || (item && values.Length == 2));
                    break;
                case "source-add":
                    Require(kind == "Source" && values.Length == 1);
                    string extension = Path.GetExtension(name).ToLowerInvariant();
                    Require(extension == ".scl" || extension == ".udt");
                    ImportSyntax.Parse(extension.Substring(1) + ":" + values[0]);
                    break;
                case "source-generate": Require(kind == "Source" && values.Length == 0); break;
                case "plc-remove": Require(extra && kind != "Member" && values.Length == 0); break;
                case "plc-show": Require(values.Length == 0); break;
                case "rename": Require(kind != "Member" && kind != "Source" && values.Length == 1 && Name(values[0])); break;
                case "plc-set":
                    Require(kind != "Source" && values.Length == 2 && Name(values[0]) &&
                        !values[0].Equals("Name", StringComparison.OrdinalIgnoreCase));
                    break;
            }
        }

        internal string Capture(Policy p)
        {
            if (action != "source-add") return "";
            var spec = ImportSyntax.Parse(Path.GetExtension(name).Substring(1).ToLowerInvariant() + ":" + values[0]);
            content = File.ReadAllBytes(Imports.InputPath(p.Sources(), spec.Parts));
            if (content.Length == 0) throw new InvalidDataException("源文件为空。");
            using (var hash = SHA256.Create())
                return "\r\nSource SHA256=" + BitConverter.ToString(hash.ComputeHash(content)).Replace("-", "");
        }

        private static T Group<T>(T root, string path, Func<T, IEnumerable<T>> groups, Func<T, string> key)
        {
            foreach (var part in path.Length == 0 ? Array.Empty<string>() : path.Split('/'))
                root = groups(root).Single(child => key(child) == part);
            return root;
        }

        private static string Join(string a, string b) => a.Length == 0 ? b : a + "/" + b;
        private static void List(PlcSoftware plc, Action check)
        {
            void Walk<T>(T parent, string scope, string path, Func<T, IEnumerable<T>> children, Func<T,string> key, Action<T,string> show)
            {
                check();
                if (path.Length > 0) Console.WriteLine(scope + ":" + path);
                show(parent, path);
                foreach (var child in children(parent)) Walk(child, scope, Join(path, key(child)), children, key, show);
            }
            Walk<PlcBlockGroup>(plc.BlockGroup, "BlockGroup", "", g => g.Groups, g => g.Name, (g, path) => {
                foreach (var b in g.Blocks) Console.WriteLine($"{b.GetType().Name}:{b.Number}:{b.Name}\t{path}");
            });
            Walk<PlcTypeGroup>(plc.TypeGroup, "TypeGroup", "", g => g.Groups, g => g.Name, (g, path) => {
                foreach (var t in g.Types) Console.WriteLine($"UDT:{t.Name}\t{path}");
            });
            Walk<PlcTagTableGroup>(plc.TagTableGroup, "TagGroup", "", g => g.Groups, g => g.Name, (g, path) => {
                foreach (var table in g.TagTables)
                {
                    string id = Join(path, table.Name);
                    Console.WriteLine("Table:" + id);
                    foreach (var tag in table.Tags) Console.WriteLine($"Tag:{id}:{tag.Name}\t{tag.DataTypeName}\t{tag.LogicalAddress}");
                    foreach (var c in table.UserConstants) Console.WriteLine($"Constant:{id}:{c.Name}\t{c.DataTypeName}");
                }
            });
            Walk<PlcExternalSourceGroup>(plc.ExternalSourceGroup, "SourceGroup", "", g => g.Groups, g => g.Name, (g, path) => {
                foreach (var src in g.ExternalSources) Console.WriteLine("Source:" + Join(path, src.Name));
            });
        }

        private void Attributes(IEngineeringObject obj, Action guard)
        {
            var infos = obj.GetAttributeInfos();
            if (action == "plc-show")
            {
                foreach (var info in infos)
                {
                    string text = "-";
                    if (HardwareOps.Sensitive(info.Name)) text = "[hidden]";
                    else if ((info.AccessMode & EngineeringAttributeAccessMode.Read) != 0)
                        try { text = HardwareOps.ValueText(obj.GetAttribute(info.Name)); }
                        catch (Exception e) { text = "Unavailable=" + e.GetType().Name; }
                    Console.WriteLine($"{info.Name}\t{info.AccessMode}\t{text}");
                }
                if (obj is DataBlock db)
                    foreach (var field in db.Interface.Members)
                        Console.WriteLine("Member:" + target + ":" + field.Name);
                return;
            }
            string key = action == "rename" ? "Name" : values[0];
            var attribute = infos.SingleOrDefault(a => a.Name == key);
            if (attribute == null || attribute.AccessMode != EngineeringAttributeAccessMode.ReadWrite)
                throw new InvalidOperationException("未公开可读写属性 " + key);
            var previous = obj.GetAttribute(key);
            if (previous == null) throw new InvalidDataException("无法确认属性类型 " + key);
            object value = HardwareOps.ParseValue(previous.GetType(), values.Last());
            guard();
            obj.SetAttribute(key, value);
            if (!ValueEqual(obj.GetAttribute(key), value)) throw new InvalidDataException("属性回读不匹配 " + key);
        }

        internal static bool ValueEqual(object read, object expected) => expected is byte[] bytes ?
            read is byte[] actual && bytes.SequenceEqual(actual) : Equals(read, expected);

        internal void Execute(PlcSoftware plc, Action guard, Action<string> report)
        {
            guard();
            if (action == "plc-list") { List(plc, guard); return; }
            bool create = action == "plc-create", remove = action == "plc-remove";
            PlcBlockGroup Blocks() => Group<PlcBlockGroup>(plc.BlockGroup, folder, g => g.Groups, g => g.Name);
            PlcTypeGroup Types() => Group<PlcTypeGroup>(plc.TypeGroup, folder, g => g.Groups, g => g.Name);
            PlcExternalSourceGroup Sources() => Group<PlcExternalSourceGroup>(plc.ExternalSourceGroup, folder, g => g.Groups, g => g.Name);
            PlcTagTableGroup Tables(string path) => Group<PlcTagTableGroup>(plc.TagTableGroup, path, g => g.Groups, g => g.Name);
            void Exact(string actual)
            {
                if (actual != name) throw new InvalidDataException("目标名称不符 " + target);
            }
            void Entry<T>(T obj, Func<T,string> key, Func<bool> empty, Action delete) where T : class, IEngineeringObject
            {
                if (obj == null) throw new InvalidDataException("未找到 " + target);
                Exact(key(obj));
                if (create) return;
                if (!remove) { Attributes(obj, guard); return; }
                if (!empty()) throw new InvalidOperationException("删除范围包含未指定对象或受保护的表。");
                guard();
                delete();
            }
            report($"Action={action} Target={Uri.EscapeDataString(target)}");
            if (create && (kind == "FB" || kind == "InstanceDB"))
            {
                int number = int.Parse(target.Split(':')[1], CultureInfo.InvariantCulture);
                var blocks = Blocks().Blocks;
                guard();
                PlcBlock result = kind == "FB" ? (PlcBlock)blocks.CreateFB(name, false, number,
                    (ProgrammingLanguage)Enum.Parse(typeof(ProgrammingLanguage), values[0])) :
                    blocks.CreateInstanceDB(name, false, number, values[0]);
                Exact(result.Name);
                if (result.Number != number || (result is InstanceDB db && db.InstanceOfName != values[0]))
                    throw new InvalidDataException("新增块编号或实例归属不匹配。");
            }
            else if (selection != null)
                selection.Visit(plc, guard, (id, obj) => {
                    if (action == "db-start" || action == "move-recreate")
                    {
                        Reimport(plc, obj, guard, report);
                        return;
                    }
                    if (kind == "Member")
                        obj = ((DataBlock)obj).Interface.Members.Single(m => m.Name == name);
                    Attributes((IEngineeringObject)obj, guard);
                }, Writes);
            else if (kind == "BlockGroup")
            {
                var groups = Blocks().Groups;
                var g = create ? groups.Create(name) : groups.Find(name);
                Entry(g, x => x.Name, () => !g.Blocks.Any() && !g.Groups.Any(), () => g.Delete());
            }
            else if (kind == "TypeGroup")
            {
                var groups = Types().Groups;
                var g = create ? groups.Create(name) : groups.Find(name);
                Entry(g, x => x.Name, () => !g.Types.Any() && !g.Groups.Any() && !g.Documents.Any(), () => g.Delete());
            }
            else if (kind == "TagGroup")
            {
                var groups = Tables(folder).Groups;
                var g = create ? groups.Create(name) : groups.Find(name);
                Entry(g, x => x.Name, () => !g.TagTables.Any() && !g.Groups.Any(), () => g.Delete());
            }
            else if (kind == "SourceGroup")
            {
                var groups = Sources().Groups;
                var g = create ? groups.Create(name) : groups.Find(name);
                Entry(g, x => x.Name, () => !g.ExternalSources.Any() && !g.Groups.Any(), () => g.Delete());
            }
            else if (kind == "Source")
            {
                var sources = Sources().ExternalSources;
                if (action == "source-add")
                {
                    if (content == null) throw new InvalidOperationException("未捕获源文件。");
                    var dir = Paths.NewFolder(Portal.OutputRoot("Imports").FullName, Guid.NewGuid().ToString("N"));
                    string file = Path.Combine(dir.FullName, "source" + Path.GetExtension(name));
                    using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        stream.Write(content, 0, content.Length);
                    Paths.RejectLink(file);
                    using (File.OpenRead(file))
                    {
                        if (!File.ReadAllBytes(file).SequenceEqual(content)) throw new IOException("暂存源已变化。");
                        guard();
                        Exact(sources.CreateFromFile(name, file).Name);
                    }
                }
                else
                {
                    var src = sources.Single(s => s.Name == name);
                    if (action == "source-generate")
                    {
                        guard();
                        var output = src.GenerateBlocksFromSource(GenerateBlockOption.None);
                        foreach (var obj in output) report("Generated=" + obj.GetType().Name + " Name=" + ((IEngineeringObject)obj).GetAttribute("Name"));
                    }
                    else Entry(src, x => x.Name, () => true, () => src.Delete());
                }
            }
            else if (kind == "Table")
            {
                var tables = Tables(folder).TagTables;
                var t = create ? tables.Create(name) : tables.Find(name);
                Entry(t, x => x.Name, () => !t.IsDefault && !t.Tags.Any() && !t.UserConstants.Any() && !t.SystemConstants.Any(), () => t.Delete());
            }
            else
            {
                var path = folder.Split('/');
                var table = Tables(string.Join("/", path.Take(path.Length - 1))).TagTables.Single(t => t.Name == path.Last());
                if (kind == "Tag" && create)
                {
                    var tag = table.Tags.Create(name, values[0], values[1]);
                    Exact(tag.Name);
                    report($"Type={tag.DataTypeName} Address={tag.LogicalAddress}");
                }
                else if (kind == "Constant")
                {
                    var constants = table.UserConstants;
                    var c = create ? constants.Create(name, values[0], values[1]) : constants.Find(name);
                    Entry(c, x => x.Name, () => true, () => c.Delete());
                }
                else throw new InvalidOperationException("不支持该对象。");
            }
            guard();
            report($"Action={action} Target={Uri.EscapeDataString(target)} Returned=True");
        }
    }
}
