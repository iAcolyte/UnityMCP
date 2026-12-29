using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Utilities;

namespace UnityMCP.Editor.Tools
{
    public static class WatchVariables
    {
        private const int Capacity = 4096;
        private static Recording current;

        [MCPTool("watch_variables", "Record numeric fields, booleans or vector axes in Play Mode. " +
            "Poll with job_id. Use fresh JSON-RPC IDs. One active recording, up to 4096 samples.",
            Category = "Diagnostics", ReadOnlyHint = true)]
        public static object Watch(
            [MCPParam("action", "start, get_job or stop.")] string action = "start",
            [MCPParam("target_id", "Component ID or GameObject ID for start.")] long targetId = 0,
            [MCPParam("component", "Required for GameObject IDs.")] string component = null,
            [MCPParam("fields", "1–8 numeric fields, booleans or vector axes.")] string[] fields = null,
            [MCPParam("duration", "Game seconds to record, 0.1–60.")] double duration = 5,
            [MCPParam("sample", "Update or FixedUpdate.")] string sample = "FixedUpdate",
            [MCPParam("job_id", "ID returned by start.")] string jobId = null,
            [MCPParam("offset", "First sample index for get_job.")] int offset = 0,
            [MCPParam("limit", "Samples per response, 1–100.")] int limit = 50)
        {
            if (action == "start")
            {
                if (!EditorApplication.isPlaying || EditorApplication.isPaused)
                    throw MCPException.InvalidParams("Start during unpaused Play Mode.");
                if (current?.Running == true) throw MCPException.InvalidParams("Stop the active watch first.");
                if (!(duration >= 0.1 && duration <= 60) || (sample != "Update" && sample != "FixedUpdate"))
                    throw MCPException.InvalidParams("Use 0.1–60 seconds and Update or FixedUpdate.");
                var target = RuntimeMember.Target(targetId, component);
                var members = RuntimeMember.Select(target.GetType(), fields, 8);
                var recording = new Recording(target, members, duration, sample);
                Detach();
                SetSampler(sample == "Update" ? typeof(UnityEngine.PlayerLoop.Update) :
                    typeof(UnityEngine.PlayerLoop.FixedUpdate));
                current = recording;
                EditorApplication.update += Check;
                AssemblyReloadEvents.beforeAssemblyReload += Detach;
                EditorApplication.playModeStateChanged += OnPlayMode;
                return new { job_id = current.Id, status = "running", sample, duration };
            }
            if (current == null || current.Id != jobId) throw MCPException.InvalidParams("Unknown or expired job.");
            if (offset < 0 || limit < 1 || limit > 100) throw MCPException.InvalidParams("Invalid page.");
            if (action == "stop") Finish("stopped");
            else if (action != "get_job") throw MCPException.InvalidParams("Use start, get_job or stop.");
            return current.Report(offset, limit);
        }

        // Append only our own marker to the current loop, preserving other packages' callbacks.
        private static void SetSampler(Type phase)
        {
            var loop = PlayerLoop.GetCurrentPlayerLoop();
            bool changed = false;
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                ref var system = ref loop.subSystemList[i];
                var children = system.subSystemList;
                if (children == null) continue;
                if (phase != null && system.type == phase)
                {
                    system.subSystemList = children.Append(new PlayerLoopSystem
                        { type = typeof(WatchVariables), updateDelegate = Tick }).ToArray();
                    changed = true;
                }
                else if (phase == null && children.Any(x => x.type == typeof(WatchVariables)))
                {
                    system.subSystemList = children.Where(x => x.type != typeof(WatchVariables)).ToArray();
                    changed = true;
                }
            }
            if (changed) PlayerLoop.SetPlayerLoop(loop);
            else if (phase != null) throw MCPException.InvalidParams("Player loop phase unavailable.");
        }

        private static void Tick()
        {
            if (current?.Running != true || EditorApplication.isPaused) return;
            try { current.Capture(); }
            catch (Exception ex) { current.Status = "failed"; current.Error = ex.Message; }
        }

        private static void Check()
        {
            if (!current.Target) Finish("target_destroyed");
            else if (!current.Running) Detach();
        }

        private static void OnPlayMode(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode) Finish("play_mode_ended");
        }

        private static void Finish(string reason)
        {
            if (current.Running) current.Status = reason;
            Detach();
        }

        private static void Detach()
        {
            if (current == null) return;
            EditorApplication.update -= Check;
            AssemblyReloadEvents.beforeAssemblyReload -= Detach;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            SetSampler(null);
        }

        private sealed class Recording
        {
            internal readonly string Id = Guid.NewGuid().ToString("N");
            internal readonly Component Target;
            internal string Status = "running";
            internal string Error;
            internal bool Running => Status == "running";
            private readonly string sample;
            private readonly string[] names;
            private readonly Func<Component, double>[] readers;
            private readonly double duration;
            private readonly double[,] values;
            private readonly double[] times = new double[Capacity];
            private readonly int[] frames = new int[Capacity];
            private double start;
            private int count;

            internal Recording(Component target, RuntimeMember[] members, double duration, string sample)
            {
                Target = target;
                this.duration = duration;
                this.sample = sample;
                names = members.Select(m => m.Name).ToArray();
                readers = members.Select(m => m.Sampler()).ToArray();
                values = new double[Capacity, readers.Length];
            }

            // No reflection, serialization or growing collections in the player loop.
            internal void Capture()
            {
                if (!Target) { Status = "target_destroyed"; return; }
                double now = sample == "Update" ? Time.timeAsDouble : Time.fixedTimeAsDouble;
                if (count == 0) start = now;
                times[count] = now - start;
                frames[count] = Time.frameCount;
                for (int j = 0; j < readers.Length; j++) values[count, j] = readers[j](Target);
                count++;
                if (now - start >= duration) Status = "completed";
                else if (count == Capacity) Status = "capacity_reached";
            }

            internal object Report(int offset, int limit)
            {
                var history = new List<object>();
                int end = (int)Math.Min(count, (long)offset + limit);
                for (int i = offset; i < end; i++)
                {
                    var row = new double[names.Length];
                    for (int j = 0; j < names.Length; j++) row[j] = values[i, j];
                    history.Add(new { index = i, frame = frames[i], seconds = times[i], values = row });
                }
                var stats = new Dictionary<string, object>();
                for (int j = 0; count > 0 && j < names.Length; j++)
                {
                    double min = values[0, j], max = min, delta = 0;
                    int? peak = null;
                    for (int i = 1; i < count; i++)
                    {
                        min = Math.Min(min, values[i, j]);
                        max = Math.Max(max, values[i, j]);
                        double jump = Math.Abs(values[i, j] - values[i - 1, j]);
                        if (jump > delta) { delta = jump; peak = i; }
                    }
                    stats[names[j]] = new { min, max, max_abs_delta = delta, jump_index = peak };
                }
                return new { job_id = Id, status = Status, error = Error, sample, count, fields = names,
                    stats, history, next_offset = end < count ? (int?)end : null };
            }
        }
    }
}
