using System;
using System.Collections.Generic;

namespace UnityExplorer.MCPBridge
{
    // All operations run on the Unity thread. Timestamps are monotonic milliseconds,
    // independent of timeScale. Never replay missed ticks after a slow frame.
    internal sealed class WatchJobs
    {
        internal const int MaxActive = 8, MaxStored = 16, MaxChanges = 100, MaxPage = 8;
        internal const int MinInterval = 100, MaxInterval = 5000, MaxTimeout = 300000;
        private readonly List<Job> jobs = new List<Job>();
        private int active;
        internal bool HasActive { get { return active != 0; } }

        private sealed class Job
        {
            internal string Id = Guid.NewGuid().ToString("N");
            internal string Session, Handle, Member, Error, Status = "running";
            internal long Start, Next, End;
            internal int Interval, Timeout, Samples;
            internal Func<object> Read;
            internal object Initial, Last;
            internal readonly List<Dictionary<string, object>> Changes = new List<Dictionary<string, object>>();
        }

        internal List<string> ActiveIds()
        {
            var ids = new List<string>();
            foreach (var job in jobs) if (job.Read != null) ids.Add(job.Id);
            return ids;
        }

        internal Dictionary<string, object> Start(string session, string handle, string member,
            Func<object> read, int interval, int timeout, long now)
        {
            if (interval < MinInterval || interval > MaxInterval ||
                timeout < 1000 || timeout <= interval || timeout > MaxTimeout)
                throw new ArgumentException("Use interval_ms 100..5000 and timeout_ms 1000..300000 longer than the interval.");
            if (active >= MaxActive) throw new InvalidOperationException("Stop an active watch first.");

            object value = ReadScalar(read);
            var job = new Job { Session = session, Handle = handle, Member = member,
                Interval = interval, Timeout = timeout, Start = now, Next = now + interval,
                Read = read, Samples = 1, Initial = value, Last = value };
            if (jobs.Count == MaxStored) jobs.RemoveAt(jobs.FindIndex(j => j.Read == null));
            jobs.Add(job);
            active++;
            return Page(job, now, 0, MaxPage);
        }

        private static object ReadScalar(Func<object> read)
        {
            object value = read();
            if (value == null) return null;
            if (value is char || value.GetType().IsEnum) value = value.ToString();
            if (value is string && ((string)value).Length > 1024)
                throw new NotSupportedException("Watch strings cannot exceed 1024 characters.");
            if (value is float || value is double)
            {
                double number = Convert.ToDouble(value);
                if (double.IsInfinity(number) || double.IsNaN(number))
                    throw new NotSupportedException("Watch numbers must be finite.");
            }
            return value;
        }

        private void Finish(Job job, string status, long now)
        {
            job.Read = null; // Release the Unity object, even while retaining the result.
            job.Status = status;
            job.End = now;
            active--;
        }

        private void Advance(Job job, string session, long now, bool stop)
        {
            if (job.Read == null) return;
            if (job.Session != session) { Finish(job, "session_changed", now); return; }
            if (now - job.Start >= job.Timeout) { Finish(job, "expired", now); return; }
            if (!stop && now < job.Next) return;
            try
            {
                object value = ReadScalar(job.Read);
                job.Samples++;
                job.Next = now + job.Interval;
                if (!object.Equals(job.Last, value))
                {
                    job.Changes.Add(new Dictionary<string, object> {
                        { "at_ms", now - job.Start }, { "before", job.Last }, { "after", value }
                    });
                    job.Last = value;
                }
                if (job.Changes.Count == MaxChanges) Finish(job, "limit_reached", now);
                else if (stop) Finish(job, "stopped", now);
            }
            catch (Exception ex)
            {
                job.Error = ex.GetBaseException().Message;
                Finish(job, "failed", now);
            }
        }

        internal void Tick(string session, long now)
        {
            foreach (var job in jobs) Advance(job, session, now, false);
        }

        internal void StopAll(long now)
        {
            foreach (var job in jobs) if (job.Read != null) Finish(job, "stopped", now);
        }

        internal Dictionary<string, object> Get(string id, string session, long now, bool stop, int cursor, int limit)
        {
            var job = jobs.Find(j => j.Id == id);
            if (job == null) return null;
            if (cursor < 0 || cursor > job.Changes.Count || limit < 1 || limit > MaxPage)
                throw new ArgumentException("Use cursor 0..total and limit 1..8.");
            // A stop takes a final sample even between ticks. Repeated stops are read-only.
            if (stop) Advance(job, session, now, true);
            return Page(job, now, cursor, limit);
        }

        private static Dictionary<string, object> Page(Job job, long now, int cursor, int limit)
        {
            int count = Math.Min(limit, job.Changes.Count - cursor);
            return new Dictionary<string, object> {
                { "watch_id", job.Id }, { "handle", job.Handle }, { "member", job.Member },
                { "status", job.Status }, { "done", job.Read == null }, { "error", job.Error },
                { "interval_ms", job.Interval }, { "timeout_ms", job.Timeout },
                { "elapsed_ms", (job.Read == null ? job.End : now) - job.Start },
                { "samples", job.Samples }, { "initial", job.Initial }, { "last", job.Last },
                { "changes", job.Changes.GetRange(cursor, count) }, { "total", job.Changes.Count },
                { "next_cursor", cursor + count }
            };
        }
    }
}
