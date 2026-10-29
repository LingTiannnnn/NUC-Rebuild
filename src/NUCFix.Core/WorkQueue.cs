using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NUCFix.Core
{
    internal sealed class WorkItem
    {
        public string Key;
        public Func<object> Body;
        public bool Picked;
        public readonly TaskCompletionSource<object> Completion = new TaskCompletionSource<object>();
    }

    // All access to the UniwillService channel goes through this queue on a single thread.
    // Items sharing a key collapse into one: a UI dragging a slider produces one hardware write,
    // not one per pixel. Collapsing always keeps the newest body.
    internal sealed class WorkQueue
    {
        private readonly BlockingCollection<WorkItem> _items = new BlockingCollection<WorkItem>();
        private readonly Dictionary<string, WorkItem> _pending = new Dictionary<string, WorkItem>();
        private readonly object _gate = new object();

        private bool _closed;
        private Exception _closedError;

        public WorkItem Enqueue(string key, Func<object> body)
        {
            lock (_gate)
            {
                if (_closed)
                {
                    WorkItem rejected = new WorkItem();
                    rejected.Completion.TrySetException(_closedError ?? new ObjectDisposedException("NUCFix.Core"));
                    return rejected;
                }

                if (key != null)
                {
                    WorkItem existing;
                    // Only a queued item can take a new body. A picked item is already being
                    // handed to the worker, so the newer request needs its own item.
                    if (_pending.TryGetValue(key, out existing) && !existing.Picked)
                    {
                        existing.Body = body;
                        return existing;
                    }
                }

                WorkItem item = new WorkItem();
                item.Key = key;
                item.Body = body;
                if (key != null) _pending[key] = item;
                _items.Add(item);
                return item;
            }
        }

        public WorkItem Take(int milliseconds)
        {
            WorkItem item;
            if (!_items.TryTake(out item, milliseconds) || item == null) return null;

            lock (_gate) item.Picked = true;
            return item;
        }

        public void Complete(WorkItem item, object result, Exception error)
        {
            lock (_gate)
            {
                if (item.Key != null)
                {
                    WorkItem current;
                    if (_pending.TryGetValue(item.Key, out current) && ReferenceEquals(current, item))
                        _pending.Remove(item.Key);
                }
            }

            if (error != null) item.Completion.TrySetException(error);
            else item.Completion.TrySetResult(result);
        }

        // Rejects new work and fails everything that will never run, including items the worker
        // never picked up.
        public void Close(Exception error)
        {
            List<WorkItem> abandoned;
            lock (_gate)
            {
                _closed = true;
                _closedError = error;
                abandoned = new List<WorkItem>(_pending.Values);
                _pending.Clear();
                _items.CompleteAdding();
            }

            foreach (WorkItem item in abandoned) item.Completion.TrySetException(error);

            WorkItem leftover;
            while (_items.TryTake(out leftover))
            {
                leftover.Completion.TrySetException(error);
            }
        }
    }
}
