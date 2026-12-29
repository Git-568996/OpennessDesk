using System;
using System.IO;
using System.Text;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        private static void CheckDeclarationXml()
        {
            var db = new RetireBlock("RelayState", "InstanceDB", 14, "", "Relay", "db");
            var fb = new RetireBlock("Relay", "FB", 7, "", null, "fb");
            var fc = new RetireBlock("Fetch", "FC", 6, "", null, "fc");
            var global = new RetireBlock("Store", "GlobalDB", 21, "", null, "g");
            var packet = new RetireBlock("Packet", "UDT", 0, "/Wire", null, "p");
            var frame = new RetireBlock("Frame", "UDT", 0, "/Wire", null, "f");
            const string type = "&quot;Packet&quot;";
            const string code = "<Member Name='Code' Datatype='Word'/>";
            const string flag = "<Member Name='Ready' Datatype='Bool'/>";
            const string fields = code + flag;
            string Group(string name, string members) => $"<Section Name='{name}'>{members}</Section>";
            string Expand(string name, string datatype, string members = fields) =>
                $"<Member Name='{name}' Datatype='{datatype}'><Sections>" + Group("None", members) + "</Sections></Member>";
            string Document(RetireBlock b, string groups)
            {
                bool isType = b.Kind == "UDT";
                string node = isType ? "SW.Types.PlcStruct" : "SW.Blocks." + b.Kind;
                string lang = b.Kind.EndsWith("DB", StringComparison.Ordinal) ? "DB" : "SCL";
                string id = isType ? "" : $"<Number>{b.Key.Split('#')[1]}</Number><ProgrammingLanguage>{lang}</ProgrammingLanguage>";
                string owner = b.Kind == "InstanceDB" ?
                    $"<InstanceOfType>FB</InstanceOfType><InstanceOfName>{b.InstanceOf}</InstanceOfName>" : "";
                return $"<Document><Engineering version='V21'/><{node}><AttributeList><Name>{b.Name}</Name><Namespace/>" +
                    owner + id + "<Interface><Sections xmlns='http://www.siemens.com/automation/Openness/SW/Interface/v5'>" +
                    groups + $"</Sections></Interface></AttributeList></{node}></Document>";
            }
            RetireDeclarationXml Load(RetireBlock b, string content)
            {
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(content)))
                    return RetireDeclarationXml.Load(b, stream);
            }
            RetireDeclarationXml Source(RetireBlock b, string section, string members) =>
                Load(b, Document(b, Group(section, members)));
            var target = Source(packet, "None", fields);
            string memo = Expand("Memo", type);
            string other = Expand("Backup", type);
            var ownerXml = Source(fb, "Static", memo + other);
            var dbXml = Source(db, "Static", memo + other);
            string first = dbXml.Prove("Memo", packet, ownerXml, target);
            Check(first.Contains("Owner=FB#7 Section=Static Member=Memo") && first.Contains("Target=UDT#Packet") &&
                first == dbXml.Prove("Memo", packet, ownerXml, target) &&
                first != dbXml.Prove("Backup", packet, ownerXml, target), "each instance field has a stable proof");
            foreach (string section in new[] { "Input", "Output", "InOut", "Static" })
                Check(Source(db, section, memo).Prove("Memo", packet, Source(fb, section, memo), target)
                    .Contains("Section=" + section), "paired declaration " + section);
            foreach (string section in new[] { "InOut", "Temp", "Output", "Input" })
                Check(Source(fc, section, memo).Prove("Memo", packet, null, target).Contains("SourceKey=FC#6"),
                    "function declaration " + section);
            Check(ownerXml.Prove("Backup", packet, null, target).Contains("SourceKey=FB#7"), "owner declares the type too");

            // Check each level independently. A nested type does not replace
            // the dependency on the enclosing type, or vice versa.
            foreach (string datatype in new[] { type, "Array[1..5] of " + type, "Array[1..60] of " + type })
            {
                string packets = Expand("Packets", datatype);
                string wrapper = Expand("Header", "&quot;Frame&quot;", packets);
                var outer = Source(frame, "None", packets);
                RetireDeclarationXml Resolve(string name) => name == frame.Name ? outer : null;
                var archive = Source(global, "Static", wrapper);
                Check(outer.Prove("Packets", packet, null, target).Contains("DataType=" + Uri.EscapeDataString(
                    datatype.Replace("&quot;", "\""))), "UDT field and array element type " + datatype);
                Check(archive.Prove("Header.Packets", packet, null, target, Resolve).Contains("Via=UDT#Frame:f") &&
                    archive.Prove("Header", frame, null, outer).Contains("Target=UDT#Frame"), "global nested UDT");
                Check(Source(db, "Static", wrapper).Prove("Header.Packets", packet, Source(fb, "Static", wrapper), target, Resolve)
                    .Contains("Member=Header.Packets"), "instance and owner nested UDT");
                string inline = "<Member Name='Local' Datatype='Struct'>" + wrapper + "</Member>";
                Check(Source(global, "Static", inline).Prove("Local.Header.Packets", packet, null, target, Resolve)
                    .Contains("Member=Local.Header.Packets"), "inline Struct containing a named record");
                Reject<InvalidDataException>(() => archive.Prove("Header.Packets", packet, null, target));
                Reject<InvalidDataException>(() => archive.Prove("Header.Packets", packet, null, target, name => target));
                Reject<InvalidDataException>(() => archive.Prove("Header.Packets", packet, null, target,
                    name => Source(frame, "None", packets.Replace("Word", "DWord"))));
                Reject<InvalidDataException>(() => archive.Prove("Packets", packet, null, target));
                Reject<InvalidDataException>(() => archive.Prove("Header", packet, null, target));
                Reject<InvalidDataException>(() => archive.Prove("Header.Packets[1]", packet, null, target));
                Reject<InvalidDataException>(() => archive.Prove("Header.Packets", frame, null, outer));
                Reject<InvalidDataException>(() => archive.Prove("Header", frame, null,
                    Source(frame, "None", packets.Replace("Word", "DWord"))));
            }
            foreach (string path in new[] { "", null, "memo", "Temp", "Memo.", ".Memo", "Memo.Code",
                "State.Memo", "#Memo", "Memo[0]", "Memo..Code", "Memo\n" })
                Reject<InvalidDataException>(() => dbXml.Prove(path, packet, ownerXml, target));
            var stranger = new RetireBlock("Other", "FB", 7, "", null, "o");
            foreach (var bad in new[] { null, Source(stranger, "Static", memo), Source(fb, "Input", memo),
                Source(fb, "Static", other), Source(fb, "Static", memo + memo.Replace("Memo", "memo")),
                Source(fb, "Static", memo.Replace("Word", "Int")), Source(fb, "Static", memo.Replace("Packet", "Other")) })
                Reject<InvalidDataException>(() => dbXml.Prove("Memo", packet, bad, target));
            Reject<InvalidDataException>(() => ownerXml.Prove("Memo", packet, ownerXml, target));
            Reject<InvalidDataException>(() => dbXml.Prove("Memo", packet, ownerXml, null));
            Reject<InvalidDataException>(() => dbXml.Prove("Memo", frame, ownerXml, target));
            Reject<InvalidDataException>(() => dbXml.Prove("Memo", fb, ownerXml, ownerXml));
            foreach (var drift in new[] { new RetireBlock("Packet", "UDT", 0, "/New", null, "p"),
                new RetireBlock("Packet", "UDT", 0, "/Wire", null, "changed") })
                Reject<InvalidDataException>(() => dbXml.Prove("Memo", drift, ownerXml, target));
            foreach (string changed in new[] { "", flag, flag + code, fields + code, code + code,
                fields.Replace("Code", "code"), fields.Replace("Word", "DWord") })
                Reject<InvalidDataException>(() => ownerXml.Prove("Memo", packet, null, Source(packet, "None", changed)));
            foreach (string changed in new[] { "Packet", "Struct", "&quot;packet&quot;", "Array[*] of " + type,
                "Array[5..1] of " + type, "Array[0..3,0..1] of " + type, "Array[01..2] of " + type,
                "Array[0..2147483648] of " + type, "Array[1..5] of &quot;Other&quot;", "&quot;Scope.Packet&quot;" })
                Reject<InvalidDataException>(() => Source(fc, "Temp", Expand("Memo", changed)).Prove("Memo", packet, null, target));
            foreach (string invalid in new[] { memo + memo.Replace("Memo", "memo"), memo.Replace("None", "Static"),
                memo.Replace("</Member>", code + "</Member>"), "<Member Name='Memo' Datatype='" + type + "'/>" })
                Reject<InvalidDataException>(() => Source(global, "Static", invalid).Prove("Memo", packet, null, target));
            Reject<InvalidDataException>(() => Load(fb, Document(fb, Group("Static", memo) + Group("Output", memo)))
                .Prove("Memo", packet, null, target));
            var raw = Document(db, Group("Static", memo));
            foreach (string invalid in new[] { raw.Replace("V21", "V20"), raw.Replace("Interface/v5", "Interface/v4"),
                raw.Replace("InstanceDB", "GlobalDB"), raw.Replace("RelayState", "OtherState"),
                raw.Replace(">Relay<", ">Other<"), raw.Replace(">FB<", ">UDT<"), raw.Replace(">14<", ">17<"),
                raw.Replace("<Namespace/>", "<Namespace>Other</Namespace>"), raw.Replace(">DB<", ">SCL<"),
                raw.Replace("</Document>", "<SW.Blocks.FB/></Document>"), "<!DOCTYPE Document>" + raw, "<Document>" })
                Reject<InvalidDataException>(() => Load(db, invalid));
            Reject<InvalidDataException>(() => Source(global, "Input", memo));
            Reject<InvalidDataException>(() => Source(packet, "Static", fields));
            Reject<InvalidDataException>(() => RetireDeclarationXml.Load(packet, null));
            Reject<InvalidDataException>(() => Source(fc, "Temp", memo.Replace("<Sections>", "<Sections xmlns='urn:other'>"))
                .Prove("Memo", packet, null, target));
            Reject<InvalidDataException>(() => Source(fb, "Static", memo.Replace(code, "<Unknown/>" + code))
                .Prove("Memo", packet, null, target));
            Reject<InvalidDataException>(() => Source(fb, "Static", Expand("Memo", "Bool"))
                .Prove("Memo.Code", packet, null, target));
            string depth = code;
            for (int i = 0; i < 150; ++i) depth = "<Member Name='Box' Datatype='Struct'>" + depth + "</Member>";
            Reject<InvalidDataException>(() => Source(global, "Static", depth));
            Reject<InvalidDataException>(() => Load(packet, Document(packet, Group("None", fields))
                .Replace("<Namespace/>", "<Number>1</Number>")));
        }
    }
}
