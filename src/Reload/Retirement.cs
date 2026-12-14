using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace RavenfieldMemory
{
    internal static partial class ReloadAudit
    {
        // Only the opt-in experiment reads the original bytes. Neither paths nor
        // digests are logged. Reject sidecar changes and sources modified in flight.
        static void Fingerprint(Batch b, Job job, string path)
        {
            var file = new FileInfo(path);
            if (File.Exists(path + ".patch") || !file.Exists || file.Length <= 0)
            {
                b.Skip("source");
                return;
            }
            job.Length = file.Length;
            job.WriteTime = file.LastWriteTimeUtc.Ticks;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                                                65536, FileOptions.SequentialScan))
            using (var hash = SHA256.Create())
                job.Digest = Convert.ToBase64String(hash.ComputeHash(stream));
        }

        static bool CompatibleJobs(Batch b, Batch last)
        {
            if (b.Jobs.Count == 0 || (!changedSelection && last.Jobs.Count != b.Jobs.Count)) return false;
            // Permit only a whole project entering/leaving the selection.
            // A changed file in an active project is not a selection change.
            var entered = new HashSet<Source>();
            var left = new HashSet<Source>();
            if (changedSelection)
                for (int i = 0; i < b.Mods.Count; i++)
                {
                    if (b.Mods[i].Active && !last.Mods[i].Active) entered.Add(b.Mods[i]);
                    if (!b.Mods[i].Active && last.Mods[i].Active) left.Add(last.Mods[i]);
                }
            foreach (var old in last.Jobs)
                if (!b.Jobs.ContainsKey(old.Key) && (!left.Contains(old.Value.Source) ||
                    File.Exists(old.Key + ".patch"))) return false;
            foreach (var pair in b.Jobs)
            {
                var job = pair.Value;
                if (!job.Started || !job.Registered || !job.Done || job.Digest == null) return false;
                Job prior;
                if (last.Jobs.TryGetValue(pair.Key, out prior))
                {
                    if (!ReferenceEquals(job.Source.Mod.Target, prior.Source.Mod.Target) ||
                        job.Digest != prior.Digest || job.Length != prior.Length || job.WriteTime != prior.WriteTime)
                        return false;
                }
                else if (!entered.Contains(job.Source)) return false;
                var file = new FileInfo(pair.Key);
                if (!file.Exists || file.Length != job.Length || file.LastWriteTimeUtc.Ticks != job.WriteTime ||
                    File.Exists(pair.Key + ".patch")) return false;
            }
            return true;
        }

        sealed class Edit
        {
            internal Action Apply, Undo;
            internal int Count;
        }

        static bool Stage<T>(Slot old, Slot now, List<T> list, List<Edit> edits, HashSet<int> seen)
            where T : Component
        {
            int n = old.Added.Count, offset = now.Before.Count - n;
            if (!ReferenceEquals(old.Table.Target, list) || !ReferenceEquals(now.Table.Target, list) ||
                offset < 0 || now.Added.Count != n || list.Count != offset + n + n) return false;
            // Re-enabled projects may have a pre-existing prefix used by
            // serialized references. Validate but never erase that prefix.
            if (offset != 0 && (!changedSelection || offset > old.Before.Count)) return false;
            for (int i = 0; i < offset; i++)
                if (!ReferenceEquals(old.Before[i].Target, list[i]) || !list[i] ||
                    !seen.Add(list[i].GetInstanceID())) return false;
            if (n == 0) return true;
            for (int i = 0; i < n; i++)
            {
                T prior = list[offset+i];
                if (!prior || !ReferenceEquals(old.Added[i].Target, prior) ||
                    !ReferenceEquals(now.Before[offset+i].Target, prior) || !seen.Add(prior.GetInstanceID())) return false;
                T next = list[offset+n+i];
                if (!next || old.Files[i] != now.Files[i] || !ReferenceEquals(now.Added[i].Target, next) ||
                    !seen.Add(next.GetInstanceID())) return false;
            }
            // Preserve the original list and the entire ordered suffix. Allocate
            // rollback data before performing the first mutation in any mod.
            var original = list.GetRange(offset, n);
            edits.Add(new Edit { Count = n, Apply = () => list.RemoveRange(offset, n),
                                 Undo = () => list.InsertRange(offset, original) });
            return true;
        }

        static string SceneBlock()
        {
            bool noGameplay;
            // The menu itself may set isInNoGameplayScene. Check the game's
            // positive menu predicate and independently exclude active levels.
            if (!GameManager.IsInMainMenu() || GameManager.IsIngame(out noGameplay)) return "not-menu";
            if (GameManager.IsPlayingCampaign() || GameManager.IsTestingContentMod()) return "special-mode";
            if (LoadContentDialog.hasError) return "dialog-error";
            return null;
        }

        static string Decide(Batch b, Batch last, string blocked)
        {
            if (b.Status != "ok") return "skipped";
            string reason = SceneBlock() ?? blocked;
            if (reason != null) return reason;
            if (last == null) return "baseline";
            if (!ReferenceEquals(last.Manager.Target, ModManager.instance) ||
                last.Mods.Count != b.Mods.Count || !CompatibleJobs(b, last)) return "different-load";

            var edits = new List<Edit>();
            var seen = new HashSet<int>();
            for (int i = 0; i < b.Mods.Count; i++)
            {
                var src = b.Mods[i];
                var prior = last.Mods[i];
                var m = ModManager.instance.mods[i];
                if (!ReferenceEquals(src.Mod.Target, m) || !ReferenceEquals(prior.Mod.Target, m) ||
                    (!changedSelection && src.Active != prior.Active) || src.Active != m.IsActive()) return "different-mods";
                // Configuration resolution can still enumerate disabled
                // projects. Touch only those active in both complete loads.
                if (src.Active != prior.Active)
                {
                    if (m.content == null || prior.Enabled == src.Enabled || src.Enabled != src.Active ||
                        prior.Enabled != prior.Active || !ReferenceEquals(prior.Content.Target, m.content))
                        return "different-mods";
                    for (int k = 0; k < Kinds; k++)
                    {
                        var before = src.Slots[k].Before;
                        var slot = prior.Slots[k];
                        if (!ReferenceEquals(slot.Table.Target, src.Slots[k].Table.Target)) return "unmatched";
                        if (prior.Active)
                        {
                            if (before.Count < slot.Added.Count) return "unmatched";
                            for (int j = 0; j < slot.Added.Count; j++)
                                if (!ReferenceEquals(slot.Added[j].Target,
                                    before[before.Count-slot.Added.Count+j].Target)) return "unmatched";
                        }
                    }
                    continue;
                }
                if (!src.Active) continue;
                if (!ReferenceEquals(prior.Content.Target, m.content)) return "different-mods";
                var old = prior.Slots;
                var now = src.Slots;
                if (m.contentError || !Stage(old[0], now[0], m.weaponContentMods, edits, seen) ||
                    !Stage(old[1], now[1], m.vehicleContentMods, edits, seen) ||
                    !Stage(old[2], now[2], m.skinContentMods, edits, seen) ||
                    !Stage(old[3], now[3], m.mutatorContentMods, edits, seen) ||
                    !Stage(old[4], now[4], m.campaignContentMods, edits, seen)) return "unmatched";
            }
            if (edits.Count == 0) return "empty";
            if (!ReferenceEquals(current, b) || b.Status != "ok") return "skipped";
            int applied = 0;
            try
            {
                for (; applied < edits.Count; applied++)
                {
                    edits[applied].Apply();
                    b.Removed += edits[applied].Count;
                }
            }
            catch
            {
                while (applied > 0)
                {
                    Edit edit = edits[--applied];
                    edit.Undo();
                    b.Removed -= edit.Count;
                }
                b.Skip("rolled-back");
                return "skipped";
            }
            return "retired";
        }
    }
}
