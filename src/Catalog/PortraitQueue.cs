using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using Package = RavenfieldMemory.Catalog.Package;

namespace RavenfieldMemory
{
    // Both Jello pickers render the same per-team portrait. Keep their jobs
    // separate so that closing one window never cancels the other.
    internal sealed class PortraitQueue
    {
        internal sealed class Job
        {
            internal ActorSkin Skin;
            internal UnityEngine.Object Target;
            internal int Team;
            internal string Path;
            internal Package Owner;
            internal Task<byte[]> Read;
        }

        readonly Queue<Job> pending = new Queue<Job>();
        readonly Queue<Job> reading = new Queue<Job>();
        readonly Queue<Queue<Job>> missing = new Queue<Queue<Job>>();
        readonly Dictionary<Package, Queue<Job>> groups = new Dictionary<Package, Queue<Job>>();
        Package loading;
        internal int Hits, Renders;
        internal bool Active { get; private set; }

        internal void Add(UnityEngine.Object target, ActorSkin skin, int team, string path)
        {
            Active = true;
            pending.Enqueue(new Job { Target = target, Skin = skin, Team = team, Path = path, Owner = Catalog.OwnerOf(skin) });
        }

        void Miss(Job job)
        {
            Queue<Job> group;
            if (job.Owner == null || !groups.TryGetValue(job.Owner, out group))
            {
                group = new Queue<Job>();
                if (job.Owner != null) groups.Add(job.Owner, group);
                missing.Enqueue(group);
            }
            group.Enqueue(job);
        }

        internal void Tick(Func<Job, byte[], bool> bind, Func<Job, Texture> draw)
        {
            while (reading.Count < 4 && pending.Count > 0)
            {
                var next = pending.Dequeue();
                if (!next.Target) continue;
                next.Read = VehicleThumbStore.BeginRead(next.Path);
                reading.Enqueue(next);
            }
            while (reading.Count > 0 && reading.Peek().Read.IsCompleted)
            {
                var job = reading.Dequeue();
                if (!job.Target) continue;
                var data = job.Read.IsFaulted ? null : job.Read.Result;
                job.Read = null;
                if (data != null && bind(job, data)) ++Hits;
                else Miss(job);
            }
            RenderOne(draw);
        }

        // A cold miss needs the bundle, but only until its portraits are drawn.
        // Use the same asynchronous requests and headroom limits as vehicles.
        void RenderOne(Func<Job, Texture> draw)
        {
            if (missing.Count == 0) return;
            var group = missing.Peek();
            var job = group.Peek();
            var owner = job.Owner;
            if (!job.Target && loading != null) loading.AbandonPreview();
            if (job.Target && owner != null && !owner.Resident && !owner.Unavailable)
            {
                if (loading == null)
                {
                    // Don't let a large pack block every smaller portrait.
                    if (owner.InFlight || !CatalogPreview.Admit(owner))
                    {
                        missing.Enqueue(missing.Dequeue());
                        return;
                    }
                    loading = owner;
                }
                owner.Request();
                if (!owner.Poll()) return;
            }
            loading = null;
            group.Dequeue();
            if (group.Count == 0)
            {
                missing.Dequeue();
                if (owner != null) groups.Remove(owner);
            }
            if (!job.Target || (owner != null && !owner.Resident)) return;
            CatalogPreview.TouchPackage(owner);
            CatalogPreview.Hold(owner);
            var texture = draw(job);
            if (texture)
            {
                ++Renders;
                SkinThumbnails.Save(job.Path, texture);
            }
        }

        internal void Clear(HashSet<Package> keep)
        {
            if (loading != null && (keep == null || !keep.Contains(loading))) loading.AbandonPreview();
            loading = null;
            pending.Clear();
            reading.Clear();
            missing.Clear();
            groups.Clear();
            Active = false;
            Hits = Renders = 0;
        }
    }
}
