using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Utilities;

namespace UnityMCP.Editor.Tools
{
    public sealed class CSharpExec : EditorWindow
    {
        private static CSharpExec review;
        private static Job current;
        private Vector2 scroll;

        private sealed class Job
        {
            internal readonly string Id = Guid.NewGuid().ToString("N");
            internal string Code;
            internal bool Expression;
            internal long TargetId;
            internal int Seconds;
            internal string Status = "awaiting_approval";
            internal string Output;
            internal CancellationTokenSource Cancellation;
            internal bool Active => Status == "awaiting_approval" || Cancellation != null;
            internal object Snapshot() => new
            {
                job_id = Id,
                status = Cancellation?.IsCancellationRequested == true ? "cancelling" : Status,
                output = Output
            };
        }

        internal static void OpenReview()
        {
            review = GetWindow<CSharpExec>(true, "Unity MCP · Review C#");
            review.minSize = new Vector2(480, 320);
            review.Show();
        }

        [MCPTool("csharp-exec", "Queue local C# for manual approval in Unity MCP Status > Review C# snippets. " +
            "Poll with job_id only. Returns status and output. Use a fresh JSON-RPC id for each poll.",
            Category = "Editor", DestructiveHint = true, OpenWorldHint = true)]
        public static object Execute(
            [MCPParam("code", "C# method body with optional return, e.g. return Selection.activeGameObject; Supports await.")] string code = null,
            [MCPParam("expression", "Evaluate a single expression without a trailing semicolon.")] bool expression = false,
            [MCPParam("target_id", "Unity object ID exposed as UnityEngine.Object target.")] long targetId = 0,
            [MCPParam("timeout_seconds", "Compilation and cooperative cancellation deadline (1-60 seconds). Use token in loops and awaits.")] int seconds = 15,
            [MCPParam("job_id", "Poll the most recent request instead of submitting code.")] string jobId = null)
        {
            if (!MCPProxy.IsLocalListener)
                throw MCPException.InvalidParams("C# requires a local-only Unity MCP listener.");
            if (!string.IsNullOrEmpty(jobId))
            {
                if (jobId != current?.Id) throw MCPException.InvalidParams("Unknown or expired job.");
                return current.Snapshot();
            }
            if (!review) throw MCPException.InvalidParams("Open Review C# snippets in Unity MCP Status first.");
            if (current?.Active == true) throw MCPException.InvalidParams("Another snippet is pending or running.");
            if (string.IsNullOrWhiteSpace(code) || code.Length > 16384 || seconds < 1 || seconds > 60)
                throw MCPException.InvalidParams("Provide 1–16384 characters of code and a timeout of 1–60 seconds.");
            foreach (char c in code)
            {
                if ((char.IsControl(c) && c != '\n' && c != '\r' && c != '\t') ||
                    char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
                    throw MCPException.InvalidParams("Invisible control and formatting characters are not allowed.");
            }
            current = new Job { Code = code, Expression = expression, TargetId = targetId, Seconds = seconds };
            review.scroll = Vector2.zero;
            review.Repaint();
            return current.Snapshot();
        }

        private void OnDisable()
        {
            if (review != this) return;
            review = null;
            Cancel();
        }

        private static void Cancel()
        {
            if (current?.Active != true) return;
            current.Status = "cancelled";
            current.Cancellation?.Cancel();
        }

        private void OnGUI()
        {
            EditorGUILayout.HelpBox("Only run trusted code. It has full Editor permissions. " +
                "Cancellation is cooperative and cannot stop a blocked main thread.", MessageType.Warning);
            if (!MCPProxy.IsLocalListener)
            {
                EditorGUILayout.HelpBox("Start Unity MCP with remote access disabled.", MessageType.Info);
                return;
            }
            var job = current;
            if (job == null)
            {
                EditorGUILayout.LabelField("Waiting for a local csharp-exec request…");
                return;
            }
            EditorGUILayout.LabelField($"{job.Status}   ·   {(job.Expression ? "Expression" : "Body")}   ·   Target {job.TargetId}   ·   {job.Seconds}s");
            scroll = EditorGUILayout.BeginScrollView(scroll);
            var style = new GUIStyle(EditorStyles.textArea) { richText = false, wordWrap = true };
            GUILayout.Label(job.Code, style);
            if (job.Output != null) GUILayout.Label(job.Output, style);
            EditorGUILayout.EndScrollView();
            if (job.Status == "awaiting_approval" && GUILayout.Button("Run once"))
                _ = Run(job);
            if (job.Active && GUILayout.Button("Cancel")) Cancel();
        }

        private static async Task Run(Job job)
        {
            if (job != current || job.Status != "awaiting_approval" || !MCPProxy.IsLocalListener) return;
            job.Status = "running";
            using var source = new CancellationTokenSource(TimeSpan.FromSeconds(job.Seconds));
            job.Cancellation = source;
            try
            {
                var value = await SnippetCompiler.Run(job.Code, job.Expression, job.TargetId, source.Token,
                    () => MCPProxy.IsLocalListener && review && job == current);
                source.Token.ThrowIfCancellationRequested();
                job.Output = FormatResult(value);
                job.Status = "completed";
            }
            catch (Exception ex)
            {
                if (source.IsCancellationRequested)
                {
                    if (job.Status != "cancelled") job.Status = "timed_out";
                }
                else
                {
                    job.Status = "failed";
                    job.Output = ex.Message;
                }
            }
            finally
            {
                job.Cancellation = null;
                if (job.Output?.Length > 32768) job.Output = job.Output.Substring(0, 32768) + "…";
                if (review) review.Repaint();
            }
        }

        internal static string FormatResult(object value) => value as string ?? JsonConvert.SerializeObject(value,
            new JsonSerializerSettings
            {
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                Converters = { new ObjectSummary() }
            });

        // Avoid walking the entire scene through properties of nested Unity objects.
        private sealed class ObjectSummary : JsonConverter
        {
            public override bool CanConvert(Type type) => typeof(UnityEngine.Object).IsAssignableFrom(type);
            public override bool CanRead => false;
            public override object ReadJson(JsonReader reader, Type type, object existing, JsonSerializer serializer)
                => throw new NotSupportedException();

            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                var obj = (UnityEngine.Object)value;
                if (!obj) writer.WriteNull();
                else serializer.Serialize(writer, new { id = ObjectIdUtilities.GetId(obj), name = obj.name });
            }
        }
    }
}
