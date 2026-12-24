using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace OpennessDesk
{
    // Only project and target descriptors cross this boundary. Always start with fresh grants.
    internal static class ProjectXml
    {
        private const string Root = "OpennessDeskProject";
        private const string Version = "1";

        private static InvalidDataException Invalid() =>
            new InvalidDataException("工程配置 XML 的版本、结构或绑定信息无效。");

        internal static byte[] Encode(Policy p)
        {
            if (p == null || string.IsNullOrWhiteSpace(p.Project)) throw Invalid();
            p.Validate();
            var root = new XElement(Root, new XAttribute("Version", Version),
                new XAttribute("Project", p.Project), new XAttribute("SourceRoot", p.SourceRoot),
                new XAttribute("DefaultPlc", p.PlcName),
                p.Plcs.Select(plc => new XElement("Plc",
                    new XAttribute("Name", plc.Name), new XAttribute("CpuType", plc.CpuType),
                    new XAttribute("Kind", plc.Kind), new XAttribute("Adapter", plc.Adapter),
                    new XAttribute("Number", plc.Number), new XAttribute("IP", plc.IP),
                    new XAttribute("Mac", plc.Mac), new XAttribute("InstanceName", plc.InstanceName),
                    new XAttribute("SimInterface", plc.SimInterface))));
            using (var output = new MemoryStream())
            {
                var settings = new XmlWriterSettings {
                    Encoding = new UTF8Encoding(false, true), Indent = true, NewLineOnAttributes = true, NewLineChars = "\n"
                };
                using (var writer = XmlWriter.Create(output, settings)) root.Save(writer);
                return output.ToArray();
            }
        }

        private static void Require(XmlReader xml, string element, params string[] fields)
        {
            if (xml.NodeType != XmlNodeType.Element || xml.Name != element || xml.NamespaceURI.Length != 0 ||
                xml.AttributeCount != fields.Length || fields.Any(key => xml[key] == null)) throw Invalid();
        }

        internal static Policy Decode(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) throw Invalid();
            var settings = new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true
            };
            try
            {
                // Allow a UTF-8 BOM, but never switch encodings based on untrusted bytes.
                using (var input = new StreamReader(new MemoryStream(bytes, false), new UTF8Encoding(true, true), false))
                using (var xml = XmlReader.Create(input, settings))
                {
                    xml.Read();
                    if (xml.NodeType == XmlNodeType.XmlDeclaration)
                    {
                        string encoding = xml["encoding"];
                        if (encoding != null && !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) throw Invalid();
                        xml.Read();
                    }
                    Require(xml, Root, "Version", "Project", "SourceRoot", "DefaultPlc");
                    if (xml["Version"] != Version || string.IsNullOrWhiteSpace(xml["Project"])) throw Invalid();
                    var p = new Policy { Project = xml["Project"], SourceRoot = xml["SourceRoot"] };
                    string selected = xml["DefaultPlc"];
                    var plcs = new List<PlcInfo>();
                    while (xml.Read() && xml.NodeType == XmlNodeType.Element)
                    {
                        Require(xml, "Plc", "Name", "CpuType", "Kind", "Adapter", "Number", "IP", "Mac",
                            "InstanceName", "SimInterface");
                        if (!Enum.TryParse(xml["Kind"], out BindingKind kind) || kind.ToString() != xml["Kind"] ||
                            !int.TryParse(xml["Number"], NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                            throw Invalid();
                        plcs.Add(new PlcInfo(xml["Name"], xml["CpuType"]) {
                            Kind = kind, Adapter = xml["Adapter"], Number = number, IP = xml["IP"], Mac = xml["Mac"],
                            InstanceName = xml["InstanceName"], SimInterface = xml["SimInterface"]
                        });
                        if (!xml.IsEmptyElement && (!xml.Read() || xml.NodeType != XmlNodeType.EndElement)) throw Invalid();
                    }
                    if (xml.NodeType != XmlNodeType.EndElement || xml.Depth != 0 || xml.Read()) throw Invalid();
                    p.SetPlcs(plcs.ToArray(), selected);
                    p.Validate();
                    return p;
                }
            }
            catch (Exception ex) when (ex is XmlException || ex is InvalidDataException || ex is IOException ||
                ex is ArgumentException || ex is NotSupportedException || ex is System.Security.SecurityException)
            {
                throw Invalid();
            }
        }
    }
}
