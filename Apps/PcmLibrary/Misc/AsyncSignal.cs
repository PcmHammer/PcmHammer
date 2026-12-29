// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace PcmHacking
{
    /// <summary>
    /// An auto-reset signal that can be awaited with a timeout. <see cref="Set"/> wakes the waiter,
    /// or the next one to wait if nobody is waiting yet.
    /// </summary>
    /// <remarks>
    /// The waiter's code never runs on the thread that calls <see cref="Set"/>: a device's reader
    /// signals from its own thread, and must not be borrowed to run the code that was waiting.
    /// A waiter may occasionally wake with nothing to do; callers check their condition again.
    /// </remarks>
    internal sealed class AsyncSignal
    {
        private readonly object sync = new object();
        private TaskCompletionSource<bool> pending = Create();

        /// <summary>
        /// Wake the waiter.
        /// </summary>
        public void Set()
        {
            lock (this.sync)
            {
                this.pending.TrySetResult(true);
            }
        }

        /// <summary>
        /// Wait for the signal for up to the timeout. True when signalled.
        /// </summary>
        public async Task<bool> WaitAsync(int timeoutMilliseconds, CancellationToken cancellationToken = default)
        {
            Task signalled;
            lock (this.sync)
            {
                if (this.pending.Task.IsCompleted)
                {
                    this.pending = Create();
                    return true;
                }

                signalled = this.pending.Task;
            }

            if (timeoutMilliseconds <= 0)
            {
                return false;
            }

            using (CancellationTokenSource stopDelay = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                Task delay = Task.Delay(timeoutMilliseconds, stopDelay.Token);
                Task first = await Task.WhenAny(signalled, delay).ConfigureAwait(false);
                stopDelay.Cancel();

                if (first != signalled)
                {
                    return false;
                }
            }

            lock (this.sync)
            {
                if (ReferenceEquals(this.pending.Task, signalled))
                {
                    this.pending = Create();
                }
            }

            return true;
        }

        private static TaskCompletionSource<bool> Create()
        {
            return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>
    /// A bounded queue that one side fills and the other awaits. When full, the oldest item is
    /// dropped to make room, and counted.
    /// </summary>
    /// <remarks>
    /// Public so the drivers outside this library, such as J2534, can use it for their readers.
    /// </remarks>
    public sealed class AsyncQueue<T>
    {
        private readonly Queue<T> items = new Queue<T>();
        private readonly AsyncSignal added = new AsyncSignal();
        private readonly int capacity;
        private long dropped;

        public AsyncQueue(int capacity)
        {
            this.capacity = capacity;
        }

        /// <summary>
        /// Items dropped because the queue was full.
        /// </summary>
        public long Dropped => Interlocked.Read(ref this.dropped);

        public void Enqueue(T item)
        {
            lock (this.items)
            {
                if (this.items.Count >= this.capacity)
                {
                    this.items.Dequeue();
                    Interlocked.Increment(ref this.dropped);
                }

                this.items.Enqueue(item);
            }

            this.added.Set();
        }

        public void Clear()
        {
            lock (this.items)
            {
                this.items.Clear();
            }
        }

        /// <summary>
        /// Take the next item, waiting up to the timeout for one. False when none arrived.
        /// </summary>
        public async Task<(bool ok, T item)> DequeueAsync(int timeoutMilliseconds, CancellationToken cancellationToken = default)
        {
            Stopwatch waited = Stopwatch.StartNew();
            while (true)
            {
                lock (this.items)
                {
                    if (this.items.Count > 0)
                    {
                        return (true, this.items.Dequeue());
                    }
                }

                long remaining = timeoutMilliseconds - waited.ElapsedMilliseconds;
                if (remaining <= 0 || cancellationToken.IsCancellationRequested)
                {
                    return (false, default!);
                }

                await this.added.WaitAsync((int)remaining, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
