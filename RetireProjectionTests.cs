using System;
using System.IO;
using System.Text;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckRetireProjection()
        {
            var db = new RetireBlock("LatchState", "InstanceDB", 32, "", "Latch", "d");
            var fb = new RetireBlock("Latch", "FB", 8, "", null, "f");
            const string decl = "<Member Name='Memo' Datatype='Bool'/>";
            const string field = "\"LatchState\".Memo";
            const string local = "<Access Scope='LocalVariable'><Symbol><Component Name='Memo'/></Symbol></Access>";
            const string assign = "<Blank Num='1'/><Token Text=':='/><Blank Num='1'/>";
            const string end = "<Token Text=';'/>";
            const string start = "<Blank Num='1'/><LineComment><Text> #Memo := 7 </Text></LineComment><NewLine Num='2'/>";
            const string body = start + "<Blank Num='2'/>" + local + assign + local + end; //   #Memo := #Memo;
            const string unit = "<SW.Blocks.CompileUnit><AttributeList><ProgrammingLanguage>SCL</ProgrammingLanguage>" +
                "<NetworkSource><StructuredText xmlns='http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v4'>" +
                body + "</StructuredText></NetworkSource></AttributeList></SW.Blocks.CompileUnit>";
            const string api = "<Document><Engineering version='V21'/>";
            const string members = "<Interface><Sections xmlns='http://www.siemens.com/automation/Openness/SW/Interface/v5'>" +
                "<Section Name='Static'>" + decl + "</Section></Sections></Interface>";
            const string dbXml = api + "<SW.Blocks.InstanceDB><AttributeList><Name>LatchState</Name><Number>32</Number>" +
                "<InstanceOfName>Latch</InstanceOfName><InstanceOfType>FB</InstanceOfType><ProgrammingLanguage>DB</ProgrammingLanguage>" +
                members + "</AttributeList></SW.Blocks.InstanceDB></Document>";
            const string fbXml = api + "<SW.Blocks.FB><AttributeList><Name>Latch</Name><Number>8</Number>" +
                "<MemoryLayout>Optimized</MemoryLayout><ProgrammingLanguage>SCL</ProgrammingLanguage>" +
                members + "</AttributeList><ObjectList>" + unit + "</ObjectList></SW.Blocks.FB></Document>";
            RetireProjection Load(string dbText, string fbText)
            {
                using (var d = new MemoryStream(Encoding.UTF8.GetBytes(dbText)))
                using (var f = new MemoryStream(Encoding.UTF8.GetBytes(fbText)))
                    return RetireProjection.Load(db, fb, d, f);
            }
            const string read = "@Latch ▶ Ln: 3   Cl: 12", write = "@Latch ▶ Ln: 3   Cl: 3";
            var evidence = Load(dbXml, fbXml);
            Check(evidence.Prove(field, "Memo", read, "Read").Contains("Owner=FB#8 Instance=InstanceDB#32") &&
                evidence.Prove(field, "Memo", write, "Write").Contains("Ln=3 Cl=3 Access=Write"),
                "separate structured static read and write locations on one line");
            foreach (var location in new[] { null, "", "@Latch ▶ Ln: 1   Cl: 3", "@Latch ▶ Ln: 3   Cl: 13", write,
                "@Another ▶ Ln: 3   Cl: 12", read + " extra", read + "\n", read + read, "@Latch ▶ Ln: 3   Cl: 012" })
                Reject<InvalidDataException>(() => evidence.Prove(field, "Memo", location, "Read"));
            foreach (var access in new[] { null, "", "Write", "ReadWrite", "Unknown", "Call" })
                Reject<InvalidDataException>(() => evidence.Prove(field, "Memo", read, access));
            foreach (var alias in new[] { null, "", "memo", "#Memo", "Memo.Item", "Memo\n" })
                Reject<InvalidDataException>(() => evidence.Prove(field, alias, read, "Read"));
            foreach (var source in new[] { "Memo", "LatchState.Memo", "\"Other\".Memo", "\"LatchState\".Sub.Memo" })
                Reject<InvalidDataException>(() => evidence.Prove(source, "Memo", read, "Read"));
            foreach (var invalid in new[] { dbXml.Replace("32", "33"), dbXml.Replace("LatchState", "Other"),
                dbXml.Replace(">Latch<", ">Other<"), dbXml.Replace(">FB<", ">UDT<"), dbXml.Replace("V21", "V20"),
                dbXml.Replace("Bool", "Byte"), dbXml.Replace("Static", "Input"), dbXml.Replace(decl, ""),
                dbXml.Replace(decl, decl + decl.Replace("Memo", "memo")), dbXml.Replace("Interface/v5", "Interface/v4") })
                Reject<InvalidDataException>(() => Load(invalid, fbXml).Prove(field, "Memo", read, "Read"));
            foreach (var invalid in new[] { fbXml.Replace("Optimized", "Standard"), fbXml.Replace("SCL", "LAD"),
                fbXml.Replace(">8<", ">9<"), fbXml.Replace(">Latch<", ">Other<"), fbXml.Replace(unit, unit + unit),
                fbXml.Replace("StructuredText/v4", "StructuredText/v3"), fbXml.Replace("Static", "Temp"),
                fbXml.Replace("Static", "Output"), fbXml.Replace("Bool", "Byte"), fbXml.Replace("Memo", "memo"),
                fbXml.Replace("LocalVariable", "GlobalVariable"), fbXml.Replace("LocalVariable", "Unknown"),
                fbXml.Replace("<NewLine Num='2'/>", ""), fbXml.Replace(start, start + "<Unknown/>"),
                fbXml.Replace("<Blank Num='2'/>", "<Blank Num='0'/>"), fbXml.Replace("Num='2'", "Num='999999999'"),
                fbXml.Replace("</Symbol>", "<Token Text='.'/><Component Name='Bit'/></Symbol>"),
                fbXml.Replace("Name='Memo'/>", "Name='Memo'><BooleanAttribute Name='HasQuotes'>true</BooleanAttribute></Component>"),
                fbXml.Replace(body, body + "<Access Scope='GlobalVariable'><Symbol><Component Name='LatchState'/>" +
                    "<Token Text='.'/><Component Name='Memo'/></Symbol></Access>"),
                "<!DOCTYPE Document [<!ENTITY x 'unused'>]>" + fbXml, "<Document/>", "<Document>" })
                Reject<InvalidDataException>(() => Load(dbXml, invalid).Prove(field, "Memo", read, "Read"));

            const string fc = "<Access Scope='Call'><CallInfo BlockType='FC'><Instance Scope='GlobalVariable'>" +
                "<Component Name='Filter'/></Instance><Token Text='('/><Parameter Name='Arg'>" + assign + local +
                "</Parameter><Token Text=','/><NewLine Num='1'/><Blank Num='3'/><Parameter Name='Next'>" + assign + local +
                "</Parameter><Token Text=')'/></CallInfo></Access>";
            var parameters = Load(dbXml, fbXml.Replace(body, fc + end));
            Check(parameters.Prove(field, "Memo", "@Latch ▶ Ln: 1 Cl: 17", "Read").Contains("Cl=17") &&
                parameters.Prove(field, "Memo", "@Latch ▶ Ln: 2 Cl: 12", "Read").Contains("Cl=12"),
                "FC named arguments preserve columns across line breaks");
            Reject<InvalidDataException>(() => Load(dbXml, fbXml.Replace(body, fc.Replace("BlockType='FC'", "BlockType='FB'"))));
            Reject<InvalidDataException>(() => Load(dbXml, fbXml.Replace(body, fc.Replace(assign, "<Blank Num='4'/>")))
                .Prove(field, "Memo", "@Latch ▶ Ln: 1 Cl: 17", "Read"));
            Reject<InvalidDataException>(() => Load(dbXml, fbXml.Replace(body, "<NamelessParameter>" + local + "</NamelessParameter>"))
                .Prove(field, "Memo", "@Latch ▶ Ln: 1 Cl: 1", "Read"));

            const string record = "<Member Name='Pack' Datatype='&quot;Packet&quot;'><Sections><Section Name='None'>" +
                "<Member Name='Bin' Datatype='Byte'/></Section></Sections></Member>";
            const string nested = "<Access Scope='LocalVariable'><Symbol><Component Name='Pack'/>" +
                "<Token Text='.'/><Component Name='Bin'/></Symbol></Access>";
            const string nestedName = "\"LatchState\".Pack.Bin";
            const string atLeaf = "@Latch ▶ Ln: 1 Cl: 7";
            const string nestedBody = nested + assign + nested + end; // #Pack.Bin := #Pack.Bin;
            string outputDb = dbXml.Replace("Static", "Output").Replace(decl, record);
            string outputFb = fbXml.Replace("Static", "Output").Replace(decl, record).Replace(body, nestedBody);
            var outputs = Load(outputDb, outputFb);
            Check(outputs.Prove(nestedName, "Pack.Bin", atLeaf, "Write").Contains("Section=Output") &&
                outputs.Prove(nestedName, "Pack.Bin", "@Latch ▶ Ln: 1 Cl: 20", "Read").Contains("DataType=Byte"),
                "nested output references use final component, exact type and access direction");
            Check(Load(outputDb.Replace("Output", "Static"), outputFb.Replace("Output", "Static"))
                .Prove(nestedName, "Pack.Bin", atLeaf, "Write").Contains("Section=Static"), "nested static");
            Check(Load(dbXml.Replace("Static", "Output"), fbXml.Replace("Static", "Output"))
                .Prove(field, "Memo", write, "Write").Contains("Section=Output"), "scalar output");
            Reject<InvalidDataException>(() => outputs.Prove(nestedName, "Pack.Bin", "@Latch ▶ Ln: 1 Cl: 1", "Write"));
            Reject<InvalidDataException>(() => outputs.Prove("\"LatchState\".Pack", "Pack", "@Latch ▶ Ln: 1 Cl: 1", "Write"));
            Reject<InvalidDataException>(() => outputs.Prove("\"LatchState\".Other.Bin", "Pack.Bin", atLeaf, "Write"));
            Reject<InvalidDataException>(() => outputs.Prove(nestedName, "Bin", atLeaf, "Write"));
            foreach (var invalid in new[] { outputFb.Replace("Output", "Static"), outputFb.Replace("Byte", "Word"),
                outputFb.Replace("Packet", "Other"), outputFb.Replace("LocalVariable", "GlobalVariable"),
                outputFb.Replace("Name='Pack'/>", "Name='Peer'/>"), outputFb.Replace(":=", "+=") })
                Reject<InvalidDataException>(() => Load(outputDb, invalid).Prove(nestedName, "Pack.Bin", atLeaf, "Write"));
            foreach (var invalid in new[] { record.Replace("Bin", "Other"), record.Replace("None", "InOut"),
                record.Replace("Packet", "Not A Type"), record.Replace("Byte", ""), record.Replace("Bin", "bin"),
                record.Replace("</Section>", "<Member Name='Bin' Datatype='Bool'/></Section>") })
                Reject<InvalidDataException>(() => Load(outputDb.Replace(record, invalid), outputFb.Replace(record, invalid))
                    .Prove(nestedName, "Pack.Bin", atLeaf, "Write"));

            // A whole static UDT as the RHS of "Queue".Slot[#Idx] := #Pack;
            const string indexed = "<Access Scope='GlobalVariable'><Symbol><Component Name='Queue'>" +
                "<BooleanAttribute Name='HasQuotes'>true</BooleanAttribute></Component><Token Text='.'/>" +
                "<Component Name='Slot'><Token Text='['/><Access Scope='LocalVariable'><Symbol>" +
                "<Component Name='Idx'/></Symbol></Access><Token Text=']'/></Component></Symbol></Access>";
            string recordDb = dbXml.Replace(decl, record);
            string recordFb = fbXml.Replace(decl, record).Replace(body, indexed + assign + local.Replace("Memo", "Pack") + end);
            const string whole = "\"LatchState\".Pack", atRoot = "@Latch ▶ Ln: 1 Cl: 23";
            Check(Load(recordDb, recordFb).Prove(whole, "Pack", atRoot, "Read").Contains("DataType=%22Packet%22"),
                "static UDT value after indexed global write");
            foreach (var invalid in new[] { recordFb.Replace("Idx", "Index"), recordFb.Replace("Text=']'", "Text='['"),
                recordFb.Replace("GlobalVariable", "LocalVariable"), recordFb.Replace("Queue", "LatchState"),
                recordFb.Replace("<Component Name='Idx'/>", "<Component Name='Idx'/><Component Name='Sub'/>") })
                Reject<InvalidDataException>(() => Load(recordDb, invalid).Prove(whole, "Pack", atRoot, "Read"));
        }
    }
}
