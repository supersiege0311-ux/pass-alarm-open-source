using System;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Rendering.Universal; // Light2D: the game uses URP 2D lighting
using CUCoreLib.Helpers;
using CUCoreLib.Networking;
using CUCoreLib.Registries;

namespace PassDevice
{
    /// <summary>
    /// </summary>
    public class PassDeviceScript : MonoBehaviour
    {
        internal enum S { Off = 0, Armed = 1, Pre = 2, Full = 3 }

        // saved with the item (CUCoreLib CustomData)
        private const string KOn = "on";
        private const string KUid = "uid";

        private Item item;
        private BatteryItem bat;

        private bool HasPower
        {
            get
            {
                if (item == null) return false;
                if (bat == null) bat = GetComponent<BatteryItem>();
                if (bat != null && !bat.hasBattery) return false;
                return item.condition > 0.001f;
            }
        }

        internal bool On;
        internal float Charge = 1f;         // mirror of item.condition (the game battery); 0 with no battery
        internal S State = S.Off;
        internal int Stage;                 // Pre: 1..3, Full: 4
        internal string Uid = "";           // matches this device across clients

        // authority bookkeeping
        private float noMotion;
        private bool dirty;
        private float lastSendAt, lastPersistAt;
        private Vector3 lastPos;
        private bool haveLastPos;
        private float lastRemoteAt;

        // presentation
        private S shownState = (S)(-1);
        private bool? shownOn;
        private SpriteRenderer lampL, lampR, lampO, hostSr;
        private Light2D strobe;
        private AudioSource loopSrc;
        private AudioClip loopClip;
        private static Sprite dot;
        private float appliedRange = -1f, appliedVolume = -1f;
        private bool appliedTail;
        private static AnimationCurve tailCurve;


        public static void Toggle(Item item)
        {
            PassDeviceScript s = item != null ? item.GetComponent<PassDeviceScript>() : null;
            if (s == null) { PassDevicePlugin.Log.LogWarning("PASS device: toggled an item with no PassDeviceScript."); return; }
            s.UserToggle();
        }

        private void UserToggle()
        {
            if (!On)
            {
                if (!HasPower) return; // no battery or flat battery: nothing happens (the green number shows 0)
                if (string.IsNullOrEmpty(Uid)) Uid = Guid.NewGuid().ToString("N");
                On = true; State = S.Armed; Stage = 0; noMotion = 0f;
            }
            else
            {
                On = false; State = S.Off; Stage = 0; noMotion = 0f; // switching off during an alarm is the manual reset
            }
            dirty = true;
        }


        private void Awake()
        {
            item = GetComponent<Item>();
            hostSr = GetComponentInChildren<SpriteRenderer>(); // before the lamps exist, so it is the item's own renderer

            // Lamp positions come straight from the texture: pixel (x, y) counted from the TOP-LEFT of the 64x64 image.
            lampL = MakeLamp("PassLampL", new Color(1f, 0.10f, 0.10f), LampLeftPx);
            lampR = MakeLamp("PassLampR", new Color(1f, 0.10f, 0.10f), LampRightPx);
            lampO = MakeLamp("PassLampO", new Color(1f, 0.55f, 0.05f), LampOrangePx);

            // Real light for the orange strobe: a URP 2D point light on the orange pixel.
            var sgo = new GameObject("PassStrobe");
            sgo.transform.SetParent(lampO.transform, false);
            strobe = sgo.AddComponent<Light2D>();
            strobe.lightType = Light2D.LightType.Point;
            strobe.color = new Color(1f, 0.55f, 0.05f);
            strobe.intensity = PassDevicePlugin.StrobeIntensity.Value;
            strobe.pointLightInnerRadius = 0f;
            strobe.pointLightOuterRadius = PassDevicePlugin.StrobeRadius.Value;
            strobe.falloffIntensity = 0.5f;
            strobe.enabled = false;
        }

        private void Start()
        {
            if (item == null) return;
            On = ItemRegistry.GetCustomData(item, KOn, false);
            Uid = ItemRegistry.GetCustomData(item, KUid, "");
            State = On ? S.Armed : S.Off;
        }

        private void OnEnable() { PassDeviceNet.Track(this); }
        private void OnDisable() { PassDeviceNet.Untrack(this); StopLoop(); }
        private void OnDestroy() { PassDeviceNet.Untrack(this); StopLoop(); }

        private void Update()
        {
            if (item == null) return;
            PassDeviceNet.EnsureHandler();

            Body carrier = GetCarrier();
            bool auth = IsAuthority(carrier);

            if (auth)
            {
                Charge = HasPower ? item.condition : 0f;
                if (On) AuthorityTick(carrier);
                bool heartbeat = On && Time.time - lastSendAt >= PassDevicePlugin.HeartbeatSeconds.Value;
                if (dirty || heartbeat)
                {
                    if (string.IsNullOrEmpty(Uid)) Uid = Guid.NewGuid().ToString("N");
                    if (dirty || Time.time - lastPersistAt > 30f) Persist();
                    PassDeviceNet.Send(this);
                    lastSendAt = Time.time;
                    dirty = false;
                }
            }
            else if (On && State != S.Armed && Time.time - lastRemoteAt > 10f)
            {
                State = S.Armed; Stage = 0;
            }

            Present();
        }

        internal void ApplyRemote(bool on, int state, int stage, float charge)
        {
            On = on; State = (S)Mathf.Clamp(state, 0, 3); Stage = stage; Charge = charge;
            lastRemoteAt = Time.time;
        }

        internal bool IsAuthorityNow { get { return IsAuthority(GetCarrier()); } }

        private void Persist()
        {
            ItemRegistry.SetCustomData(item, KOn, On);
            ItemRegistry.SetCustomData(item, KUid, Uid ?? "");
            lastPersistAt = Time.time;
        }


        private void AuthorityTick(Body carrier)
        {
            float dt = Time.deltaTime;


            if (!HasPower) { PowerDown(); return; }
            float lifeGameSeconds = (State == S.Full ? PassDevicePlugin.AlarmGameMinutes.Value
                                                     : PassDevicePlugin.MonitorGameMinutes.Value) * 60f;
            item.condition = Mathf.Max(0f, item.condition - dt * PassDevicePlugin.GameSecondsPerRealSecond.Value / Mathf.Max(1f, lifeGameSeconds));
            Charge = item.condition;
            if (item.condition <= 0.001f) { PowerDown(); return; }

            bool moving;
            if (carrier != null)
            {
                if (!Hooks.IsDown(carrier)) { ResetTimer(); return; }
                moving = Hooks.BodyMotion(carrier) > PassDevicePlugin.MotionThreshold.Value;
                haveLastPos = false;
            }
            else
            {
                Vector3 p = transform.position;
                float speed = (haveLastPos && dt > 0f) ? (p - lastPos).magnitude / dt : 999f; 
                lastPos = p; haveLastPos = true;
                moving = speed > PassDevicePlugin.ItemMotionThreshold.Value;
            }

            if (moving) { ResetTimer(); return; }

            noMotion += dt;
            float silent = PassDevicePlugin.NoMotionSeconds.Value;
            if (noMotion < silent) return;

            float pre = PassDevicePlugin.PreAlarmSeconds.Value;
            float t = noMotion - silent;
            if (t < pre) SetState(S.Pre, 1 + Mathf.Min(2, (int)(t / (pre / 3f)))); // alarm1, alarm2, alarm3
            else SetState(S.Full, 4);                                              // alarmfull
        }

        private void PowerDown()
        {
            Charge = 0f; On = false; State = S.Off; Stage = 0; noMotion = 0f;
            dirty = true;
        }

        private void ResetTimer() { noMotion = 0f; SetState(S.Armed, 0); }

        private void SetState(S s, int stage)
        {
            if (State == s && Stage == stage) return;
            State = s; Stage = stage; dirty = true;
        }


        private Body GetCarrier()
        {
            InventorySlot slot = GetComponentInParent<InventorySlot>();
            if (slot != null && slot.body != null) return slot.body;
            Limb limb = GetComponentInParent<Limb>();
            if (limb != null && limb.body != null) return limb.body;
            return null;
        }

        private bool IsAuthority(Body carrier)
        {
            if (!MultiplayerApi.IsRunning) return true;                        // single player
            if (carrier != null)
            {
                Body local;
                return CUCoreUtils.TryGetBody(out local) && local == carrier;  // my own player's device
            }
            return MultiplayerApi.IsHost;                                      // loose in the world: the host
        }


        private void Present()
        {

            if (shownOn != On)
            {
                shownOn = On;
                CUCoreUtils.SetItemSprite(item, On ? PassDevicePlugin.IconOn : null); // null restores the registered icon
            }


            if (shownState != State)
            {
                S prev = shownState; shownState = State;
                if (prev == S.Off && State == S.Armed) PlayOnce(PassDevicePlugin.BeepClip);
            }

            bool l = false, r = false, o = false;
            float t = Time.time;
            switch (State)
            {
                case S.Armed:
                case S.Pre:
                    { bool a = Mathf.Repeat(t, 0.8f) < 0.4f; l = a; r = !a; break; }      // wig-wag
                case S.Full:
                    { bool f = Mathf.Repeat(t, 0.25f) < 0.125f; l = r = o = f; break; }   // red + orange strobe together
            }
            lampL.enabled = l; lampR.enabled = r; lampO.enabled = o;
            if (strobe != null) strobe.enabled = o;

            AudioClip want = null;
            if (State == S.Pre) want = Stage <= 1 ? PassDevicePlugin.Alarm1 : (Stage == 2 ? PassDevicePlugin.Alarm2 : PassDevicePlugin.Alarm3);
            else if (State == S.Full) want = PassDevicePlugin.AlarmFull;
            UpdateLoop(want);
        }


        private void UpdateLoop(AudioClip want)
        {
            if (loopSrc != null)
            {
                if (loopSrc.outputAudioMixerGroup == null) loopSrc.outputAudioMixerGroup = Hooks.SfxMixer();
                float range = PassDevicePlugin.AudibleRangeUnits.Value, vol = PassDevicePlugin.AlarmVolume.Value;
                bool tail = PassDevicePlugin.LongTailRolloff.Value;
                if (range != appliedRange || tail != appliedTail) { ApplyRange(loopSrc); appliedRange = range; appliedTail = tail; }
                if (vol != appliedVolume) { loopSrc.volume = vol; appliedVolume = vol; }
            }
            if (want == loopClip) return;

            StopLoop();
            loopClip = want;
            if (want == null) return;

            if (loopSrc == null) loopSrc = CreateSource();
            loopSrc.clip = want;
            loopSrc.volume = PassDevicePlugin.AlarmVolume.Value;
            loopSrc.loop = true;
            loopSrc.Play();
        }

        private AudioSource CreateSource()
        {
            var go = new GameObject("PassAlarmAudio");
            go.transform.SetParent(transform, false);
            AudioSource s = go.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.spatialBlend = 1f;                       
            ApplyRange(s);
            s.outputAudioMixerGroup = Hooks.SfxMixer(); 
            return s;
        }

        private void StopLoop()
        {
            if (loopSrc != null) loopSrc.Stop();
            loopClip = null;
        }

        private void PlayOnce(AudioClip clip)
        {
            if (clip == null) return;
            var go = new GameObject("PassBeep");
            go.transform.position = transform.position;
            AudioSource src = go.AddComponent<AudioSource>();
            src.clip = clip;
            src.playOnAwake = false;
            src.loop = false;
            src.pitch = 1f;
            src.volume = PassDevicePlugin.AlarmVolume.Value;
            src.spatialBlend = 1f;
            src.outputAudioMixerGroup = Hooks.SfxMixer();
            ApplyRange(src);
            src.Play();
            Destroy(go, clip.length + 0.25f);
        }

        private static void ApplyRange(AudioSource s)
        {
            s.minDistance = 5f;
            s.maxDistance = PassDevicePlugin.AudibleRangeUnits.Value;
            if (PassDevicePlugin.LongTailRolloff.Value)
            {
                s.rolloffMode = AudioRolloffMode.Custom;
                s.SetCustomCurve(AudioSourceCurveType.CustomRolloff, TailCurve());
            }
            else s.rolloffMode = AudioRolloffMode.Linear;
        }


        private static AnimationCurve TailCurve()
        {
            if (tailCurve != null) return tailCurve;
            float[] x = { 0f, 0.03f, 0.25f, 0.50f, 0.75f, 1f };
            float[] y = { 1f, 0.95f, 0.55f, 0.30f, 0.12f, 0f };
            var keys = new Keyframe[x.Length];
            for (int i = 0; i < x.Length; i++)
            {
                float inT = i > 0 ? (y[i] - y[i - 1]) / (x[i] - x[i - 1]) : 0f;
                float outT = i < x.Length - 1 ? (y[i + 1] - y[i]) / (x[i + 1] - x[i]) : 0f;
                keys[i] = new Keyframe(x[i], y[i], inT, outT);
            }
            tailCurve = new AnimationCurve(keys);
            return tailCurve;
        }

        private static readonly Vector2Int LampLeftPx = new Vector2Int(32, 30);
        private static readonly Vector2Int LampRightPx = new Vector2Int(33, 29);
        private static readonly Vector2Int LampOrangePx = new Vector2Int(33, 32);
        private const int TexSize = 64;

        private SpriteRenderer MakeLamp(string name, Color c, Vector2Int px)
        {
            Sprite icon = PassDevicePlugin.IconOff;
            float ppu = icon != null ? icon.pixelsPerUnit : 8f;
            Vector2 pivot = icon != null ? icon.pivot : new Vector2(TexSize / 2f, TexSize / 2f); 

            if (dot == null)
            {

                var tex = new Texture2D(3, 3, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
                for (int y = 0; y < 3; y++)
                    for (int x = 0; x < 3; x++)
                    {
                        bool centre = x == 1 && y == 1;
                        bool corner = (x != 1) && (y != 1);
                        tex.SetPixel(x, y, new Color(1, 1, 1, centre ? 1f : (corner ? 0f : 0.30f)));
                    }
                tex.Apply();
                dot = Sprite.Create(tex, new Rect(0, 0, 3, 3), new Vector2(0.5f, 0.5f), ppu);
            }


            Vector2 fromBottomLeft = new Vector2(px.x + 0.5f, (TexSize - 1 - px.y) + 0.5f);
            Vector2 offset = (fromBottomLeft - pivot) / ppu;

            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.transform.localPosition = offset;
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = dot;
            sr.color = c;
            if (hostSr != null) { sr.sortingLayerID = hostSr.sortingLayerID; sr.sortingOrder = hostSr.sortingOrder + 1; }
            else sr.sortingOrder = 400; 
            sr.enabled = false;
            return sr;
        }


        private static class Hooks
        {

            public static bool IsDown(Body b)
            {
                return !b.alive || !b.conscious || b.sleeping || !b.standing;
            }


            public static float BodyMotion(Body b)
            {
                float sum = 0f; int n = 0;
                if (b.limbs != null)
                    foreach (Limb limb in b.limbs)
                    {
                        if (limb == null || limb.rb == null) continue;
                        sum += limb.rb.velocity.magnitude; n++;
                    }
                float avg = n > 0 ? sum / n : 0f;
                float root = b.rb != null ? b.rb.velocity.magnitude : 0f;
                return Mathf.Max(avg, root);
            }

            public static AudioMixerGroup SfxMixer()
            {
                WorldGeneration w = WorldGeneration.world;
                return w != null ? w.soundMixerGroup : null;
            }
        }
    }
}
