using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.CrossReference;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

namespace OpennessDesk
{
    // Parse effects before checking permissions. These commands never invoke
    // archive, trial, reviewed retirement, download or an implicit compile.
    internal sealed class BridgeRequest
    {
        internal readonly string Command, Title, Summary, CompileScope;
        internal readonly bool Save;
        internal readonly string[] Inputs = Array.Empty<string>();
        internal readonly DirectDelete Selection;
        internal readonly string[] Permissions;

        internal static bool Supports(string command) => command == "import" || command == "delete" ||
            command == "compile-only" || command == "save" || command == "references";

        internal BridgeRequest(string command, string plc, string[] args)
        {
            if (string.IsNullOrWhiteSpace(plc)) throw new ArgumentException(command + " 必须用 --plc 指定软件名称。");
            Command = command;
            var required = new List<string>();
            bool saveOption = args.FirstOrDefault() == "--save";
            if (saveOption)
            {
                if (command == "references" || command == "save") throw new ArgumentException("此命令不接受 --save。");
                args = args.Skip(1).ToArray();
            }
            Save = saveOption || command == "save";
            switch (command)
            {
                case "import":
                    if (args.Length == 0 || args.Any(s => s.StartsWith("--", StringComparison.Ordinal)))
                        throw new ArgumentException("import --plc <名称> [--save] <输入...> 仅按指定顺序导入。");
                    Inputs = args;
                    required.AddRange(args.Select(s => ImportSyntax.WritePermission(ImportSyntax.Parse(s).Kind)).Distinct());
                    Title = "直接导入原工程";
                    break;
                case "references":
                    Selection = DirectDelete.Parse(args);
                    required.Add("status");
                    Title = "读取交叉引用";
                    break;
                case "delete":
                    Selection = DirectDelete.Parse(args);
                    required.Add("code-edit");
                    Title = "直接删除原工程对象";
                    break;
                case "compile-only":
                    if (args.Length > 1 || (args.Length == 1 && args[0] != "--hardware" && args[0] != "--types"))
                        throw new ArgumentException("compile-only --plc <名称> [--save] [--types | --hardware]");
                    CompileScope = args.Length == 0 ? "PlcSoftware" : args[0] == "--types" ? "TypeGroup" : "CPU.DeviceItem";
                    required.Add("compile");
                    Title = "原工程编译 " + CompileScope;
                    break;
                case "save":
                    if (args.Length != 0) throw new ArgumentException("save --plc <名称> 不接受额外选项。");
                    Title = "保存整个原工程";
                    break;
                default: throw new ArgumentException("未知的直接命令。");
            }
            if (Save) required.Add("save");
            Permissions = required.ToArray();
            Summary = Title + (command == "references" ? "\r\n只读取，不修改。\r\n" + Selection.Objects :
                command == "save" ? "\r\n保存此工程中所有未保存的修改，包括其他 PLC 和手动编辑。" :
                (Save ? "\r\n成功后保存整个工程。开始时如有未保存的修改则停止。" : "\r\n操作当前打开的原工程，不保存。") +
                "\r\n不自动归档、试编副本或下载。" + (Selection == null ? "" : "\r\n" + Selection.Summary));
        }

        internal void ValidateStart(bool modified, Imports batch)
        {
            if ((Command == "import") != (batch != null) || batch?.Retirement != null ||
                (batch != null && (batch.Count == 0 || batch.TypeCount != 0)))
                throw new UnauthorizedAccessException("直接命令与本次输入不符。");
            if (modified && Save && Command != "save")
                throw new InvalidOperationException("已有未保存修改，--save 不会一并保存。请先核对当前工程。");
        }
    }

    internal sealed partial class Portal
    {
        private void RunBridge(Request request, Imports inputs, ExclusiveAccess access, Action check)
        {
            var plan = request.Bridge;
            void Guard()
            {
                check();
                Offline();
                if (sw.Name != request.PlcName) throw new UnauthorizedAccessException("PLC 目标已变化。");
            }
            void Report(string text)
            {
                Paths.Log(request.Command, text);
                Console.WriteLine(text);
            }
            Guard();
            plan.ValidateStart(project.IsModified, inputs);
            inputs?.RequirePermissions(request);
            var run = new ImportRun(false, () => project.IsModified, Report);
            try
            {
                run.Mark("Direct", $" Command={plan.Command} PLC={sw.Name} SaveRequested={plan.Save}");
                switch (plan.Command)
                {
                    case "references":
                        plan.Selection.Visit(sw, Guard, (id, obj) => PrintReferences(id, obj, Guard));
                        break;
                    case "delete":
                        run.DirectDelete(Guard, part => access.Transaction(project, "OpennessDesk " + part),
                            () => plan.Selection.Execute(sw, Guard, Report), tx => tx.CanCommit, tx => tx.CommitOnDispose());
                        break;
                    case "import":
                        var folder = Paths.NewFolder(OutputRoot("Imports").FullName, Guid.NewGuid().ToString("N"));
                        run.Import(inputs, Guard, part => access.Transaction(project, "OpennessDesk import " + part),
                            (start, end) => inputs.Apply(sw, folder, start, end, run, Guard),
                            tx => tx.CanCommit, tx => tx.CommitOnDispose(),
                            () => { throw new InvalidOperationException("直接导入不含编译。"); });
                        break;
                    case "compile-only":
                        run.Stage = "Compile";
                        Guard();
                        var compiler = plan.CompileScope == "TypeGroup" ? TypeCompiler() :
                            plan.CompileScope == "CPU.DeviceItem" ? cpu.GetService<ICompilable>() :
                            sw.GetService<ICompilable>();
                        if (compiler == null) throw new InvalidOperationException("缺少编译服务 " + plan.CompileScope);
                        var result = compiler.Compile();
                        Report($"CompileScope={plan.CompileScope} PLC={sw.Name} State={result.State} " +
                            $"errors={result.ErrorCount} warnings={result.WarningCount}");
                        Messages(result.Messages);
                        if (result.State == CompilerResultState.Error || result.ErrorCount != 0)
                            throw new InvalidOperationException("编译失败，未调用保存。");
                        break;
                    case "save": break;
                    default: throw new UnauthorizedAccessException("直接命令无效。");
                }
                Guard();
                if (plan.Save)
                {
                    run.Mark("BeforeSave");
                    run.Save(Guard, project.Save, () => Offline(true));
                    RecordSave();
                }
                run.Mark("DirectCompleted");
            }
            catch (Exception ex)
            {
                run.Failed(ex);
                throw;
            }
        }

        // Report the service's own direction, member hierarchy and locations.
        // The caller decides how to interpret them. Missing evidence is explicit.
        private static void PrintReferences(string id, object obj, Action guard)
        {
            var service = obj is PlcType t ? t.GetService<CrossReferenceService>() :
                obj is PlcTag tag ? tag.GetService<CrossReferenceService>() :
                ((PlcBlock)obj).GetService<CrossReferenceService>();
            if (service == null) throw new InvalidOperationException("缺少交叉引用服务 " + id);
            var roots = service.GetCrossReferences(CrossReferenceFilter.AllObjects)?.Sources;
            if (roots == null || roots.Count != 1 || !obj.Equals(roots[0].UnderlyingObject))
                throw new InvalidDataException("交叉引用根对象不唯一或与目标不符 " + id);
            string F(string value) => Uri.EscapeDataString(value ?? "");
            string query = "Query=" + F(id);
            int count = 0, locations = 0;
            void Write(SourceObject source, string parent)
            {
                string path = parent + F(source.Name);
                foreach (var peer in source.References)
                {
                    count++;
                    string head = $"{query} Source={path} SourceDevice={F(source.Device)} Device={F(peer.Device)} " +
                        $"Name={F(peer.Name)} TypeName={F(peer.TypeName)} Underlying={peer.UnderlyingObject?.GetType().Name ?? "-"}";
                    if (peer.Locations.Count == 0) Console.WriteLine(head + " Locations=0");
                    foreach (var l in peer.Locations)
                    {
                        locations++;
                        Console.WriteLine($"{head} ReferenceType={l.ReferenceType} Access={l.Access} Location={F(l.Name)} " +
                            $"ReferenceLocation={F(l.ReferenceLocation)} Address={F(l.Address)} " +
                            $"ReferencedAs={l.ReferencedAs?.GetType().Name ?? "-"} AliasName={F(l.ReferencedAsName)}");
                    }
                }
                foreach (var child in source.Children) Write(child, path + "/");
            }
            Write(roots[0], "");
            guard();
            Console.WriteLine($"{query} References={count} Locations={locations} Complete=True");
        }
    }
}
