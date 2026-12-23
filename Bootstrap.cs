using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace OpennessDesk
{
    internal static class Bootstrap
    {
        // Resolve our own precompiled engineering layer before JIT-loading Program.
        // Siemens assemblies are resolved separately from the local V21 installation.
        [STAThread]
        public static int Main(string[] args)
        {
            const string resource = "OpennessDesk.Engine.dll";
            var app = Assembly.GetExecutingAssembly();
            if (File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, resource)))
            {
                Console.Error.WriteLine("检测到外部工程组件，请仅使用单文件安装版。");
                return 1;
            }
            using (var source = app.GetManifestResourceStream(resource))
            using (var bytes = new MemoryStream())
            {
                if (source == null) throw new InvalidDataException("缺少内置工程组件。");
                source.CopyTo(bytes);
                var engine = Assembly.Load(bytes.ToArray());
                AppDomain.CurrentDomain.AssemblyResolve += (s, e) => e.Name == engine.FullName ? engine : null;
            }
            return Run(args);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Run(string[] args) => Program.Main(args);
    }
}
