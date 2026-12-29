using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.Profiling;
using UnityMCP.Editor.Core;
using UnityMCP.Editor.Services;

namespace UnityMCP.Editor.Tools
{
    public static class PerformanceTools
    {
        private static ProfilerJob Completed(string id, int limit)
        {
            if (limit < 1 || limit > 100) throw MCPException.InvalidParams("limit must be 1–100.");
            var job = ProfilerJobManager.GetJob(id);
            if (job?.status != ProfilerJobStatus.Completed || job.analysis == null)
                throw MCPException.InvalidParams("Use a completed run_profiler job from this domain. Details expire on reload.");
            return job;
        }

        [MCPTool("frame_analysis", "Frame, CPU and GPU timing distributions, budget misses and slowest frames. " +
            "Unavailable metrics are null. Over-budget frames do not measure headset drops.", Category = "Profiler", ReadOnlyHint = true)]
        public static object Frames(
            [MCPParam("job_id", "Completed run_profiler job.", true)] string jobId,
            [MCPParam("target_fps", "Desired framerate, 1–1000.")] int fps = 72,
            [MCPParam("limit", "Number of slow frames, 1–100.")] int limit = 10)
        {
            if (fps < 1 || fps > 1000) throw MCPException.InvalidParams("target_fps must be 1–1000.");
            var job = Completed(jobId, limit);
            var frames = job.frameData;
            double budget = 1000d / fps;
            int misses = frames.Count(f => f.frameTimeMs > budget);
            return new
            {
                job_id = jobId, job.source, frame_count = frames.Count, unavailable_frames = job.unavailableFrames,
                target_fps = fps, budget_ms = Math.Round(budget, 4),
                average_fps = Math.Round(1000d / frames.Average(f => f.frameTimeMs), 2),
                over_budget = misses, over_budget_percent = Math.Round(misses * 100d / frames.Count, 2),
                frame_ms = ProfilerAnalysis.Distribution(frames.Select(f => f.frameTimeMs)),
                cpu_ms = ProfilerAnalysis.Distribution(frames.Select(f => f.cpuTimeMs)),
                gpu_ms = ProfilerAnalysis.Distribution(frames.Select(f => f.gpuTimeMs)),
                slowest = frames.OrderByDescending(f => f.frameTimeMs).Take(limit).Select(f => f.ToSerializable()).ToArray()
            };
        }

        [MCPTool("profile_markers", "Rank recorded main thread markers by self, inclusive or peak time, or calls. " +
            "Inclusive time includes children. Filter by marker name substring.", Category = "Profiler", ReadOnlyHint = true)]
        public static object Markers(
            [MCPParam("job_id", "Completed run_profiler job.", true)] string jobId,
            [MCPParam("filter", "Case-insensitive name fragment.")] string filter = "",
            [MCPParam("sort", "self, inclusive, peak or calls.")] string sort = "self",
            [MCPParam("limit", "Number of markers, 1–100.")] int limit = 20)
        {
            var job = Completed(jobId, limit);
            var analysis = job.analysis;
            var markers = analysis.Markers.Where(m => m.name.IndexOf(filter ?? "", StringComparison.OrdinalIgnoreCase) >= 0);
            var ranked = sort switch
            {
                "self" => markers.OrderByDescending(m => m.self),
                "inclusive" => markers.OrderByDescending(m => m.inclusive),
                "peak" => markers.OrderByDescending(m => m.peak),
                "calls" => markers.OrderByDescending(m => m.calls),
                _ => throw MCPException.InvalidParams("Unknown sort order.")
            };
            return new
            {
                job_id = jobId, job.source, thread = "main", detailed_frames = analysis.DetailedFrames,
                retained_frames = job.frameData.Count, matches = markers.Count(),
                markers = ranked.Take(limit).Select(m => new
                {
                    m.name, m.calls, self_ms = Math.Round(Math.Max(0, m.self), 6),
                    inclusive_ms = Math.Round(m.inclusive, 6), mean_call_ms = Math.Round(m.inclusive / m.calls, 6),
                    peak_ms = Math.Round(m.peak, 6), peak_frame = m.peakFrame, gc_bytes = m.bytes
                }).ToArray()
            };
        }

        [MCPTool("gc_allocations", "GC Allocated In Frame totals and highest allocation frames. " +
            "Groups recorded main-thread GC.Alloc samples by direct parent marker.", Category = "Profiler", ReadOnlyHint = true)]
        public static object Allocations(
            [MCPParam("job_id", "Completed run_profiler job.", true)] string jobId,
            [MCPParam("limit", "Top frames and allocating markers, 1–100.")] int limit = 10)
        {
            var job = Completed(jobId, limit);
            var frames = job.frameData.Where(f => f.gcAllocatedMemoryBytes >= 0).ToArray();
            var allocators = job.analysis.Markers.Where(m => m.allocations > 0).ToArray();
            return new
            {
                job_id = jobId, job.source, retained_frames = job.frameData.Count, counter_frames = frames.Length,
                total_bytes = frames.Length == 0 ? (long?)null : frames.Sum(f => f.gcAllocatedMemoryBytes),
                mean_bytes_per_frame = frames.Length == 0 ? (double?)null : Math.Round(frames.Average(f => f.gcAllocatedMemoryBytes), 2),
                frames_with_allocations = frames.Count(f => f.gcAllocatedMemoryBytes > 0),
                top_frames = frames.Where(f => f.gcAllocatedMemoryBytes > 0).OrderByDescending(f => f.gcAllocatedMemoryBytes)
                    .Take(limit).Select(f => new { frame_index = f.frameIndex, bytes = f.gcAllocatedMemoryBytes }).ToArray(),
                main_thread = new
                {
                    detailed_frames = job.analysis.DetailedFrames, missing_metadata = job.analysis.MissingMetadata,
                    attributed_bytes = allocators.Sum(m => m.bytes),
                    parents = allocators.OrderByDescending(m => m.bytes).Take(limit)
                        .Select(m => new { m.name, m.allocations, m.bytes }).ToArray()
                }
            };
        }

        private sealed class Snapshot
        {
            public readonly string id = Guid.NewGuid().ToString("N");
            public readonly long unixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            public readonly long allocated = Profiler.GetTotalAllocatedMemoryLong();
            public readonly long reserved = Profiler.GetTotalReservedMemoryLong();
            public readonly long managed = Profiler.GetMonoUsedSizeLong();
            public readonly long heap = Profiler.GetMonoHeapSizeLong();

            public object Difference(Snapshot baseline) => new
            {
                allocated_bytes = allocated - (baseline?.allocated ?? 0),
                reserved_bytes = reserved - (baseline?.reserved ?? 0),
                managed_used_bytes = managed - (baseline?.managed ?? 0),
                managed_heap_bytes = heap - (baseline?.heap ?? 0)
            };
        }

        private static readonly Queue<Snapshot> Snapshots = new Queue<Snapshot>();

        [MCPTool("memory_snapshot", "Sample Editor memory counters without a heap dump or forced collection. " +
            "Pass a previous snapshot_id as baseline_id for signed deltas. Keeps 16 snapshots until reload.",
            Category = "Profiler", ReadOnlyHint = true)]
        public static object Memory(
            [MCPParam("baseline_id", "Optional snapshot_id from an earlier call.")] string baselineId = null)
        {
            Snapshot baseline = null;
            if (!string.IsNullOrEmpty(baselineId))
            {
                baseline = Snapshots.FirstOrDefault(s => s.id == baselineId);
                if (baseline == null) throw MCPException.InvalidParams("Unknown or expired baseline_id.");
            }
            var snapshot = new Snapshot();
            if (Snapshots.Count == 16) Snapshots.Dequeue();
            Snapshots.Enqueue(snapshot);
            return new
            {
                snapshot_id = snapshot.id, source = "Unity Editor", timestamp_unix_ms = snapshot.unixMs,
                counters = snapshot.Difference(null), baseline_id = baseline?.id,
                delta = baseline == null ? null : snapshot.Difference(baseline)
            };
        }
    }
}
