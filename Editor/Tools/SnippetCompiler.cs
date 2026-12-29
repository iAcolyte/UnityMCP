using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace UnityMCP.Editor.Tools
{
    internal static class SnippetCompiler
    {
        // Use the Editor's own Roslyn distribution without loading its dependencies into Unity.
        internal static Task<byte[]> Compile(string code, bool expression, CancellationToken token)
        {
            string root = EditorApplication.applicationContentsPath;
            string host = Path.Combine(root, "NetCoreRuntime", Path.DirectorySeparatorChar == '\\' ? "dotnet.exe" : "dotnet");
            string compiler = Path.Combine(root, "DotNetSdkRoslyn", "csc.dll");
            if (!File.Exists(host) || !File.Exists(compiler))
                throw new NotSupportedException("Unity's bundled .NET host and Roslyn compiler are required.");

            var references = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic || string.IsNullOrEmpty(assembly.Location)) continue;
                string name = assembly.GetName().Name;
                if (!references.ContainsKey(name) && File.Exists(assembly.Location))
                    references.Add(name, assembly.Location);
            }

            return Task.Run(() =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "UnityMCP-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string body = expression ? "return (\n#line 1 \"snippet.cs\"\n" + code + "\n);" :
                        "#line 1 \"snippet.cs\"\n" + code + "\n#line default\nreturn null;";
                    File.WriteAllText(Path.Combine(dir, "input.cs"), @"
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEditor;
using Object = UnityEngine.Object;
using Debug = UnityEngine.Debug;
public static class UnityMcpSnippet {
    public static async Task<object> Run(Object target, CancellationToken token) {
" + body + "\n    }\n}\n");
                    string output = Guid.NewGuid().ToString("N") + ".dll";
                    File.WriteAllLines(Path.Combine(dir, "compile.rsp"),
                        references.Values.Select(path => "-r:\"" + path + "\""));
                    var start = new ProcessStartInfo
                    {
                        FileName = host,
                        WorkingDirectory = dir,
                        Arguments = "\"" + compiler + "\" -noconfig -nostdlib -nologo -utf8output -target:library " +
                            "-langversion:9 -nowarn:1998,0162 -out:" + output + " @compile.rsp input.cs",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        RedirectStandardError = true
                    };
                    token.ThrowIfCancellationRequested();
                    using (var process = Process.Start(start))
                    {
                        var stdout = process.StandardOutput.ReadToEndAsync();
                        var stderr = process.StandardError.ReadToEndAsync();
                        while (!process.WaitForExit(50))
                        {
                            if (!token.IsCancellationRequested) continue;
                            if (!process.HasExited) process.Kill();
                            process.WaitForExit();
                            token.ThrowIfCancellationRequested();
                        }
                        if (process.ExitCode != 0)
                            throw new InvalidOperationException((stdout.Result + stderr.Result).Trim());
                    }
                    return File.ReadAllBytes(Path.Combine(dir, output));
                }
                finally
                {
                    Directory.Delete(dir, true);
                }
            }, token);
        }

        internal static async Task<object> Run(string code, bool expression, long targetId, CancellationToken token,
            Func<bool> stillApproved)
        {
            byte[] bytes = await Compile(code, expression, token);
            token.ThrowIfCancellationRequested();
            if (!stillApproved()) throw new InvalidOperationException("Local review session ended.");
            var target = Utilities.ObjectIdUtilities.FindById(targetId);
            if (targetId != 0 && !target) throw new ArgumentException("Target no longer exists.");
            var method = Assembly.Load(bytes).GetType("UnityMcpSnippet", true).GetMethod("Run");
            var run = (Func<UnityEngine.Object, CancellationToken, Task<object>>)
                method.CreateDelegate(typeof(Func<UnityEngine.Object, CancellationToken, Task<object>>));
            return await run(target, token);
        }
    }
}
