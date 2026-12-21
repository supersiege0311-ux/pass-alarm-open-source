using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Audio;
using CUCoreLib.Data;
using CUCoreLib.Helpers;
using CUCoreLib.Registries;

namespace PassDevice
{
    [BepInPlugin(PluginGuid, "PASS Device", "0.6.0")]
    [BepInDependency(CuCoreLibGuid, BepInDependency.DependencyFlags.HardDependency)]
    public class PassDevicePlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "yourname.casualties.passdevice";
        public const string CuCoreLibGuid = "net.cucorelib";
        public const string ItemId = "passdevice";

        internal static ManualLogSource Log;

        internal static ConfigEntry<float> NoMotionSeconds;     
        internal static ConfigEntry<float> PreAlarmSeconds;     
        internal static ConfigEntry<float> MotionThreshold;     
        internal static ConfigEntry<float> ItemMotionThreshold; 
        internal static ConfigEntry<float> MonitorGameMinutes;  
        internal static ConfigEntry<float> AlarmGameMinutes;    
        internal static ConfigEntry<float> GameSecondsPerRealSecond; 
        internal static ConfigEntry<float> AudibleRangeUnits;   
        internal static ConfigEntry<float> AlarmVolume;
        internal static ConfigEntry<bool> LongTailRolloff;
        internal static ConfigEntry<float> StrobeRadius;
        internal static ConfigEntry<float> StrobeIntensity;
        internal static ConfigEntry<int> SpawnWeight;
        internal static ConfigEntry<int> ItemValue;             
        internal static ConfigEntry<float> InventoryIconScale;
        internal static ConfigEntry<int> RequiredIntelligence;
        internal static ConfigEntry<float> ExperimentChanceMin, ExperimentChanceMax;
        internal static ConfigEntry<float> MilkyChanceMin, MilkyChanceMax;
        internal static ConfigEntry<float> DuneChanceMin, DuneChanceMax;
        internal static ConfigEntry<bool> WearableInTorsoFrontSlot;
        internal static ConfigEntry<string> ExtraTags;
        internal static ConfigEntry<float> HeartbeatSeconds;
        internal static ConfigEntry<float> AdoptRadius;

        internal static Sprite IconOff, IconOn;
        internal static AudioClip BeepClip, Alarm1, Alarm2, Alarm3, AlarmFull;

        private void Awake()
        {
            Log = Logger;

            NoMotionSeconds = Config.Bind("Timing", "NoMotionSeconds", 25f, "Seconds of no motion (while down) before pre-alarm.");
            PreAlarmSeconds = Config.Bind("Timing", "PreAlarmSeconds", 15f, "Pre-alarm length before full alarm. Split evenly into 3 stages.");
            MotionThreshold = Config.Bind("Motion", "MotionThreshold", 0.35f, "Body speed (units/s) that counts as movement. Raise it if physics jitter keeps resetting the timer.");
            ItemMotionThreshold = Config.Bind("Motion", "ItemMotionThreshold", 0.05f, "Speed (units/s) that counts as movement for a device lying on the ground.");
            MonitorGameMinutes = Config.Bind("Battery", "MonitorGameMinutes", 120f, "Battery life while on, in game minutes.");
            AlarmGameMinutes = Config.Bind("Battery", "AlarmGameMinutes", 10f, "Battery life in full alarm, in game minutes.");
            GameSecondsPerRealSecond = Config.Bind("Battery", "GameSecondsPerRealSecond", 1f, "1 matches the game's own item decay clock.");
            AudibleRangeUnits = Config.Bind("Sound", "AudibleRangeUnits", 150f, "Max audible distance in Unity units. Use the console command passdevice_dist to find out how many units a given distance in game really is.");
            LongTailRolloff = Config.Bind("Sound", "LongTailRolloff", true, "True: the alarm stays clearly audible far out and only fades to nothing at the max distance. False: plain linear fade.");
            AlarmVolume = Config.Bind("Sound", "AlarmVolume", 0.85f, "Master volume of the alarm, 0 to 1.");
            StrobeRadius = Config.Bind("Light", "StrobeRadius", 6f, "Radius of the orange strobe light, in Unity units.");
            StrobeIntensity = Config.Bind("Light", "StrobeIntensity", 1.5f, "Brightness of the orange strobe light.");
            SpawnWeight = Config.Bind("Spawning", "SpawnWeight", 2, "Loot weight (4th argument of ItemRegistry.Register).");
            ItemValue = Config.Bind("Item", "ItemValue", 20, "Trade value. Used for the trader's asking price and for what a trader accepts when you hand it over (15-25 is the intended range).");
            InventoryIconScale = Config.Bind("Item", "InventoryIconScale", 1.8f, "Size of the icon in the inventory. 1 = default size.");
            RequiredIntelligence = Config.Bind("Item", "RequiredIntelligence", 9, "Intelligence needed to recognize what the device is and does.");
            ExperimentChanceMin = Config.Bind("Traders", "ExperimentChanceMinPercent", 35f, "Experiment: lowest chance (%) that this trader offers the device.");
            ExperimentChanceMax = Config.Bind("Traders", "ExperimentChanceMaxPercent", 60f, "Experiment: highest chance (%).");
            MilkyChanceMin = Config.Bind("Traders", "MilkyChanceMinPercent", 65f, "Milky: lowest chance (%).");
            MilkyChanceMax = Config.Bind("Traders", "MilkyChanceMaxPercent", 80f, "Milky: highest chance (%).");
            DuneChanceMin = Config.Bind("Traders", "DuneChanceMinPercent", 10f, "Dune: lowest chance (%).");
            DuneChanceMax = Config.Bind("Traders", "DuneChanceMaxPercent", 30f, "Dune: highest chance (%).");
            WearableInTorsoFrontSlot = Config.Bind("Item", "WearableInTorsoFrontSlot", false,
                "If true the device can be WORN in the torsofront slot. That is the slot the trauma rig, fanny pack and belly armor use, so wearing the device would block them. Default off: carry it, or put it in a belt or rig.");
            ExtraTags = Config.Bind("Item", "ExtraTags", "", "Extra item tags, comma separated, e.g. whatever the 'passdevice_probe' console command shows the trauma rig accepts.");
            HeartbeatSeconds = Config.Bind("Multiplayer", "HeartbeatSeconds", 2f, "How often the owner re-sends the device state while it is on.");
            AdoptRadius = Config.Bind("Multiplayer", "AdoptRadius", 8f, "Max distance when matching a received state to a device with no id yet.");

            IconOff = AssetLoader.LoadEmbeddedSprite("Images.passdevice-off.png");
            IconOn = AssetLoader.LoadEmbeddedSprite("Images.passdevice-on.png");
            BeepClip = LoadAudio("beep");
            Alarm1 = LoadAudio("alarm1");
            Alarm2 = LoadAudio("alarm2");
            Alarm3 = LoadAudio("alarm3");
            AlarmFull = LoadAudio("alarmfull");


            string tags = "belttool,traumarig";
            if (!string.IsNullOrWhiteSpace(ExtraTags.Value)) tags += "," + ExtraTags.Value.Trim();

            var info = new CustomItemInfo
            {
                fullName = "PASS device",
                description = "A \"Personal Alert Safety System,\" designed to sound a loud alarm if you are incapacitated and stop moving, turn it on and carry it or attach it somewhere.",
                category = "tool",
                weight = 0.3f,
                value = ItemValue.Value,
                InventoryIconScale = InventoryIconScale.Value,
                rec = new Recognition(RequiredIntelligence.Value), 
                tags = tags,


                usable = true,
                useAction = (body, item) => PassDeviceScript.Toggle(item),


                DropPool = DropPool.MedicalCrate | DropPool.ContainerCrate
                         | DropPool.DropCapsule | DropPool.CapsuleContainer,


                Battery = new BatteryProperties
                {
                    Preset = BatteryItem.BatteryPreset.Small,
                    SpawnWithBattery = true,
                    StartCharge = 1000000f, 
                },
            };
            info.destroyAtZeroCondition = false; 


            if (WearableInTorsoFrontSlot.Value)
            {
                info.wearable = true;
                info.desiredWearLimb = "DownTorso";
                info.wearSlotId = "torsofront";
                info.WornSprite = AssetLoader.LoadEmbeddedSprite("Images.passdevice-worn.png");
                info.WearableSortingOrder = 210;
            }

            ItemRegistry.Register(ItemId, info.AddSpawnComponent<PassDeviceScript>(), IconOff, SpawnWeight.Value);

            new Harmony(PluginGuid).PatchAll(typeof(PassDeviceTraders));

            ConsoleCommandRegistry.Register("passdevice_probe",
                "Logs the tags every container in the scene accepts. Spawn a trauma rig or belt first.",
                args => PassProbe.Run());

            ConsoleCommandRegistry.Register("passdevice_range",
                "Sets how far the PASS alarm can be heard, in Unity units, and saves it. Example: passdevice_range 150",
                args => PassTools.SetRange(args));
            ConsoleCommandRegistry.Register("passdevice_volume",
                "Sets the PASS alarm volume from 0 to 1 and saves it. Example: passdevice_volume 0.85",
                args => PassTools.SetVolume(args));
            ConsoleCommandRegistry.Register("passdevice_dist",
                "Shows how many Unity units you are from the nearest PASS device. Use it to measure how far you can hear it.",
                args => PassTools.Dist());

            Log.LogInfo("PASS Device registered.");
        }


        private AudioClip LoadAudio(string name)
        {
            string dir = Path.GetDirectoryName(Info.Location);
            foreach (string ext in new[] { ".wav", ".ogg", ".mp3" })
            {
                foreach (string folder in new[] { "Assets", "Audio" })
                {
                    string rel = folder + "/" + name + ext;
                    if (!File.Exists(Path.Combine(dir, rel))) continue;
                    try
                    {
                        AudioClip c = AssetLoader.LoadAudioFromPluginFolder(this, rel);
                        if (c != null) return c;
                    }
                    catch (Exception e) { Log.LogWarning("PASS Device: could not load " + rel + ": " + e.Message); }
                }
                try
                {
                    AudioClip c = AssetLoader.LoadEmbeddedAudio("Audio." + name + ext);
                    if (c != null) return c;
                }
                catch { /* not embedded with this extension */ }
            }
            Log.LogWarning("PASS Device: sound '" + name + "' not found (looked in Assets/, Audio/ and the DLL).");
            return null;
        }
    }

    internal static class PassTools
    {
        private static float ParseArg(string[] args, string usage)
        {
            float v;
            if (args == null || args.Length < 2 ||
                !float.TryParse(args[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v))
                throw new Exception("Usage: " + usage);
            return v;
        }

        public static void SetRange(string[] args)
        {
            float v = ParseArg(args, "passdevice_range <units>   (example: passdevice_range 150)");
            PassDevicePlugin.AudibleRangeUnits.Value = Mathf.Clamp(v, 10f, 2000f);
            CUCoreUtils.ShowAlert("PASS alarm range set to " + PassDevicePlugin.AudibleRangeUnits.Value + " units.", null);
        }

        public static void SetVolume(string[] args)
        {
            float v = ParseArg(args, "passdevice_volume <0-1>   (example: passdevice_volume 0.85)");
            PassDevicePlugin.AlarmVolume.Value = Mathf.Clamp01(v);
            CUCoreUtils.ShowAlert("PASS alarm volume set to " + PassDevicePlugin.AlarmVolume.Value + ".", null);
        }

        public static void Dist()
        {
            Body me;
            if (!CUCoreUtils.TryGetBody(out me) || me == null) throw new Exception("No player body found.");
            Vector2 from = me.rb != null ? me.rb.position : (Vector2)me.transform.position;
            float best = float.MaxValue; int n = 0;
            foreach (PassDeviceScript d in PassDeviceNet.Devices)
            {
                if (d == null) continue;
                n++;
                float dist = Vector2.Distance(from, d.transform.position);
                if (dist < best) best = dist;
            }
            if (n == 0) throw new Exception("No PASS devices found.");
            CUCoreUtils.ShowAlert("Nearest PASS device: " + best.ToString("F1") + " units away.", null);
        }
    }


    internal static class PassProbe
    {
        public static void Run()
        {
            int n = 0;
            foreach (Container c in UnityEngine.Object.FindObjectsOfType<Container>())
            {
                Item it = c.GetComponent<Item>();
                string id = it != null ? it.id : c.name;
                string tags = (c.tagRestriction == null || c.tagRestriction.Length == 0) ? "(no restriction)" : string.Join(", ", c.tagRestriction);
                PassDevicePlugin.Log.LogInfo("[probe] " + id + " accepts: " + tags);
                n++;
            }
            CUCoreUtils.ShowAlert("PASS probe: " + n + " containers logged to the BepInEx log.", null);
        }
    }
}
