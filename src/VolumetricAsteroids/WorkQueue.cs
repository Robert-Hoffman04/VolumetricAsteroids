using System;
using System.Collections.Concurrent;
using System.Threading;

namespace VolumetricAsteroids
{
    /// <summary>A few background threads shared by all asteroids. Jobs must not touch Unity objects and must catch their errors.</summary>
    public static class WorkQueue
    {
        private static readonly ConcurrentQueue<Action> Jobs = new ConcurrentQueue<Action>();
        private static readonly SemaphoreSlim Ready = new SemaphoreSlim(0);
        private static bool _started;

        public static void Add(Action job)
        {
            lock (Ready)
                if (!_started)
                {
                    _started = true;
                    int n = Settings.Workers > 0 ? Settings.Workers : Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
                    for (int i = 0; i < n; i++)
                        new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "VolumetricAsteroids " + i }.Start();
                }
            Jobs.Enqueue(job);
            Ready.Release();
        }

        private static void Loop()
        {
            for (;;) { Ready.Wait(); if (Jobs.TryDequeue(out Action job)) job(); }
        }
    }
}
