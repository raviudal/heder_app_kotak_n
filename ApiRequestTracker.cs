using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace FyersDesktopApp
{
    public class ApiRequestRecord
    {
        public long Id { get; set; }
        public DateTime Timestamp { get; set; }
        public string TimeText { get { return Timestamp.ToString("HH:mm:ss.fff"); } }
        public string Method { get; set; }
        public string Endpoint { get; set; }
        public string Target { get; set; }
        public string Status { get; set; }
        public int HttpCode { get; set; }
        public long LatencyMs { get; set; }
        public bool IsRateLimit { get; set; }
        public bool IsError { get; set; }
        public bool IsCompleted { get; set; }
        public string RequestInfo { get; set; }
        public string ResponseInfo { get; set; }
    }

    public class ApiStatsSnapshot
    {
        public int RequestsLastSecond { get; set; }
        public int RequestsLastMinute { get; set; }
        public int PeakPerSecond { get; set; }
        public int PeakPerMinute { get; set; }
        public long TotalSent { get; set; }
        public long TotalReceived { get; set; }
        public long TotalRateLimits { get; set; }
        public long TotalErrors { get; set; }
        public int LimitPerSecond { get { return 5; } }
        public int LimitPerMinute { get { return 200; } }
        public int LimitPerDay { get { return 5000; } }
    }

    public static class ApiRequestTracker
    {
        private static readonly object _lock = new object();
        private static readonly List<ApiRequestRecord> _records = new List<ApiRequestRecord>();
        private static readonly Queue<DateTime> _sentTimestamps = new Queue<DateTime>();
        private static long _nextId = 1;
        private static long _totalSent = 0;
        private static long _totalReceived = 0;
        private static long _totalRateLimits = 0;
        private static long _totalErrors = 0;
        private static int _peakPerSecond = 0;
        private static int _peakPerMinute = 0;
        private const int MAX_RECORDS = 2000;

        public static event Action OnUpdated;

        public static long RecordSent(string method, string endpoint, string target, string requestInfo)
        {
            DateTime now = DateTime.Now;
            long id;
            lock (_lock)
            {
                id = _nextId++;
                _totalSent++;
                _sentTimestamps.Enqueue(now);
                PruneOldTimestamps(now);

                int perSec = _sentTimestamps.Count(t => (now - t).TotalSeconds <= 1.0);
                int perMin = _sentTimestamps.Count;
                if (perSec > _peakPerSecond) _peakPerSecond = perSec;
                if (perMin > _peakPerMinute) _peakPerMinute = perMin;

                _records.Add(new ApiRequestRecord
                {
                    Id = id,
                    Timestamp = now,
                    Method = method ?? "GET",
                    Endpoint = endpoint ?? "",
                    Target = target ?? "",
                    Status = "SENT...",
                    HttpCode = 0,
                    LatencyMs = 0,
                    IsCompleted = false,
                    RequestInfo = requestInfo ?? "",
                    ResponseInfo = "Waiting for response..."
                });

                if (_records.Count > MAX_RECORDS)
                {
                    _records.RemoveAt(0);
                }
            }

            var handler = OnUpdated;
            if (handler != null) handler();
            return id;
        }

        public static void RecordResponse(long id, int httpCode, string status, long latencyMs, bool isRateLimit, bool isError, string responseInfo)
        {
            lock (_lock)
            {
                _totalReceived++;
                if (isRateLimit) _totalRateLimits++;
                if (isError) _totalErrors++;

                var rec = _records.FirstOrDefault(r => r.Id == id);
                if (rec != null)
                {
                    rec.HttpCode = httpCode;
                    rec.Status = status ?? (httpCode > 0 ? httpCode.ToString() : "ERR");
                    rec.LatencyMs = latencyMs;
                    rec.IsRateLimit = isRateLimit;
                    rec.IsError = isError;
                    rec.IsCompleted = true;
                    rec.ResponseInfo = responseInfo ?? "";
                }
            }

            var handler = OnUpdated;
            if (handler != null) handler();
        }

        public static ApiStatsSnapshot GetStats()
        {
            DateTime now = DateTime.Now;
            lock (_lock)
            {
                PruneOldTimestamps(now);
                int perSec = _sentTimestamps.Count(t => (now - t).TotalSeconds <= 1.0);
                int perMin = _sentTimestamps.Count;
                return new ApiStatsSnapshot
                {
                    RequestsLastSecond = perSec,
                    RequestsLastMinute = perMin,
                    PeakPerSecond = _peakPerSecond,
                    PeakPerMinute = _peakPerMinute,
                    TotalSent = _totalSent,
                    TotalReceived = _totalReceived,
                    TotalRateLimits = _totalRateLimits,
                    TotalErrors = _totalErrors
                };
            }
        }

        public static List<ApiRequestRecord> GetRecordsSnapshot()
        {
            lock (_lock)
            {
                return _records.ToList();
            }
        }

        public static void Clear()
        {
            lock (_lock)
            {
                _records.Clear();
            }
            var handler = OnUpdated;
            if (handler != null) handler();
        }

        private static void PruneOldTimestamps(DateTime now)
        {
            while (_sentTimestamps.Count > 0 && (now - _sentTimestamps.Peek()).TotalSeconds > 60.0)
            {
                _sentTimestamps.Dequeue();
            }
        }
    }
}
