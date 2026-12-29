// Copy this file to the embedded UnityMCP Editor directory and RuntimeProbe.cs to Assets
// in a disposable project. Run -batchmode -nographics -executeMethod RuntimeSmoke.Check without -quit.
using System;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Tools;
using UnityMCP.Editor.Utilities;

[InitializeOnLoad]
public static class RuntimeSmoke
{
    private const string Key = "UnityMCP.RuntimeSmoke";
    private static double deadline;
    private static string job;
    private static GameObject go;
    private static long id;
    private static int stage;

    static RuntimeSmoke()
    {
        if (SessionState.GetBool(Key, false)) Schedule();
    }

    private static void Schedule()
    {
        deadline = EditorApplication.timeSinceStartup + 40;
        EditorApplication.update -= Step;
        EditorApplication.update += Step;
    }

    private static JObject Call(string tool, object arguments, bool expectError = false)
    {
        var request = JObject.FromObject(new { jsonrpc = "2.0", id = Guid.NewGuid().ToString(),
            method = "tools/call", @params = new { name = tool, arguments } });
        var reply = JObject.Parse(MCPServer.Instance.HandleRequest(request.ToString()));
        bool failed = reply["error"] != null || (bool?)reply["result"]?["isError"] == true;
        if (failed != expectError) throw new Exception(reply.ToString());
        if (failed) return null;
        return JObject.Parse((string)reply["result"]["content"][0]["text"]);
    }

    private static void Require(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
    }

    // Benchmark the exact recording callback outside the actual sampling interval.
    private static void CheckCaptureAllocations()
    {
        string benchmark = (string)Call("watch_variables", new { target_id = id, fields = new[] { "ticks", "Ready" } })["job_id"];
        var tick = (Action)typeof(WatchVariables).GetMethod("Tick", BindingFlags.Static | BindingFlags.NonPublic)
            .CreateDelegate(typeof(Action));
        for (int i = 0; i < 32; i++) tick();
        var timer = new System.Diagnostics.Stopwatch();
        long start = GC.GetAllocatedBytesForCurrentThread();
        timer.Start();
        for (int i = 0; i < 1000; i++) tick();
        timer.Stop();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        var report = Call("watch_variables", new { action = "stop", job_id = benchmark, limit = 1 });
        Require((int)report["count"] == 1032, "benchmark sample count");
        Debug.Log($"RUNTIME TEST recording 1000 ticks: {bytes} bytes, {timer.Elapsed.TotalMilliseconds} ms");
        Require(bytes == 0, "capture allocated");
    }

    public static void Check()
    {
        try
        {
            Call("watch_variables", new { target_id = 1, fields = new[] { "mass" } }, true);
            var first = new GameObject("TestWire1").AddComponent<Rigidbody>();
            first.mass = 0.005f;
            var second = new GameObject("TestWire2").AddComponent<Rigidbody>();
            second.mass = 0.006f;
            second.gameObject.SetActive(false);
            var filters = new[] { "mass < 0.01", "isKinematic == false", "name ~= wire" };
            var result = Call("query_scene", new { component = "Rigidbody", where = filters });
            Require(result["rows"].Count() == 1, "active filter");
            var page = Call("query_scene", new { component = "Rigidbody", where = filters, include_inactive = true, limit = 1 });
            Require((int)page["next_offset"] == 1, "pagination");
            var last = Call("query_scene", new { component = "Rigidbody", where = filters, include_inactive = true, offset = 1 });
            Require((long)page["rows"][0]["id"] != (long)last["rows"][0]["id"], "page overlap");
            Call("query_scene", new { component = "Rigidbody", where = new[] { "mass()" } }, true);
            Call("query_scene", new { component = "Rigidbody", where = new[] { "isKinematic != typo" } }, true);
            Call("query_scene", new { component = "Rigidbody", where = new[] { "mass ~= 1" } }, true);
            var vector = Call("inspect_runtime", new { target_id = ObjectIdUtilities.GetId(first.transform),
                fields = new[] { "position", "position.y" } });
            Require((float)vector["values"]["position"]["y"] == (float)vector["values"]["position.y"], "vector axis");
            UnityEngine.Object.DestroyImmediate(first.gameObject);
            UnityEngine.Object.DestroyImmediate(second.gameObject);
            SessionState.SetBool(Key, true);
            Schedule();
            EditorApplication.EnterPlaymode();
        }
        catch (Exception ex) { Fail(ex); }
    }

    private static void Step()
    {
        try
        {
            if (EditorApplication.timeSinceStartup > deadline) throw new TimeoutException("Play Mode test");
            if (!EditorApplication.isPlaying || !Application.isPlaying) return;
            if (stage == 0)
            {
                go = new GameObject("Test runtime");
                var type = TypeCache.GetTypesDerivedFrom<MonoBehaviour>().Single(t => t.Name == "RuntimeProbe");
                id = ObjectIdUtilities.GetId(go.AddComponent(type));
                var inspect = Call("inspect_runtime", new { target_id = ObjectIdUtilities.GetId(go), component = "RuntimeProbe",
                    fields = new[] { "ticks", "Ready", "readings", "counts" }, item_limit = 2 });
                Require((bool)inspect["values"]["Ready"] && (bool)inspect["values"]["readings"]["truncated"], "private fields");
                Require((int)inspect["values"]["counts"]["entries"][0]["value"] == 3, "dictionary");
                Call("inspect_runtime", new { target_id = id, fields = new[] { "Unsafe" } }, true);
                CheckCaptureAllocations();
                job = (string)Call("watch_variables", new { target_id = id, fields = new[] { "ticks", "Ready" }, duration = 0.15 })["job_id"];
                stage++;
                return;
            }
            var report = Call("watch_variables", new { action = "get_job", job_id = job, limit = 2 });
            if (stage == 1)
            {
                if ((string)report["status"] == "running") return;
                Require((string)report["status"] == "completed" && (int)report["count"] >= 5 &&
                    (double)report["stats"]["ticks"]["max_abs_delta"] == 1 && (int)report["next_offset"] == 2, report.ToString());
                job = (string)Call("watch_variables", new { sample = "Update", target_id = id, fields = new[] { "ticks" } })["job_id"];
                stage++;
                return;
            }
            if (stage == 2)
            {
                if ((int)report["count"] < 2) return;
                var stopped = Call("watch_variables", new { action = "stop", job_id = job });
                Require((string)stopped["status"] == "stopped", "stop");
                job = (string)Call("watch_variables", new { target_id = id, fields = new[] { "ticks" } })["job_id"];
                UnityEngine.Object.Destroy(go);
                stage++;
                return;
            }
            if ((string)report["status"] == "running") return;
            Require((string)report["status"] == "target_destroyed", "destroyed target");
            Require(!PlayerLoop.GetCurrentPlayerLoop().subSystemList.Any(s =>
                s.subSystemList != null && s.subSystemList.Any(child => child.type == typeof(WatchVariables))), "loop cleanup");
            Debug.Log("RUNTIME TEST PASSED");
            End(0);
        }
        catch (Exception ex) { Fail(ex); }
    }

    private static void Fail(Exception ex)
    {
        Debug.LogError("RUNTIME FAIL " + ex);
        End(1);
    }

    private static void End(int code)
    {
        SessionState.EraseBool(Key);
        EditorApplication.update -= Step;
        EditorApplication.Exit(code);
    }
}
