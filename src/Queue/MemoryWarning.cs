using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace RavenfieldMemory
{
    // Created only on a hard stop. All items stay in the original queue.
    public sealed class MemoryWarning : MonoBehaviour
    {
        Vector2 scroll;
        string report;
        int count;
        CursorLockMode previousLock;
        bool previousVisibility;

        void OnEnable()
        {
            previousLock = Cursor.lockState;
            previousVisibility = Cursor.visible;
        }

        void LateUpdate()
        {
            // The game's loading screen can hide or lock the pointer.
            if (Admission.Waiting == null) return;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        void OnDisable()
        {
            Cursor.lockState = previousLock;
            Cursor.visible = previousVisibility;
        }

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
            scroll = GUILayout.BeginScrollView(scroll);
            GUILayout.Label("Ravenfield Memory  |  Loading paused  |  " + count + " pending");
            GUILayout.Label("Commit headroom " + pressure.CommitMiB + " / " + pressure.RequiredMiB +
                " MiB    Free RAM " + pressure.AvailableMiB + " / " + pressure.RequiredPhysicalMiB + " MiB");
            if (Admission.ColdHit != null)
                GUILayout.Label("Completed mod catalog entries are saved automatically to disk. " +
                    "Quit here, then restart Ravenfield from Steam. Saved mods will register without " +
                    "loading their full assets, leaving more RAM to index the remaining mods.");
            else
                GUILayout.Label("Quit here, then restart Ravenfield from Steam with fewer mods enabled.");
            GUILayout.Label("Free memory to resume automatically. Continuing with low memory may cause a freeze or crash.");
            GUILayout.Label(report);
            GUILayout.EndScrollView();
            bool quit = GUILayout.Button("Quit Safely & Restart (Recommended)", GUILayout.Height(34));
            bool resume = GUILayout.Button("Continue Anyway", GUILayout.Height(34));
            GUILayout.EndArea();
            if (quit && pressure.QuitSafely()) Application.Quit();
            else if (resume) pressure.ContinueAnyway();
        }
    }
}
