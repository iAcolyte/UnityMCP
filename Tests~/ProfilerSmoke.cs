// Copy into an isolated project's embedded UnityMCP Editor folder.
// Run Unity -batchmode -nographics -projectPath ... -executeMethod ProfilerSmoke.Check (without -quit).
using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.Profiling;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Services;

[InitializeOnLoad]
public static class ProfilerSmoke
{
    private const string PlayTest = "UnityMCP.ProfilerSmoke.Play";
    private static double deadline;
    private static string id;
    private static bool originalEnabled, originalTarget;
    private static int stage;
    private const string Marker = "UnityMCP.TestAllocation";

    static ProfilerSmoke()
    {
        if (SessionState.GetBool(PlayTest, false))
        {
            deadline = EditorApplication.timeSinceStartup + 30;
            EditorApplication.update += CheckPlayer;
        }
    }

    private static void CheckPlayer()
    {
        try
        {
            if (EditorApplication.timeSinceStartup > deadline) throw new TimeoutException("Play Mode");
            if (!EditorApplication.isPlaying || !Application.isPlaying) return;
            if (id == null)
            {
                originalEnabled = ProfilerDriver.enabled;
                originalTarget = ProfilerDriver.profileEditor;
                id = (string)Call("run_profiler", new { action = "start", duration_seconds = 1 })["job_id"];
                return;
            }
            if (ProfilerJobManager.IsRecording) return;
            var report = Call("frame_analysis", new { job_id = id, limit = 1 });
            Require((int)report["frame_count"] > 0, "Play Mode samples");
            Debug.Log("PROF TEST Play Mode " + report["source"] + " frames " + report["frame_count"]);
            Exit(null);
        }
        catch (Exception ex) { Exit(ex); }
    }

    private static JToken Call(string name, object arguments, bool expectError = false)
    {
        var request = JObject.FromObject(new { jsonrpc = "2.0", id = Guid.NewGuid().ToString(),
            method = "tools/call", @params = new { name, arguments } });
        var reply = JObject.Parse(MCPServer.Instance.HandleRequest(request.ToString()));
        if (reply["error"] != null || (bool)reply["result"]["isError"] != expectError)
            throw new Exception(reply.ToString());
        if (expectError) return null;
        return JToken.Parse((string)reply["result"]["content"][0]["text"]);
    }

    private static void Require(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
    }

    public static void Check()
    {
        originalEnabled = ProfilerDriver.enabled;
        originalTarget = ProfilerDriver.profileEditor;
        try
        {
            string guide = (string)Call("get_unity_guide", new { topic = "profiling" })["guide"];
            Require(guide.Contains("profile_markers") && guide.Contains("gc_allocations"), "guide");
            var times = JObject.FromObject(ProfilerAnalysis.Distribution(Enumerable.Range(1, 100).Select(i => (float)i)));
            Require((int)times["p95"] == 95 && (int)times["p99"] == 99 &&
                ProfilerAnalysis.Distribution(new[] { 0f, float.NaN }) == null, "percentiles");
            var baseline = Call("memory_snapshot", new { });
            var after = Call("memory_snapshot", new { baseline_id = (string)baseline["snapshot_id"] });
            Require((long)after["delta"]["managed_used_bytes"] == (long)after["counters"]["managed_used_bytes"] -
                (long)baseline["counters"]["managed_used_bytes"], "signed delta");
            Call("memory_snapshot", new { baseline_id = "expired" }, true);
            Call("profile_markers", new { job_id = "unknown" }, true);
            id = (string)Call("run_profiler", new { action = "start", duration_seconds = 1, warmup_seconds = 1, include_frame_details = true })["job_id"];
            Require(!string.IsNullOrEmpty(id), "start failed");
            Require(!(bool)Call("run_profiler", new { action = "start" })["success"], "concurrent recording");
            Call("frame_analysis", new { job_id = id }, true);
            deadline = EditorApplication.timeSinceStartup + 20;
            EditorApplication.update += Tick;
        }
        catch (Exception ex) { Exit(ex); }
    }

    private static void Tick()
    {
        try
        {
            if (EditorApplication.timeSinceStartup > deadline) throw new TimeoutException();
            EditorApplication.QueuePlayerLoopUpdate();
            Profiler.BeginSample(Marker);
            GC.KeepAlive(new byte[8192]);
            Profiler.EndSample();
            if (stage == 0)
            {
                if (ProfilerJobManager.IsRecording) return;
                var job = Call("run_profiler", new { action = "get_job", job_id = id })["job"];
                Require((string)job["status"] == "completed", job.ToString());
                Require(ProfilerDriver.enabled == originalEnabled && ProfilerDriver.profileEditor == originalTarget, "restore");
                var frames = Call("frame_analysis", new { job_id = id, target_fps = 72, limit = 2 });
                Require((int)frames["frame_count"] > 1 && (int)frames["slowest"].Count() == 2, frames.ToString());
                var markers = Call("profile_markers", new { job_id = id, filter = Marker });
                var gc = Call("gc_allocations", new { job_id = id, limit = 100 });
                Debug.Log("PROF TEST frames " + frames.ToString(Newtonsoft.Json.Formatting.None));
                Debug.Log("PROF TEST markers " + markers.ToString(Newtonsoft.Json.Formatting.None));
                Debug.Log("PROF TEST GC " + gc["counter_frames"] + " frames, bytes " + gc["total_bytes"]);
                Require((int)markers["matches"] == 1 && (long)markers["markers"][0]["calls"] > 0, "marker");
                Require(gc["main_thread"]["parents"].Any(p => (string)p["name"] == Marker && (long)p["bytes"] >= 8192), "allocation parent");
                Require((long)gc["total_bytes"] == (long)job["statistics"]["total_gc_allocated_bytes"], "allocation total");
                ProfilerDriver.profileEditor = true;
                ProfilerDriver.enabled = true;
                id = (string)Call("run_profiler", new { action = "start", duration_seconds = 10 })["job_id"];
                stage++;
                return;
            }
            if (ProfilerJobManager.CurrentJob.capturedFrameCount < 5) return;
            var stop = Call("run_profiler", new { action = "stop", job_id = id });
            Require((bool)stop["success"] && ProfilerDriver.enabled && ProfilerDriver.profileEditor, "preserve user session");
            EditorApplication.update -= Tick;
            ProfilerDriver.enabled = originalEnabled;
            ProfilerDriver.profileEditor = originalTarget;
            SessionState.SetBool(PlayTest, true);
            EditorApplication.EnterPlaymode();
        }
        catch (Exception ex) { Exit(ex); }
    }

    private static void Exit(Exception ex)
    {
        SessionState.EraseBool(PlayTest);
        EditorApplication.update -= CheckPlayer;
        EditorApplication.update -= Tick;
        ProfilerJobManager.CancelRecording("end test");
        ProfilerDriver.enabled = originalEnabled;
        ProfilerDriver.profileEditor = originalTarget;
        if (ex == null) Debug.Log("PROF TEST PASSED");
        else Debug.LogError("FAIL " + ex);
        EditorApplication.Exit(ex == null ? 0 : 1);
    }
}
