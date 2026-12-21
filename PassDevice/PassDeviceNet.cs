using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using CUCoreLib.Networking;

namespace PassDevice
{
    /// <summary>
    /// </summary>
    internal static class PassDeviceNet
    {
        private const string Channel = "passdevice.state";
        private static bool registered;
        private static float nextTry;
        private static bool warnedSend;
        private static readonly List<PassDeviceScript> All = new List<PassDeviceScript>();

        internal static IEnumerable<PassDeviceScript> Devices { get { return All; } }
        internal static void Track(PassDeviceScript s) { if (!All.Contains(s)) All.Add(s); }
        internal static void Untrack(PassDeviceScript s) { All.Remove(s); }
        internal static void EnsureHandler()
        {
            if (registered || Time.unscaledTime < nextTry) return;
            nextTry = Time.unscaledTime + 2f;
            try
            {
                if (!MultiplayerApi.IsAvailable) return;
                MultiplayerApi.RegisterHandler(Channel, OnMessage);
                registered = true;
                PassDevicePlugin.Log.LogInfo("PASS device: multiplayer handler registered.");
            }
            catch (Exception e)
            {
                PassDevicePlugin.Log.LogWarning("PASS device: could not register the multiplayer handler yet: " + e.Message);
            }
        }

        internal static void Send(PassDeviceScript s)
        {
            try
            {
                if (!MultiplayerApi.IsRunning) return;
                Vector3 p = s.transform.position;
                var payload = new JObject
                {
                    ["uid"] = s.Uid,
                    ["x"] = p.x,
                    ["y"] = p.y,
                    ["on"] = s.On,
                    ["state"] = (int)s.State,
                    ["stage"] = s.Stage,
                    ["charge"] = s.Charge,
                };
                MultiplayerApi.BroadcastEverywhere(Channel, payload, true);
            }
            catch (Exception e)
            {
                if (!warnedSend) { warnedSend = true; PassDevicePlugin.Log.LogWarning("PASS device: send failed: " + e.Message); }
            }
        }

        private static void OnMessage(JToken t)
        {
            try
            {
                string uid = (string)t["uid"];
                if (string.IsNullOrEmpty(uid)) return;
                var pos = new Vector2((float)t["x"], (float)t["y"]);

                PassDeviceScript target = null;
                foreach (PassDeviceScript s in All)
                    if (s != null && s.Uid == uid) { target = s; break; }

                if (target == null)
                {
                    float best = PassDevicePlugin.AdoptRadius.Value;
                    foreach (PassDeviceScript s in All)
                    {
                        if (s == null || !string.IsNullOrEmpty(s.Uid)) continue;
                        float d = Vector2.Distance(s.transform.position, pos);
                        if (d < best) { best = d; target = s; }
                    }
                    if (target != null) target.Uid = uid;
                }

                // Never overwrite the device we are the authority for (that includes our own broadcast coming back).
                if (target == null || target.IsAuthorityNow) return;

                target.ApplyRemote((bool)t["on"], (int)t["state"], (int)t["stage"], (float)t["charge"]);
            }
            catch (Exception e)
            {
                PassDevicePlugin.Log.LogWarning("PASS device: bad state message: " + e.Message);
            }
        }
    }
}
