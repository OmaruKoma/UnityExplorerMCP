using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace UnityExplorer.MCPBridge
{
    // The worker and Unity thread compete for the same transition out of Pending.
    // No socket wait or Unity call runs under the queue lock.
    internal sealed class QueuedRequest
    {
        private enum State { Pending, Running, Complete, Expired }
        private State state;
        private readonly Stopwatch age = Stopwatch.StartNew();
        private readonly int timeout;
        private string response;
        internal readonly string Body;
        internal readonly string Id = Guid.NewGuid().ToString("N");

        internal QueuedRequest(string body, int timeoutMs)
        {
            Body = body;
            timeout = timeoutMs;
        }

        internal bool TryStart()
        {
            lock (this)
            {
                if (state != State.Pending) return false;
                if (age.ElapsedMilliseconds >= timeout)
                {
                    state = State.Expired;
                    Monitor.PulseAll(this);
                    return false;
                }
                state = State.Running;
                return true;
            }
        }

        internal void Finish(string result)
        {
            lock (this)
            {
                response = result;
                state = State.Complete;
                Monitor.PulseAll(this);
            }
        }

        internal string Wait(out string error)
        {
            lock (this)
            {
                while (state == State.Pending || state == State.Running)
                {
                    long remaining = timeout - age.ElapsedMilliseconds;
                    if (remaining <= 0) break;
                    Monitor.Wait(this, (int)remaining);
                }
                if (state == State.Pending) state = State.Expired;
                error = state == State.Expired ? "REQUEST_EXPIRED" :
                        state == State.Running ? "OUTCOME_UNKNOWN" : null;
                return response;
            }
        }
    }

    internal sealed class RequestQueue
    {
        internal const int Capacity = 128;
        private readonly Queue<QueuedRequest> items = new Queue<QueuedRequest>();
        internal int Count { get { lock (items) return items.Count; } }

        internal bool TryEnqueue(QueuedRequest item)
        {
            lock (items)
            {
                if (items.Count >= Capacity) return false;
                items.Enqueue(item);
                return true;
            }
        }

        internal void Drain(Func<string, string, string> process, int maxRequests, int budgetMs)
        {
            Stopwatch elapsed = Stopwatch.StartNew();
            for (int i = 0; i < maxRequests && (i == 0 || elapsed.ElapsedMilliseconds < budgetMs); i++)
            {
                QueuedRequest item;
                lock (items)
                {
                    if (items.Count == 0) break;
                    item = items.Dequeue();
                }
                if (item.TryStart()) item.Finish(process(item.Body, item.Id));
            }
        }
    }
}
