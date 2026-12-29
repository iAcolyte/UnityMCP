using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Profiling;
using UnityEditorInternal;

namespace UnityMCP.Editor.Services
{
    // Analyze completed Unity frames only. Never count an EditorApplication.update as a frame.
    internal sealed class ProfilerAnalysis
    {
        private const int MaxSamples = 1000000;
        private const int MaxMarkers = 8192;
        private readonly Dictionary<string, Marker> markers = new Dictionary<string, Marker>();
        private readonly Dictionary<int, string> names = new Dictionary<int, string>();
        private readonly Stack<(int end, Marker marker)> parents = new Stack<(int, Marker)>();
        private int scanned;
        internal int DetailedFrames { get; private set; }
        internal int MissingMetadata { get; private set; }

        internal sealed class Marker
        {
            public string name;
            public long calls, allocations, bytes;
            public int peakFrame;
            public double inclusive, self, peak;
        }

        internal IEnumerable<Marker> Markers => markers.Values;

        internal void Read(ProfilerJob job, int first, int last)
        {
            int begin = Math.Max(first, Math.Max(ProfilerDriver.firstFrameIndex, last - ProfilerJob.MaxFramesToStore + 1));
            // Start at the most recent frame so the detailed sample budget covers the end of the scenario.
            for (int i = last; i >= begin; i--)
            {
                using var frame = ProfilerDriver.GetRawFrameDataView(i, 0);
                if (frame == null || !frame.valid || frame.frameTimeMs <= 0) continue;
                job.AddFrameData(new ProfilerFrameData
                {
                    frameIndex = i,
                    frameTimeMs = frame.frameTimeMs,
                    cpuTimeMs = (float)((Counter(frame, "CPU Total Frame Time") ?? 0) / 1000000d),
                    gpuTimeMs = frame.frameGpuTimeMs,
                    drawCalls = RenderCounter(frame, "Draw Calls Count"),
                    triangles = RenderCounter(frame, "Triangles Count"),
                    vertices = RenderCounter(frame, "Vertices Count"),
                    totalAllocatedMemoryBytes = Counter(frame, "Total Used Memory") ?? -1,
                    gcAllocatedMemoryBytes = Counter(frame, "GC Allocated In Frame") ?? -1
                });
                if (frame.sampleCount > 0 && scanned + frame.sampleCount <= MaxSamples)
                    ReadThread(frame);
                else scanned = MaxSamples;
            }
            job.frameData.Reverse();
            job.unavailableFrames = Math.Max(0, last - first + 1 - job.frameData.Count);
            names.Clear();
            parents.Clear();
        }

        private static long? Counter(RawFrameDataView frame, string name)
        {
            int id = frame.GetMarkerId(name);
            return id < 0 ? null : frame.GetCounterValueAsLong(id);
        }

        private static int RenderCounter(RawFrameDataView frame, string name)
        {
            int id = frame.GetMarkerId(name);
            return id < 0 ? -1 : frame.GetCounterValueAsInt(id);
        }

        // Raw samples are in preorder. Subtract each immediate child exactly once to get self time.
        private void ReadThread(RawFrameDataView frame)
        {
            parents.Clear();
            int allocationId = frame.GetMarkerId("GC.Alloc");
            for (int i = 0; i < frame.sampleCount; i++)
            {
                while (parents.Count != 0 && parents.Peek().end < i) parents.Pop();
                var parent = parents.Count == 0 ? null : parents.Peek().marker;
                int id = frame.GetSampleMarkerId(i);
                if (!names.TryGetValue(id, out string name))
                {
                    name = frame.GetSampleName(i) ?? "<unnamed>";
                    if (id >= 0 && names.Count < MaxMarkers) names[id] = name;
                }
                if (!markers.TryGetValue(name, out Marker marker))
                {
                    if (markers.Count >= MaxMarkers) name = "<other markers>";
                    if (!markers.TryGetValue(name, out marker))
                        markers[name] = marker = new Marker { name = name };
                }
                double elapsed = frame.GetSampleTimeMs(i);
                marker.calls++;
                marker.inclusive += elapsed;
                marker.self += elapsed;
                if (parent != null) parent.self -= elapsed;
                if (marker.calls == 1 || elapsed > marker.peak)
                {
                    marker.peak = elapsed;
                    marker.peakFrame = frame.frameIndex;
                }
                if (allocationId >= 0 && id == allocationId)
                {
                    if (frame.GetSampleMetadataCount(i) > 0)
                    {
                        var owner = parent ?? marker;
                        owner.allocations++;
                        owner.bytes += frame.GetSampleMetadataAsLong(i, 0);
                    }
                    else MissingMetadata++;
                }
                int descendants = frame.GetSampleChildrenCountRecursive(i);
                if (descendants > 0) parents.Push((i + descendants, marker));
            }
            scanned += frame.sampleCount;
            DetailedFrames++;
        }

        internal static object Distribution(IEnumerable<float> source)
        {
            var values = source.Where(x => x > 0 && !float.IsInfinity(x)).OrderBy(x => x).ToArray();
            if (values.Length == 0) return null;
            double Percentile(double p) => Math.Round(values[(int)Math.Ceiling(p * values.Length) - 1], 4);
            return new
            {
                samples = values.Length, mean = Math.Round(values.Average(), 4),
                p50 = Percentile(.50), p95 = Percentile(.95), p99 = Percentile(.99), max = Percentile(1)
            };
        }
    }
}
