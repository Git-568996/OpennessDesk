using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.OpcUa;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;

namespace OpennessDesk
{
    internal static class Snapshot
    {
        internal static void Export(PlcSoftware sw, Device[] devices, DirectoryInfo output)
        {
            var manifest = new List<string> {
                "Group\tName\tKind\tNumber\tLanguage\tConsistent\tEnabled\tFile\tResult\tDiagnostic"
            };
            var io = new List<string>();
            int errors = 0;

            // Keep project names out of paths. A numeric prefix also avoids DOS names and case collisions.
            void Save(string area, string group, string name, string kind, Action<FileInfo> export,
                      int? number = null, string language = null, bool? consistent = null,
                      string extension = ".xml", bool? enabled = null)
            {
                var stem = new string(name.Take(48).Select(c =>
                    char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray());
                string file = area + "/" + manifest.Count.ToString("D4") + "_" + stem + extension;
                string diagnostic = null;
                try
                {
                    if (consistent == false && extension == ".xml")
                        throw new InvalidOperationException("Inconsistent object. XML export skipped.");
                    var dir = output.CreateSubdirectory(area);
                    if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("Unexpected link in export directory.");
                    var target = new FileInfo(Path.Combine(output.FullName, file));
                    if (target.Exists) throw new IOException("Export target already exists.");
                    export(target);
                    target.Refresh();
                    if (!target.Exists || target.Length == 0) throw new IOException("Missing or empty export.");
                }
                catch (Exception ex)
                {
                    errors++;
                    diagnostic = ex.GetType().Name + ": " + ex.Message;
                }
                manifest.Add(Row(group, name, kind, number, language, consistent, enabled, file,
                                 diagnostic == null ? "OK" : "ERROR", diagnostic));
            }

            void Collect(string section, Action read)
            {
                try { read(); }
                catch (Exception ex)
                {
                    errors++;
                    manifest.Add(Row("", "", section, "", "", "", "", "", "ERROR", ex.GetType().Name + ": " + ex.Message));
                }
            }

            void Blocks(PlcBlockGroup group, string path)
            {
                foreach (var block in group.Blocks)
                {
                    string kind = block.GetType().Name;
                    string language = block.ProgrammingLanguage.ToString();
                    bool consistent = block.IsConsistent;
                    Save("blocks", path, block.Name, kind, f => block.Export(f, ExportOptions.WithDefaults),
                         block.Number, language, consistent);
                    if (language == "SCL")
                        Save("sources", path, block.Name, kind,
                             f => sw.ExternalSourceGroup.GenerateSource(new[] { (IGenerateSource)block }, f),
                             block.Number, language, consistent, ".scl");
                }
                foreach (var child in group.Groups) Blocks(child, path + "/" + child.Name);
            }

            void Types(PlcTypeGroup group, string path)
            {
                foreach (var type in group.Types)
                {
                    bool consistent = type.IsConsistent;
                    Save("types", path, type.Name, "UDT", f => type.Export(f, ExportOptions.WithDefaults),
                         consistent: consistent);
                    Save("sources", path, type.Name, "UDT",
                         f => sw.ExternalSourceGroup.GenerateSource(new[] { (IGenerateSource)type }, f),
                         consistent: consistent, extension: ".udt");
                }
                foreach (var child in group.Groups) Types(child, path + "/" + child.Name);
            }

            void Tags(PlcTagTableGroup group, string path)
            {
                foreach (var table in group.TagTables)
                {
                    Save("tags", path, table.Name, "TagTable", f => table.Export(f, ExportOptions.WithDefaults));
                    Collect("IO " + table.Name, () => {
                        foreach (var tag in table.Tags)
                            io.Add(Row("TAG", sw.Name, table.Name, tag.Name, tag.DataTypeName, tag.LogicalAddress));
                        foreach (var k in table.SystemConstants)
                            if ((k.DataTypeName ?? "").StartsWith("Hw_", StringComparison.OrdinalIgnoreCase))
                                io.Add(Row("HARDWARE", sw.Name, k.Name, k.DataTypeName, k.Value));
                    });
                }
                foreach (var child in group.Groups) Tags(child, path + "/" + child.Name);
            }

            Collect("Blocks", () => Blocks(sw.BlockGroup, ""));
            Collect("Types", () => Types(sw.TypeGroup, ""));
            Collect("Tags", () => Tags(sw.TagTableGroup, ""));
            Collect("OPC UA", () => {
                var ua = sw.GetService<OpcUaProvider>();
                foreach (var server in ua.CommunicationGroup.ServerInterfaceGroup.ServerInterfaces)
                    Save("ua", "", server.Name, "ServerInterface", server.Export, enabled: server.Enabled);
            });
            foreach (var device in devices)
                Collect("Device " + device.Name, () => {
                    io.Add(Row("DEVICE", device.Name));
                    Addresses(device.DeviceItems, device.Name, io);
                });

            Collect("io.tsv", () => WriteRows(output, "io.tsv", io));
            WriteRows(output, "manifest.tsv", manifest);
            if (errors != 0)
                throw new InvalidOperationException($"Incomplete snapshot ({errors} errors). See manifest.tsv.");
        }

        private static void Addresses(IEnumerable<DeviceItem> items, string parent, List<string> io)
        {
            foreach (var item in items)
            {
                string path = parent + "/" + item.Name;
                io.Add(Row("ITEM", path, item.PositionNumber, item.TypeIdentifier));
                foreach (var address in item.Addresses)
                    if (address.StartAddress >= 0 && address.Length > 0)
                        io.Add(Row("ADDRESS", path, address.IoType, address.StartAddress, address.Length));
                var network = item.GetService<NetworkInterface>();
                if (network != null)
                {
                    foreach (var controller in network.IoControllers)
                        if (controller.IoSystem != null)
                            io.Add(Row("CONTROLLER", path, controller.IoSystem.Name, controller.IoSystem.Number));
                    foreach (var connector in network.IoConnectors)
                        if (connector.ConnectedToIoSystem != null)
                            io.Add(Row("CONNECTED", path, connector.ConnectedToIoSystem.Name, connector.ConnectedToIoSystem.Number));
                }
                Addresses(item.DeviceItems, path, io);
            }
        }

        private static string Row(params object[] values) =>
            string.Join("\t", values.Select(v => (v?.ToString() ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')));

        private static void WriteRows(DirectoryInfo output, string file, IEnumerable<string> rows)
        {
            using (var stream = File.Open(Path.Combine(output.FullName, file), FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream, Encoding.UTF8))
                foreach (string row in rows) writer.WriteLine(row);
        }
    }
}
