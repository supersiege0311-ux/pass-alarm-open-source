using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace PassDevice
{
    internal static class PassDeviceTraders
    {
        private const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        [HarmonyPatch(typeof(TraderScript), "GenerateInventory")]
        [HarmonyPostfix]
        private static void AfterGenerateInventory(TraderScript __instance)
        {
            try
            {
                int character = (int)Field(__instance, "character");
                float lo, hi;
                string who;
                switch (character)
                {
                    case 0: who = "Experiment"; lo = PassDevicePlugin.ExperimentChanceMin.Value; hi = PassDevicePlugin.ExperimentChanceMax.Value; break;
                    case 1: who = "Milky";      lo = PassDevicePlugin.MilkyChanceMin.Value;      hi = PassDevicePlugin.MilkyChanceMax.Value; break;
                    case 2: who = "Dune";       lo = PassDevicePlugin.DuneChanceMin.Value;       hi = PassDevicePlugin.DuneChanceMax.Value; break;
                    default: return;
                }

                IList items = Field(__instance, "items") as IList;
                if (items == null) return;
                foreach (object o in items)
                    if ((string)Field(o, "id") == PassDevicePlugin.ItemId) return; // already stocked by something else

                float chance = Random.Range(Mathf.Min(lo, hi), Mathf.Max(lo, hi)); // this trader's own chance, in %
                bool offered = Random.Range(0f, 100f) < chance;
                PassDevicePlugin.Log.LogInfo("[PASS] trader character " + character + " (" + who + "): chance " +
                                             chance.ToString("F0") + "% -> " + (offered ? "offering the device" : "not offering it"));
                if (!offered) return;

                var ti = new TraderItem();
                ti.id = PassDevicePlugin.ItemId;
                ti.value = PassDevicePlugin.ItemValue.Value;
                ti.preference = TraderScript.TraderItemPreference.Indifferent;
                ti.bought = false;
                items.Add(ti);
            }
            catch (System.Exception e)
            {
                PassDevicePlugin.Log.LogWarning("PASS device: could not add the device to a trader: " + e);
            }
        }

        private static object Field(object target, string name)
        {
            FieldInfo f = target.GetType().GetField(name, All);
            if (f == null) throw new System.MissingFieldException(target.GetType().Name, name);
            return f.GetValue(target);
        }
    }
}
