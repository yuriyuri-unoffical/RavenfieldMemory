using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using UnityEngine;

namespace RavenfieldMemory
{
    // Created only on a hard stop. All items stay in the original queue.
    public sealed class MemoryWarning : MonoBehaviour
    {
        Vector2 scroll;
        string report;
        int count;

        void OnGUI()
        {
            var pressure = Admission.Waiting;
            var blocked = Admission.BlockedQueue;
            if (pressure == null || blocked == null || blocked.Count == 0) return;
            if (report == null || count != blocked.Count)
            {
                count = blocked.Count;
                var rows = new StringBuilder();
                foreach (FileInfo file in blocked)
                    rows.AppendLine(file == null ? "(unknown)" : file.Name.Replace("<", "(").Replace(">", ")"));
                report = rows.ToString();
            }
            GUI.depth = -10000;
            float w = Math.Min(660, Screen.width - 16);
            float h = Math.Min(480, Screen.height - 16);
            if (w < 150 || h < 110) return;
            GUILayout.BeginArea(new Rect((Screen.width-w)/2, (Screen.height-h)/2,w,h), GUI.skin.window);
            GUILayout.Label("Ravenfield Memory  |  Loading paused  |  " + count + " pending");
            GUILayout.Label("Commit headroom " + pressure.CommitMiB + " / " + pressure.RequiredMiB +
                " MiB    Free RAM " + pressure.AvailableMiB + " / " + pressure.RequiredPhysicalMiB + " MiB");
            GUILayout.Label("No mods skipped. Free memory to resume automatically. You can quit the game and retry.");
            scroll = GUILayout.BeginScrollView(scroll);
            GUILayout.Label(report);
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }
    }
}
