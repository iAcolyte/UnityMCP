using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEditorInternal;

namespace UnityMCP.Editor.Services
{
    /// <summary>
    /// Status of a profiler job.
    /// </summary>
    public enum ProfilerJobStatus
    {
        Recording,
        Completed,
        Failed
    }

    /// <summary>
    /// Represents a captured profiler frame.
    /// </summary>
    [Serializable]
    public class ProfilerFrameData
    {
        public int frameIndex;
        public float frameTimeMs;
        public float cpuTimeMs;
        public float gpuTimeMs;
        public int drawCalls;
        public int triangles;
        public int vertices;
        public long totalAllocatedMemoryBytes;
        public long gcAllocatedMemoryBytes;

        public object ToSerializable()
        {
            return new
            {
                frame_index = frameIndex,
                frame_time_ms = Math.Round(frameTimeMs, 3),
                cpu_time_ms = cpuTimeMs > 0 ? Math.Round(cpuTimeMs, 3) : (double?)null,
                gpu_time_ms = gpuTimeMs > 0 ? Math.Round(gpuTimeMs, 3) : (double?)null,
                draw_calls = drawCalls >= 0 ? drawCalls : (long?)null,
                triangles = triangles >= 0 ? triangles : (int?)null,
                vertices = vertices >= 0 ? vertices : (int?)null,
                total_allocated_memory_bytes = totalAllocatedMemoryBytes >= 0 ? totalAllocatedMemoryBytes : (long?)null,
                gc_allocated_memory_bytes = gcAllocatedMemoryBytes >= 0 ? gcAllocatedMemoryBytes : (long?)null
            };
        }
    }

    /// <summary>
    /// Represents aggregated profiler statistics.
    /// </summary>
    [Serializable]
    public class ProfilerStatistics
    {
        public int frameCount;
        public float averageFrameTimeMs;
        public float minFrameTimeMs;
        public float maxFrameTimeMs;
        public float averageCpuTimeMs;
        public float averageGpuTimeMs;
        public int averageDrawCalls;
        public long peakAllocatedMemoryBytes;
        public long totalGcAllocatedBytes;

        public object ToSerializable()
        {
            return new
            {
                frame_count = frameCount,
                average_frame_time_ms = Math.Round(averageFrameTimeMs, 3),
                min_frame_time_ms = Math.Round(minFrameTimeMs, 3),
                max_frame_time_ms = Math.Round(maxFrameTimeMs, 3),
                average_cpu_time_ms = averageCpuTimeMs > 0 ? Math.Round(averageCpuTimeMs, 3) : (double?)null,
                average_gpu_time_ms = averageGpuTimeMs > 0 ? Math.Round(averageGpuTimeMs, 3) : (double?)null,
                average_draw_calls = averageDrawCalls >= 0 ? averageDrawCalls : (long?)null,
                peak_allocated_memory_bytes = peakAllocatedMemoryBytes >= 0 ? peakAllocatedMemoryBytes : (long?)null,
                total_gc_allocated_bytes = totalGcAllocatedBytes >= 0 ? totalGcAllocatedBytes : (long?)null
            };
        }
    }

    /// <summary>
    /// Represents a profiler job that tracks the state of an asynchronous profiler recording.
    /// </summary>
    [Serializable]
    public class ProfilerJob
    {
        /// <summary>
        /// Maximum number of frames to store to prevent memory issues.
        /// </summary>
        public const int MaxFramesToStore = 500;

        public string jobId;
        public ProfilerJobStatus status;
        public long startedUnixMs;
        public long finishedUnixMs;
        public long lastUpdateUnixMs;
        public int targetDurationSeconds;
        public int capturedFrameCount;
        public string error;
        public bool includeFrameDetails;

        // Frame data stored separately to avoid serialization overhead
        [NonSerialized]
        public List<ProfilerFrameData> frameData = new List<ProfilerFrameData>();

        // Computed statistics
        public ProfilerStatistics statistics;
        public string source;
        public int unavailableFrames;
        public int warmupSeconds;
        [NonSerialized] internal ProfilerAnalysis analysis;

        /// <summary>
        /// Creates a new profiler job.
        /// </summary>
        public static ProfilerJob Create(int durationSeconds, bool includeFrameDetails)
        {
            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return new ProfilerJob
            {
                jobId = Guid.NewGuid().ToString("N").Substring(0, 12),
                status = ProfilerJobStatus.Recording,
                startedUnixMs = nowMs,
                lastUpdateUnixMs = nowMs,
                targetDurationSeconds = durationSeconds,
                capturedFrameCount = 0,
                includeFrameDetails = includeFrameDetails,
                frameData = new List<ProfilerFrameData>()
            };
        }

        /// <summary>
        /// Adds frame data to the job.
        /// </summary>
        public void AddFrameData(ProfilerFrameData frame)
        {
            if (frameData == null)
            {
                frameData = new List<ProfilerFrameData>();
            }

            if (frameData.Count < MaxFramesToStore)
            {
                frameData.Add(frame);
            }
            capturedFrameCount++;
            lastUpdateUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        /// <summary>
        /// Completes the job and computes statistics.
        /// </summary>
        public void Complete()
        {
            status = ProfilerJobStatus.Completed;
            finishedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            lastUpdateUnixMs = finishedUnixMs;
            ComputeStatistics();
        }

        /// <summary>
        /// Marks the job as failed with an error message.
        /// </summary>
        public void SetError(string errorMessage)
        {
            error = errorMessage;
            status = ProfilerJobStatus.Failed;
            finishedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            lastUpdateUnixMs = finishedUnixMs;
        }

        /// <summary>
        /// Checks if the recording duration has exceeded the target.
        /// </summary>
        public bool HasExceededDuration()
        {
            if (status != ProfilerJobStatus.Recording)
            {
                return false;
            }

            long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long elapsedMs = nowMs - startedUnixMs;
            return elapsedMs >= ((targetDurationSeconds + warmupSeconds) * 1000);
        }

        /// <summary>
        /// Gets elapsed recording time in seconds.
        /// </summary>
        public double GetElapsedSeconds()
        {
            long endMs = status == ProfilerJobStatus.Recording
                ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                : finishedUnixMs;
            return (endMs - startedUnixMs) / 1000.0;
        }

        private void ComputeStatistics()
        {
            if (frameData == null || frameData.Count == 0)
            {
                statistics = new ProfilerStatistics { frameCount = capturedFrameCount };
                return;
            }

            statistics = new ProfilerStatistics
            {
                frameCount = capturedFrameCount,
                averageFrameTimeMs = frameData.Average(f => f.frameTimeMs),
                minFrameTimeMs = frameData.Min(f => f.frameTimeMs),
                maxFrameTimeMs = frameData.Max(f => f.frameTimeMs),
                averageCpuTimeMs = frameData.Where(f => f.cpuTimeMs > 0).Select(f => f.cpuTimeMs).DefaultIfEmpty().Average(),
                averageGpuTimeMs = frameData.Where(f => f.gpuTimeMs > 0).Select(f => f.gpuTimeMs).DefaultIfEmpty().Average(),
                averageDrawCalls = (int)frameData.Where(f => f.drawCalls >= 0).Select(f => f.drawCalls).DefaultIfEmpty(-1).Average(),
                peakAllocatedMemoryBytes = frameData.Max(f => f.totalAllocatedMemoryBytes),
                totalGcAllocatedBytes = frameData.Any(f => f.gcAllocatedMemoryBytes < 0) ? -1 : frameData.Sum(f => f.gcAllocatedMemoryBytes)
            };
        }

        /// <summary>
        /// Converts the job to a serializable format for JSON output.
        /// </summary>
        public object ToSerializable(bool includeDetails)
        {
            var jobData = new Dictionary<string, object>
            {
                { "job_id", jobId },
                { "status", status.ToString().ToLowerInvariant() },
                { "started_unix_ms", startedUnixMs },
                { "target_duration_seconds", targetDurationSeconds },
                { "elapsed_seconds", Math.Round(GetElapsedSeconds(), 2) },
                { "captured_frame_count", capturedFrameCount },
                { "source", source },
                { "warmup_seconds", warmupSeconds },
                { "unavailable_frames", unavailableFrames },
                { "detailed_frames", analysis?.DetailedFrames },
                { "analysis_available", status == ProfilerJobStatus.Completed && analysis != null }
            };

            if (finishedUnixMs > 0)
            {
                jobData["finished_unix_ms"] = finishedUnixMs;
            }

            if (!string.IsNullOrEmpty(error))
            {
                jobData["error"] = error;
            }

            if (status == ProfilerJobStatus.Completed && statistics != null)
            {
                jobData["statistics"] = statistics.ToSerializable();
            }

            if (includeDetails && includeFrameDetails && frameData != null && frameData.Count > 0)
            {
                // Limit frame details to avoid huge responses
                int framesToInclude = Math.Min(frameData.Count, 100);
                jobData["frame_data"] = frameData
                    .Take(framesToInclude)
                    .Select(f => f.ToSerializable())
                    .ToList();

                if (frameData.Count > framesToInclude)
                {
                    jobData["frame_data_truncated"] = true;
                    jobData["frame_data_total"] = frameData.Count;
                }
            }

            return jobData;
        }
    }

    /// <summary>
    /// Serializable container for jobs stored in SessionState.
    /// </summary>
    [Serializable]
    internal class ProfilerJobStorage
    {
        public List<ProfilerJob> jobs = new List<ProfilerJob>();
    }

    /// <summary>
    /// Manages asynchronous profiler job state, persisting across domain reloads via SessionState.
    /// </summary>
    public static class ProfilerJobManager
    {
        private const string SessionStateKey = "UnityMCP.ProfilerJobManager.Jobs";
        private const int MaxJobsToKeep = 5;
        private static readonly object LockObject = new object();

        private static ProfilerJob _currentJob;
        private static ProfilerJobStorage _storage;
        private static bool _isRecording;

        private static bool previousEnabled, previousEditor, recordingEditor;
        private static int firstFrame, connection;
        private static double startTime;

        /// <summary>
        /// Gets the currently recording job, if any.
        /// </summary>
        public static ProfilerJob CurrentJob
        {
            get
            {
                EnsureInitialized();
                return _currentJob;
            }
        }

        /// <summary>
        /// Checks if a profiler recording is currently in progress.
        /// </summary>
        public static bool IsRecording
        {
            get
            {
                EnsureInitialized();
                return _isRecording && _currentJob != null && _currentJob.status == ProfilerJobStatus.Recording;
            }
        }

        /// <summary>
        /// Initialize from SessionState when domain reloads.
        /// </summary>
        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            LoadFromSessionState();
            CleanupOrphanedJobs();
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            EditorApplication.quitting += BeforeReload;
            EditorApplication.update -= OnEditorUpdate;
            EditorApplication.update += OnEditorUpdate;
        }

        private static void EnsureInitialized()
        {
            if (_storage == null)
            {
                LoadFromSessionState();
            }
        }

        private static void LoadFromSessionState()
        {
            lock (LockObject)
            {
                string json = SessionState.GetString(SessionStateKey, "");
                if (!string.IsNullOrEmpty(json))
                {
                    try
                    {
                        _storage = JsonUtility.FromJson<ProfilerJobStorage>(json);
                    }
                    catch (Exception exception)
                    {
                        Debug.LogWarning($"[ProfilerJobManager] Failed to load jobs from SessionState: {exception.Message}");
                        _storage = new ProfilerJobStorage();
                    }
                }
                else
                {
                    _storage = new ProfilerJobStorage();
                }

                // Native frame views cannot be resumed after a reload.
                _currentJob = null;
                _isRecording = false;
            }
        }

        private static void SaveToSessionState()
        {
            lock (LockObject)
            {
                if (_storage == null)
                {
                    _storage = new ProfilerJobStorage();
                }

                // Enforce max jobs limit
                while (_storage.jobs.Count > MaxJobsToKeep)
                {
                    var oldestCompleted = _storage.jobs
                        .Where(j => j.status != ProfilerJobStatus.Recording)
                        .OrderBy(j => j.startedUnixMs)
                        .FirstOrDefault();

                    if (oldestCompleted != null)
                    {
                        _storage.jobs.Remove(oldestCompleted);
                    }
                    else
                    {
                        break;
                    }
                }

                string json = JsonUtility.ToJson(_storage);
                SessionState.SetString(SessionStateKey, json);
            }
        }

        private static void CleanupOrphanedJobs()
        {
            lock (LockObject)
            {
                if (_storage == null)
                {
                    return;
                }

                foreach (var job in _storage.jobs.Where(j => j.status == ProfilerJobStatus.Recording))
                {
                    // If we have a recording job but _isRecording is false, it was orphaned
                    if (!_isRecording)
                    {
                        job.SetError("Job was orphaned after domain reload");
                        Debug.LogWarning($"[ProfilerJobManager] Marked orphaned job {job.jobId} as failed");
                    }
                }

                _currentJob = _storage.jobs.FirstOrDefault(j => j.status == ProfilerJobStatus.Recording);
                SaveToSessionState();
            }
        }

        private static void BeforeReload() => CancelRecording("Recording interrupted by reload or shutdown.");

        private static void OnEditorUpdate()
        {
            if (!IsRecording) return;
            if (ProfilerDriver.connectedProfiler != connection || !ProfilerDriver.enabled ||
                ProfilerDriver.profileEditor != recordingEditor)
            {
                CancelRecording("Profiler stopped or target changed.");
                return;
            }
            int last = ProfilerDriver.lastFrameIndex;
            double elapsed = EditorApplication.timeSinceStartup - startTime;
            if (elapsed < _currentJob.warmupSeconds)
            {
                firstFrame = last + 1;
                return;
            }
            _currentJob.capturedFrameCount = Math.Max(0, last - firstFrame + 1);
            if (elapsed >= _currentJob.warmupSeconds + _currentJob.targetDurationSeconds)
                StopRecording();
        }

        public static ProfilerJob StartJob(int durationSeconds, bool includeFrameDetails, int warmupSeconds = 0)
        {
            EnsureInitialized();
            if (_isRecording) return null;
            previousEnabled = ProfilerDriver.enabled;
            previousEditor = ProfilerDriver.profileEditor;
            connection = ProfilerDriver.connectedProfiler;
            try
            {
                // Leave an existing Profiler session and its selected target intact.
                if (!previousEnabled)
                {
                    ProfilerDriver.profileEditor = !EditorApplication.isPlaying;
                    ProfilerDriver.enabled = true;
                }
                var job = ProfilerJob.Create(durationSeconds, includeFrameDetails);
                recordingEditor = ProfilerDriver.profileEditor;
                string identifier = ProfilerDriver.GetConnectionIdentifier(connection);
                job.source = recordingEditor ? "Unity Editor" :
                    identifier == "Editor" ? "Unity Editor (Play Mode)" : identifier;
                job.warmupSeconds = warmupSeconds;
                firstFrame = Math.Max(0, ProfilerDriver.lastFrameIndex + 1);
                startTime = EditorApplication.timeSinceStartup;
                _currentJob = job;
                _storage.jobs.Add(job);
                _isRecording = true;
                SaveToSessionState();
                return job;
            }
            catch
            {
                Restore();
                throw;
            }
        }

        private static void Restore()
        {
            if (!previousEnabled && ProfilerDriver.connectedProfiler == connection &&
                ProfilerDriver.profileEditor == recordingEditor)
            {
                ProfilerDriver.enabled = false;
                ProfilerDriver.profileEditor = previousEditor;
            }
            _isRecording = false;
            _currentJob = null;
        }

        public static ProfilerJob StopRecording()
        {
            if (!IsRecording) return null;
            var job = _currentJob;
            try
            {
                if (ProfilerDriver.connectedProfiler != connection || ProfilerDriver.profileEditor != recordingEditor ||
                    EditorApplication.timeSinceStartup - startTime < job.warmupSeconds)
                    throw new InvalidOperationException("Target changed or warmup incomplete.");
                if (!previousEnabled) ProfilerDriver.enabled = false;
                job.capturedFrameCount = 0;
                job.analysis = new ProfilerAnalysis();
                job.analysis.Read(job, firstFrame, ProfilerDriver.lastFrameIndex);
                if (job.frameData.Count == 0)
                    throw new InvalidOperationException("No recorded frames. Check the Profiler target and Play Mode.");
                job.Complete();
            }
            catch (Exception ex) { job.SetError(ex.Message); }
            finally { Restore(); }
            SaveToSessionState();
            return job;
        }

        public static ProfilerJob GetJob(string jobId)
        {
            EnsureInitialized();
            return _storage.jobs.FirstOrDefault(j => j.jobId == jobId);
        }

        public static void CancelRecording(string reason)
        {
            if (!IsRecording) return;
            _currentJob.SetError(reason);
            Restore();
            SaveToSessionState();
        }
    }
}
