using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckProgramOps(string folder)
        {
            var p = new Policy { Project = Path.Combine(folder, "Example.ap21"), SourceRoot = folder };
            p.SetPlcs(new[] { new PlcInfo("Line", "Sample CPU") }, "Line");
            Request Make(string input)
            {
                string[] parts = input.Split(' ');
                return new Request(new[] { parts[0], "--plc", "Line" }.Concat(parts.Skip(1)).ToArray());
            }
            foreach (var cmd in new[] { "plc-list", "plc-show FB:5:Example", "plc-show Table:Group/Table",
                "plc-show Member:GlobalDB:10:Data:Limit", "plc-show Constant:Group/Table:Max", "plc-show Source:Src/File.scl",
                "plc-show UDT:Struct", "references --object FB:5", "archive", "status", "export", "hw-tree", "hw-subnets" })
            {
                var req = Make(cmd);
                Check(!req.RequiredFor(p).Any() && !req.NeedsConfirmation(p, 0), "free bound read " + cmd);
            }
            foreach (string cmd in new[] { "move-recreate GlobalDB:4:Data Archive", "move-recreate UDT:Frame /",
                "db-start GlobalDB:1:Data Config/Mode 3", "plc-create BlockGroup:Group/Sub", "plc-create TypeGroup:Types",
                "plc-create TagGroup:IO", "plc-create SourceGroup:Sources", "plc-create Table:IO/Inputs",
                "plc-create FB:3:Valve SCL", "plc-create InstanceDB:7:State Valve Group/Sub",
                "plc-create Tag:IO/Inputs:Switch Bool %I0.0", "plc-create Constant:IO/Inputs:Max Int 10",
                "plc-set Tag:IO/Inputs:Switch LogicalAddress %I0.1", "plc-set Member:GlobalDB:10:Data:Limit StartValue 5",
                "plc-set FC:7 HeaderAuthor Example", "rename UDT:State NewState", "rename FB:5:Unit NewUnit",
                "rename Constant:Inputs:Samples Count", "plc-remove BlockGroup:Old", "plc-remove Table:Old",
                "plc-remove Source:Sources/Unit.scl", "source-add Source:Sources/Unit.scl Input.scl",
                "source-generate Source:Sources/Unit.scl", "delete --object Tag:IO/Inputs:Switch" })
            {
                foreach (var s in new[] { cmd, cmd.Insert(cmd.IndexOf(' '), " --save") })
                {
                    var request = Make(s);
                    Check(request.RequiredFor(p).Single().Key == "program" && !request.Download, "domain " + s);
                    p.Modes["program"] = Mode.Deny;
                    Reject<UnauthorizedAccessException>(() => request.NeedsConfirmation(p, 0));
                    p.Modes["program"] = Mode.Ask;
                    Check(request.NeedsConfirmation(p, 0), "ask " + s);
                    p.Modes["program"] = Mode.Allow;
                    Check(!request.NeedsConfirmation(p, 0) && !request.NeedsConfirmation(p, 1), "repeat without prompt " + s);
                }
            }
            foreach (var bad in new[] { "move-recreate FB:1 /", "move-recreate Tag:Table:T IO", "move-recreate UDT:T ../IO",
                "db-start InstanceDB:1:State Flag true", "db-start GlobalDB:1:Data A//B 2", "apply --bound scl:Code.scl",
                "delete --bound --object FC:1", "plc-list --save", "plc-show --save Table:Data", "plc-show Source:../Unit.scl",
                "plc-create FB:5 SCL", "plc-create FB:5:X F_SCL", "plc-create Tag:Bad:Name Bool", "plc-create GlobalDB:5:Data",
                "plc-create Table:IO//Table", "plc-create Table:../IO", "plc-create Constant:IO:C INT 2 extra",
                "plc-remove FB:1:One", "plc-remove Tag:Table:Some", "plc-remove BlockGroup:*", "plc-remove Table:.",
                "rename UDT:Old ../New", "rename Member:GlobalDB:7:Data:Max New", "plc-set FB:1 Name New",
                "plc-set Table:Symbols --save 1", "plc-show Member:FB:1:Test:Field", "source-add Source:Unit.scl ../Input.scl",
                "source-add Source:Unit.scl Input.udt", "source-generate BlockGroup:Group", "compile-only --object Tag:Table:Name" })
                Reject<ArgumentException>(() => Make(bad));
            var compile = Make("compile-only --save --object FB:5:Unit");
            Check(compile.RequiredFor(p).Single().Key == "deploy" && compile.Bridge.CompileScope == "Object" &&
                !compile.Bridge.Summary.Contains("直接删除"), "single object compile never changes scope");
            string file = Path.Combine(folder, "BoundSource.scl");
            Check(ProgramOps.ValueEqual(new byte[] { 1, 2 }, new byte[] { 1, 2 }) &&
                !ProgramOps.ValueEqual(new byte[] { 1, 2 }, new byte[] { 1, 3 }), "binary readback by content");
            string xml = "<Document><SW.Blocks.GlobalDB><AttributeList><Name>Data</Name><Number>1</Number>" +
                "<Interface><Sections xmlns='http://www.siemens.com/automation/Openness/SW/Interface/v5'>" +
                "<Section Name='Static'><Member Name='Config' Datatype='Struct'><Member Name='Mode' Datatype='Int'>" +
                "<StartValue>0</StartValue></Member></Member><Member Name='Mode' Datatype='Int'><StartValue>1</StartValue>" +
                "</Member></Section></Sections></Interface></AttributeList></SW.Blocks.GlobalDB></Document>";
            var editor = Make("db-start GlobalDB:1:Data Config/Mode 7").Bridge.ProgramEdit;
            var doc = XDocument.Parse(xml);
            editor.SetStart(doc);
            Check(XNode.DeepEquals(doc, XDocument.Parse(xml.Replace(">0<", ">7<"))), "change one exact DB member");
            foreach (var wrong in new[] { xml.Replace(">1</Number>", ">2</Number>"), xml.Replace(">Data<", ">Other<"),
                xml.Replace("Name='Config'", "Name='Different'"), xml.Replace("Datatype='Int'", ""),
                xml.Replace("</Document>", "<SW.Blocks.FB/></Document>"), xml.Replace("StartValue>0", "StartValue><X/>") })
                Reject<InvalidDataException>(() => editor.SetStart(XDocument.Parse(wrong)));
            File.WriteAllText(file, "FUNCTION_BLOCK \"Demo\"\nBEGIN\nEND_FUNCTION_BLOCK", Encoding.UTF8);
            var source = Make("source-add Source:Demo.scl BoundSource.scl").Bridge.ProgramEdit;
            string first = source.Capture(p);
            File.AppendAllText(file, "\n");
            Check(first.Contains("SHA256=") && first != Make("source-add Source:Demo.scl BoundSource.scl").Bridge.ProgramEdit.Capture(p),
                "source digest follows captured bytes");
        }
    }
}
