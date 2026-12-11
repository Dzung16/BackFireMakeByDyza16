// ExhaustPops.cs v4 by Dyza16 - GTA V (ScriptHookVDotNet v3) - NOT COMPILED / NOT TESTED IN GAME / pops yield to SpeedAlert voice
// Trigger: hold throttle + brake together while driving -> random EX_POP_n.wav (+ EX_POP_SUB.wav) + backfire flames.
// Sound layout is the same as TurboFix:  scripts\ExhaustPops\Sounds\<SetName>\EX_POP_0.wav ... EX_POP_SUB.wav
// Menu: open/close with a keyboard key (OpenKey in the .ini, default F7). Arrows + Enter/Back, or D-pad + A/B.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.IO;
using GTA;
using GTA.Math;
using GTA.Native;
using LemonUI;
using LemonUI.Menus;

public class ExhaustPops : Script
{
    const string IniPath = @"scripts\ExhaustPops.ini";
    const string SoundRoot = @"scripts\ExhaustPops\Sounds";

    // ---- settings (saved by the menu) ----
    bool enabled = true;
    bool playSound = true;
    bool playSub = true;
    float gain = 2.0f;            // sound loudness multiplier (soft-clipped)
    string soundSet = "Default";
    float minSpeed = 0f;
    float inputThreshold = 0.5f;
    int minIntervalMs = 90;
    int maxIntervalMs = 260;
    float flameScale = 2.0f;
    int flameBursts = 3;          // flame particles spawned per exhaust per pop
    int triggerMode = 2;          // 0 = throttle+brake, 1 = lift throttle (anti-lag), 2 = both
    float liftMinSpeed = 8f;      // m/s, lift-off pops only above this speed
    int liftDurationMs = 1200;    // how long pops last after lifting off the throttle
    float liftMinRpm = 0.55f;     // 0..1, lift-off pops only above this RPM
    float rotZ = 0f;
    Keys openKey = Keys.F7;
    Keys toggleKey = Keys.F8;     // quick on/off without opening the menu
    int colorMode = 0;            // 0 = default orange, 1.. = tint, see ColorNames
    bool autoPops = true;         // random pops while driving off-throttle at speed
    bool shiftPops = true;        // pop on upshifts
    int shiftPopsLeft = 0;
    int lastGear = 0;
    float lastRpm = 0f;
    bool vi = true; // menu language: true = Tiếng Việt, false = English
    bool bigFlame = false;        // v3: big flame (flame size x2)
    bool cruisePops = false;      // v3: keep popping the whole time you drive
    readonly List<Vector3> glowOffs = new List<Vector3>(); // v3: coloured light at exhaust (so colour is visible)
    float glowR = 1f, glowG = 0.5f, glowB = 0.1f;
    int glowUntil = 0, glowHandle = 0;
    int ampSkipped = 0;
    int flameFx = 0;              // v3: 0 veh_backfire, 1 veh_nitrous, 2 exp_grd_flare (experimental, for colour tint)
    bool glow = false;            // coloured light at exhaust; OFF by default because it made the screen flicker
    // The first three indices remain compatible with v3 INIs.
    static readonly string[] FxNames = { "veh_backfire", "veh_nitrous", "exp_grd_flare", "ent_sht_flame", "exp_sht_flame", "ent_amb_torch_fire", "proj_flare_trail", "ent_amb_fbi_cinder", "ent_amb_elec_crackle", "ent_amb_exhaust_thin", "veh_exhaust_heli_misfire", "veh_backfire", "veh_backfire", "veh_backfire" };
    static readonly string[] FxLabels = { "Classic backfire", "Nitrous (test)", "Flare (test)", "Fire jet (test)", "Flame burst (test)", "Torch (test)", "Flare trail (test)", "Embers (test)", "Electric sparks (test)", "Exhaust smoke (test)", "Misfire (test)", "Fire + embers", "Fire + jet", "Fire + smoke" };
    static readonly string[] ExhaustBones = { "exhaust", "exhaust_2", "exhaust_3", "exhaust_4", "exhaust_5", "exhaust_6", "exhaust_7", "exhaust_8", "exhaust_9", "exhaust_10", "exhaust_11", "exhaust_12", "exhaust_13", "exhaust_14", "exhaust_15", "exhaust_16" };
    readonly List<Vector3> exhaustOffsets = new List<Vector3>();
    int cachedExhaustHandle, cachedExhaustAt;
    int quality = 1, particleBudget, previewUntil, previewHandle, lastPreview;
    bool varyScale = true, rpmScale = true, fallbackExhaust = true, revLimiter = false;
    float exhaustX, exhaustY = -0.05f, exhaustZ, rotX, rotY;
    float glowIntensity = 0.45f;
    int nextVoiceCheck;
    bool cachedVoiceBusy;
    readonly ObjectPool pool = new ObjectPool();
    readonly NativeMenu root = new NativeMenu("BACKFIRE", "DYZA16 | V4");
    readonly List<Action> refreshUi = new List<Action>();
    int cruiseStyle = 0;          // v3: rhythm of cruise pops, see CruiseGap
    int cruiseBurst = 0;
    int volleyMode = 0;           // v3: 0 off, 1 every 3-4 s, 2 every 6-7 s, 3 every 3-7 s: a short volley of pops
    int volleyLeft = 0;
    int nextVolleyTime = 0;
    int tripIndex = -1;           // v3: pop sound picked for the current drive (soundIndex == -2)
    int soundIndex = -1;          // v3: -1 = random pop, 0.. = always play that pop sound
    readonly List<string> popNames = new List<string>();
    int lastVehHandle = 0;

    readonly Random rng = new Random();
    readonly List<string> setNames = new List<string>();
    readonly List<System.Media.SoundPlayer> pops = new List<System.Media.SoundPlayer>();
    System.Media.SoundPlayer sub = null;
    int nextPopTime = 0;
    int liftUntil = 0;
    float lastGas = 0f;

    // ---- menu ----
    int sel = 0;

    public ExhaustPops()
    {
        LoadConfig();
        ScanSets();
        LoadSet();
        BuildUI();
        Aborted += (sender, args) => { pool.HideAll(); DisposeSounds(); };
        Tick += OnTick;
        KeyDown += OnKeyDown;
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == openKey)
        {
            if (pool.AreAnyVisible) pool.HideAll();
            else { ScanSets(); RefreshUI(); root.Visible = true; }
            return;
        }
        if (e.KeyCode == toggleKey)
        {
            enabled = !enabled;
            if (!enabled) { liftUntil = 0; shiftPopsLeft = 0; volleyLeft = 0; glowUntil = 0; }
            RefreshUI();
            GTA.UI.Screen.ShowSubtitle(vi ? (enabled ? "Nổ pô: BẬT" : "Nổ pô: TẮT") : (enabled ? "Exhaust pops: ON" : "Exhaust pops: OFF"), 1500);
        }
    }

    // ------------------------------------------------------------------ config
    void LoadConfig()
    {
        try
        {
            ScriptSettings s = ScriptSettings.Load(IniPath);
            enabled = s.GetValue("Main", "Enabled", true);
            minSpeed = s.GetValue("Main", "MinSpeed", 0f);
            inputThreshold = s.GetValue("Main", "InputThreshold", 0.5f);
            minIntervalMs = s.GetValue("Main", "MinIntervalMs", 90);
            maxIntervalMs = s.GetValue("Main", "MaxIntervalMs", 260);
            flameScale = s.GetValue("Effect", "FlameScale", 2.0f);
            flameBursts = s.GetValue("Effect", "FlameBursts", 3);
            triggerMode = s.GetValue("Main", "TriggerMode", 2);
            liftMinSpeed = s.GetValue("Main", "LiftMinSpeed", 8f);
            liftDurationMs = s.GetValue("Main", "LiftDurationMs", 1200);
            liftMinRpm = s.GetValue("Main", "LiftMinRpm", 0.55f);
            rotZ = s.GetValue("Effect", "RotZ", 0f);
            playSound = s.GetValue("Sound", "Enabled", true);
            playSub = s.GetValue("Sound", "PlaySub", true);
            gain = s.GetValue("Sound", "Gain", 2.0f);
            soundSet = s.GetValue("Sound", "Set", "Default");
            openKey = s.GetValue("Menu", "OpenKey", Keys.F7);
            toggleKey = s.GetValue("Menu", "ToggleKey", Keys.F8);
            shiftPops = s.GetValue("Main", "ShiftPops", true);
            autoPops = s.GetValue("Main", "AutoPops", true);
            colorMode = s.GetValue("Effect", "ColorMode", 0);
            bigFlame = s.GetValue("Effect", "BigFlame", false);
            soundIndex = s.GetValue("Sound", "PopIndex", -1);
            cruisePops = s.GetValue("Main", "CruisePops", false);
            flameFx = (int)Clamp(s.GetValue("Effect", "FlameFx", 0), 0, FxNames.Length - 1);
            volleyMode = (int)Clamp(s.GetValue("Main", "VolleyMode", 0), 0, 3);
            glow = s.GetValue("Effect", "Glow", false);
            cruiseStyle = (int)Clamp(s.GetValue("Main", "CruiseStyle", 0), 0, 4);
            vi = s.GetValue("Menu", "Language", "vi").ToLowerInvariant() != "en";
            quality = s.GetValue("Effect", "Quality", 1);
            varyScale = s.GetValue("Effect", "VaryScale", true);
            rpmScale = s.GetValue("Effect", "RPMScale", true);
            fallbackExhaust = s.GetValue("Effect", "FallbackExhaust", true);
            exhaustX = s.GetValue("Effect", "OffsetX", 0f);
            exhaustY = s.GetValue("Effect", "OffsetY", -0.05f);
            exhaustZ = s.GetValue("Effect", "OffsetZ", 0f);
            rotX = s.GetValue("Effect", "RotX", 0f);
            rotY = s.GetValue("Effect", "RotY", 0f);
            glowIntensity = s.GetValue("Effect", "GlowIntensity", 0.45f);
            revLimiter = s.GetValue("Main", "RevLimiter", false);
            NormalizeSettings();
        }
        catch { }
    }

    void SaveConfig()
    {
        try
        {
            ScriptSettings s = ScriptSettings.Load(IniPath);
            s.SetValue("Main", "Enabled", enabled);
            s.SetValue("Main", "MinSpeed", minSpeed);
            s.SetValue("Main", "InputThreshold", inputThreshold);
            s.SetValue("Main", "MinIntervalMs", minIntervalMs);
            s.SetValue("Main", "MaxIntervalMs", maxIntervalMs);
            s.SetValue("Effect", "FlameScale", flameScale);
            s.SetValue("Effect", "FlameBursts", flameBursts);
            s.SetValue("Main", "TriggerMode", triggerMode);
            s.SetValue("Main", "LiftMinSpeed", liftMinSpeed);
            s.SetValue("Main", "LiftDurationMs", liftDurationMs);
            s.SetValue("Main", "LiftMinRpm", liftMinRpm);
            s.SetValue("Effect", "RotZ", rotZ);
            s.SetValue("Sound", "Enabled", playSound);
            s.SetValue("Sound", "PlaySub", playSub);
            s.SetValue("Sound", "Gain", gain);
            s.SetValue("Sound", "Set", soundSet);
            s.SetValue("Menu", "OpenKey", openKey);
            s.SetValue("Menu", "ToggleKey", toggleKey);
            s.SetValue("Main", "ShiftPops", shiftPops);
            s.SetValue("Main", "AutoPops", autoPops);
            s.SetValue("Effect", "ColorMode", colorMode);
            s.SetValue("Effect", "BigFlame", bigFlame);
            s.SetValue("Sound", "PopIndex", soundIndex);
            s.SetValue("Main", "CruisePops", cruisePops);
            s.SetValue("Effect", "FlameFx", flameFx);
            s.SetValue("Main", "VolleyMode", volleyMode);
            s.SetValue("Effect", "Glow", glow);
            s.SetValue("Main", "CruiseStyle", cruiseStyle);
            s.SetValue("Menu", "Language", vi ? "vi" : "en");
            s.SetValue("Effect", "Quality", quality);
            s.SetValue("Effect", "VaryScale", varyScale);
            s.SetValue("Effect", "RPMScale", rpmScale);
            s.SetValue("Effect", "FallbackExhaust", fallbackExhaust);
            s.SetValue("Effect", "OffsetX", exhaustX);
            s.SetValue("Effect", "OffsetY", exhaustY);
            s.SetValue("Effect", "OffsetZ", exhaustZ);
            s.SetValue("Effect", "RotX", rotX);
            s.SetValue("Effect", "RotY", rotY);
            s.SetValue("Effect", "GlowIntensity", glowIntensity);
            s.SetValue("Main", "RevLimiter", revLimiter);
            s.Save();
            Say(vi ? "Đã lưu" : "Saved");
        }
        catch { Say(vi ? "Lưu thất bại" : "Save failed"); }
    }

    // ------------------------------------------------------------------ sounds
    void ScanSets()
    {
        setNames.Clear();
        try
        {
            if (Directory.Exists(SoundRoot))
                foreach (string d in Directory.GetDirectories(SoundRoot))
                    setNames.Add(Path.GetFileName(d));
        }
        catch { }
        if (setNames.Count > 0 && !setNames.Contains(soundSet)) soundSet = setNames[0];
    }

    static int NumOf(string n)
    {
        int i = n.LastIndexOf('_'); int v;
        return (i >= 0 && int.TryParse(n.Substring(i + 1), out v)) ? v : int.MaxValue;
    }

    void LoadSet()
    {
        DisposeSounds();
        popNames.Clear();
        tripIndex = -1;
        ampSkipped = 0;
        try
        {
            string dir = Path.Combine(SoundRoot, soundSet);
            if (!Directory.Exists(dir)) return;
            string[] files = Directory.GetFiles(dir, "*.wav");
            Array.Sort(files, (x, y) =>
            {
                string nx = Path.GetFileNameWithoutExtension(x).ToUpperInvariant();
                string ny = Path.GetFileNameWithoutExtension(y).ToUpperInvariant();
                int c = NumOf(nx).CompareTo(NumOf(ny));
                return c != 0 ? c : string.CompareOrdinal(nx, ny);
            });
            foreach (string f in files)
            {
                string n = Path.GetFileNameWithoutExtension(f).ToUpperInvariant();
                if (!n.StartsWith("EX_POP_")) continue;
                try
                {
                    var sp = new System.Media.SoundPlayer(new MemoryStream(Amplify(File.ReadAllBytes(f), gain)));
                    sp.Load();
                    if (n == "EX_POP_SUB") sub = sp; else { pops.Add(sp); popNames.Add(n); }
                }
                catch { }
            }
        }
        catch { }
        if (soundIndex >= pops.Count) soundIndex = -1;
        tripIndex = pops.Count > 0 ? rng.Next(pops.Count) : -1;
    }

    void DisposeSounds()
    {
        foreach (var player in pops) { try { player.Dispose(); } catch { } }
        pops.Clear();
        if (sub != null) { try { sub.Dispose(); } catch { } sub = null; }
    }

    // Scales 16-bit PCM samples by g with tanh saturation (drive). Higher g = louder/harder-clipped, up to full scale.
    // Only 16-bit PCM is supported; other bit depths are left untouched and counted in ampSkipped.
    byte[] Amplify(byte[] wav, float g)
    {
        if (g <= 1.001f && g >= 0.999f) return wav;
        try
        {
            byte[] o = (byte[])wav.Clone();
            int pos = 12;
            int bits = 16, fmtTag = 1;
            while (pos + 8 <= o.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(o, pos, 4);
                int size = BitConverter.ToInt32(o, pos + 4);
                if (id == "fmt " && pos + 24 <= o.Length)
                {
                    fmtTag = BitConverter.ToUInt16(o, pos + 8);
                    bits = BitConverter.ToUInt16(o, pos + 22);
                }
                else if (id == "data")
                {
                    if (bits != 16 || (fmtTag != 1 && fmtTag != 0xFFFE)) { ampSkipped++; return wav; }
                    int start = pos + 8;
                    int end = (size <= 0 || start + size > o.Length) ? o.Length : start + size;
                    for (int i = start; i + 1 < end; i += 2)
                    {
                        double x = BitConverter.ToInt16(o, i) / 32768.0 * g;
                        double y = g <= 1f ? x : Math.Tanh(x);
                        short v = (short)Math.Max(-32768, Math.Min(32767, y * 32767.0));
                        o[i] = (byte)(v & 0xFF);
                        o[i + 1] = (byte)((v >> 8) & 0xFF);
                    }
                    break;
                }
                if (size < 0) break;
                pos += 8 + size + (size & 1);
            }
            return o;
        }
        catch { return wav; }
    }

    void Pop()
    {
        if (!playSound) return;
        if (unchecked(Game.GameTime - nextVoiceCheck) >= 0) { cachedVoiceBusy = VoiceBusy(); nextVoiceCheck = Game.GameTime + 100; }
        if (cachedVoiceBusy || (previewUntil != 0 && VoiceBusy())) return; // SpeedAlert is speaking: skip the pop sound (flames still show)
        try
        {
            if (pops.Count > 0) pops[(soundIndex >= 0 && soundIndex < pops.Count) ? soundIndex : ((soundIndex == -2 && tripIndex >= 0 && tripIndex < pops.Count) ? tripIndex : rng.Next(pops.Count))].Play();
            if (playSub && sub != null) sub.Play(); // may cut the pop if the runtime has only one audio channel
        }
        catch
        {
            if (!audioErrorShown)
            {
                audioErrorShown = true;
                GTA.UI.Screen.ShowSubtitle((vi ? "ExhaustPops: không phát được âm thanh (chỉ có lửa)" : "ExhaustPops: audio playback failed (flames only)"), 5000);
            }
        }
    }

    bool audioErrorShown = false;

    // SpeedAlert writes the time (Environment.TickCount) when its voice will end into this file
    bool VoiceBusy()
    {
        try
        {
            string f = @"scripts\SpeedAlert\voice_busy.txt";
            if (!File.Exists(f)) return false;
            int until;
            if (!int.TryParse(File.ReadAllText(f).Trim(), out until)) return false;
            return unchecked(until - Environment.TickCount) > 0;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ main loop
    void OnTick(object sender, EventArgs e)
    {
        pool.Process();
        ServicePreview();
        if (pool.AreAnyVisible) { Vehicle pv = PreviewVehicle(); if (pv != null) DrawGlow(pv); return; }
        if (!enabled) return;
        Ped p = Game.Player.Character;
        if (p == null || !p.Exists() || !p.IsInVehicle()) { lastVehHandle = 0; glowUntil = 0; return; }
        Vehicle v = p.CurrentVehicle;
        if (v == null || !v.Exists() || v.Driver != p || !v.IsEngineRunning) return;

        // reset per-vehicle state when switching vehicles (stale gas/gear/rpm made triggers differ between cars)
        if (v.Handle != lastVehHandle)
        {
            lastVehHandle = v.Handle;
            lastGas = 0f; lastGear = 0; lastRpm = 0f; liftUntil = 0; shiftPopsLeft = 0; nextPopTime = 0; cruiseBurst = 0; glowUntil = 0;
            volleyLeft = 0; nextVolleyTime = Game.GameTime + NextVolleyDelay();
            tripIndex = pops.Count > 0 ? rng.Next(pops.Count) : -1; // new random pop sound each time you get in a vehicle
        }
        DrawGlow(v);

        // 71 = INPUT_VEH_ACCELERATE, 72 = INPUT_VEH_BRAKE
        float gas = Function.Call<float>(Hash.GET_CONTROL_NORMAL, 0, 71);
        float brake = Function.Call<float>(Hash.GET_CONTROL_NORMAL, 0, 72);
        int now = Game.GameTime;

        // lift-off detection (anti-lag style): throttle was down, now released, at speed and high RPM
        if (lastGas >= 0.6f && gas < 0.3f && v.Speed >= liftMinSpeed && Math.Max(lastRpm, v.CurrentRPM) >= liftMinRpm)
            liftUntil = now + liftDurationMs;
        lastGas = gas;

        // upshift pops: gear went up while on throttle at high RPM
        int gear = v.CurrentGear;
        if (shiftPops && gear > lastGear && lastGear > 0 && gas >= 0.6f && lastRpm >= liftMinRpm && v.Speed >= liftMinSpeed)
            shiftPopsLeft = rng.Next(2, 4);
        lastGear = gear;
        lastRpm = v.CurrentRPM;

        bool strong = revLimiter && gas >= 0.75f && v.CurrentRPM >= 0.93f;
        if (shiftPopsLeft > 0) strong = true;
        if ((triggerMode == 0 || triggerMode == 2) && gas >= inputThreshold && brake >= inputThreshold && v.Speed >= minSpeed)
            strong = true;
        if ((triggerMode == 1 || triggerMode == 2) && now < liftUntil && gas < 0.3f && v.Speed >= liftMinSpeed)
            strong = true;
        // auto pops: occasional pops whenever you coast off-throttle at speed and high RPM
        bool auto = autoPops && gas < 0.3f && v.Speed >= liftMinSpeed && v.CurrentRPM >= liftMinRpm;
        // cruise pops: pop continuously while the vehicle is moving (no gas/brake/RPM/gear conditions)
        bool cruise = cruisePops && v.Speed >= Math.Max(minSpeed, 1f);
        // volley pops: every few seconds while moving, a short run of 3-6 pops
        bool volley = false;
        if (volleyMode > 0 && v.Speed >= Math.Max(minSpeed, 1f))
        {
            if (volleyLeft > 0) volley = true;
            else if (now >= nextVolleyTime)
            {
                volleyLeft = rng.Next(3, 7);
                nextVolleyTime = now + NextVolleyDelay();
                volley = true;
            }
        }
        if (!strong && !auto && !cruise && !volley) return;

        if (now < nextPopTime) return;
        int gap = rng.Next(minIntervalMs, maxIntervalMs + 1);
        if (cruise) gap = CruiseGap(gas);
        else if (volley) gap = rng.Next(minIntervalMs, maxIntervalMs + 1);
        nextPopTime = (strong || cruise || volley) ? now + gap
                             : now + rng.Next(minIntervalMs * 3, maxIntervalMs * 5 + 1);

        if (shiftPopsLeft > 0) shiftPopsLeft--;
        if (volleyLeft > 0) volleyLeft--;
        Flames(v);
        Pop();
    }

    // delay (ms) until the next volley, by preset
    int NextVolleyDelay()
    {
        switch (volleyMode)
        {
            case 1: return rng.Next(3000, 4001);
            case 2: return rng.Next(6000, 7001);
            default: return rng.Next(3000, 7001);
        }
    }

    // Rhythm for cruise pops (timings are deliberately far apart so each style sounds different):
    // 0 rapid machine-gun, 1 steady slow beat, 2 bursts of 3 then pause, 3 crackle (random with long pauses), 4 follows throttle
    int CruiseGap(float gas)
    {
        int fast = minIntervalMs;
        int slow = Math.Max(maxIntervalMs * 3, 250);
        switch (cruiseStyle)
        {
            case 1: return slow;
            case 2:
                cruiseBurst = (cruiseBurst + 1) % 3;
                return cruiseBurst == 0 ? rng.Next(450, 750) : fast;
            case 3:
                return rng.Next(100) < 30 ? rng.Next(300, 700) : rng.Next(fast, maxIntervalMs * 2 + 1);
            case 4:
                return (int)(slow - (slow - fast) * Clamp(gas, 0f, 1f));
            default: return rng.Next(fast, fast + 31);
        }
    }

    bool LoadCore()
    {
        if (Function.Call<bool>(Hash.HAS_NAMED_PTFX_ASSET_LOADED, "core")) return true;
        Function.Call(Hash.REQUEST_NAMED_PTFX_ASSET, "core");
        return false;
    }

    void CacheExhaust(Vehicle v)
    {
        if (cachedExhaustHandle == v.Handle && unchecked(Game.GameTime - cachedExhaustAt) < 2000) return;
        cachedExhaustHandle = v.Handle;
        cachedExhaustAt = Game.GameTime;
        exhaustOffsets.Clear();
        foreach (string name in ExhaustBones)
        {
            int idx = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, v.Handle, name);
            if (idx < 0) continue;
            Vector3 off = v.GetPositionOffset(Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, v.Handle, idx));
            bool duplicate = false;
            foreach (Vector3 old in exhaustOffsets)
                if ((off.X-old.X)*(off.X-old.X) + (off.Y-old.Y)*(off.Y-old.Y) + (off.Z-old.Z)*(off.Z-old.Z) < 0.001225f) { duplicate = true; break; }
            if (!duplicate) exhaustOffsets.Add(off);
        }
        if (exhaustOffsets.Count == 0 && fallbackExhaust)
        {
            try
            {
                using (var mn = new OutputArgument())
                using (var mx = new OutputArgument())
                {
                    Function.Call(Hash.GET_MODEL_DIMENSIONS, (int)v.Model.Hash, mn, mx);
                    Vector3 min = mn.GetResult<Vector3>();
                    exhaustOffsets.Add(new Vector3(0f, min.Y, min.Z + 0.35f));
                }
            }
            catch { }
        }
    }

    void Flames(Vehicle v)
    {
        if (!LoadCore()) return;
        CacheExhaust(v);
        glowOffs.Clear();
        particleBudget = quality == 0 ? 8 : quality == 1 ? 16 : 32;
        int count = exhaustOffsets.Count;
        if (count == 0) return;
        int layers = flameFx >= 11 ? 2 : 1;
        int perOutlet = Math.Max(1, Math.Min(flameBursts, particleBudget / Math.Max(1, count * layers)));
        // Round-robin: all outlets receive one particle before any extra layers.
        for (int round = 0; round < perOutlet && particleBudget > 0; round++)
            foreach (Vector3 o in exhaustOffsets)
            {
                if (particleBudget <= 0) break;
                Vector3 off = o + new Vector3(exhaustX, exhaustY, exhaustZ);
                Burst(v, off, round, perOutlet);
            }
    }

    static readonly float[][] Palette =
    {
        new[] { 0.10f, 0.40f, 1.00f }, // blue
        new[] { 0.70f, 0.10f, 1.00f }, // purple
        new[] { 0.10f, 1.00f, 0.25f }, // green
        new[] { 1.00f, 0.05f, 0.05f }, // red
        new[] { 1.00f, 0.25f, 0.70f }, // pink
        new[] { 0.00f, 1.00f, 1.00f }, // cyan
        new[] { 1.00f, 1.00f, 1.00f }, // white
    };
    // 0 default, 1-7 fixed colours, 8 rainbow, 9 random each pop
    const int ColorModes = 10;

    bool Emit(Vehicle v, Vector3 off, string fx, float sc, float r, float g, float b, bool tint)
    {
        if (particleBudget <= 0) return false;
        particleBudget--;
        Function.Call(Hash.USE_PARTICLE_FX_ASSET, "core");
        // Always reset non-looped tint to avoid carrying a previous setting.
        Function.Call(Hash.SET_PARTICLE_FX_NON_LOOPED_COLOUR, tint ? r : 1f, tint ? g : 1f, tint ? b : 1f);
        return Function.Call<bool>(Hash.START_PARTICLE_FX_NON_LOOPED_ON_ENTITY,
            fx, v.Handle, off.X, off.Y, off.Z, rotX, rotY, rotZ, sc, false, false, false);
    }

    void Burst(Vehicle v, Vector3 off, int round, int rounds)
    {
        float sc = flameScale * (bigFlame ? 1.5f : 1f);
        if (rpmScale) sc *= 0.65f + 0.65f * Clamp(v.CurrentRPM, 0f, 1f);
        if (varyScale) sc *= 0.8f + (float)rng.NextDouble() * 0.4f;
        sc = Clamp(sc, 0.1f, quality == 0 ? 3f : quality == 1 ? 6f : 15f);
        float r = 1f, g = 0.5f, b = 0.1f;
        if (colorMode > 0)
        {
            if (colorMode <= 7) { var c = Palette[colorMode - 1]; r = c[0]; g = c[1]; b = c[2]; }
            else if (colorMode == 8) Rainbow(Game.GameTime / 400.0, out r, out g, out b);
            else { var c = Palette[rng.Next(Palette.Length)]; r = c[0]; g = c[1]; b = c[2]; }
        }
        if (round == 0)
        {
            glowOffs.Add(off); glowHandle = v.Handle; glowUntil = Game.GameTime + 140;
            glowR = r; glowG = g; glowB = b;
        }
        string primary = FxNames[flameFx];
        if (!Emit(v, off, primary, sc, r, g, b, colorMode > 0) && primary != "veh_backfire")
            Emit(v, off, "veh_backfire", sc, r, g, b, false);
        // Extra layer only after the first pass, or when there is room for every outlet.
        if (flameFx >= 11 && particleBudget >= Math.Max(1, exhaustOffsets.Count) && (round > 0 || rounds == 1))
        {
            string secondary = flameFx == 11 ? "ent_amb_fbi_cinder" : flameFx == 12 ? "ent_sht_flame" : "ent_amb_exhaust_thin";
            Emit(v, off, secondary, sc * 0.65f, r, g, b, colorMode > 0);
        }
    }

    // Coloured light at the exhaust for a short time after each pop, so the chosen colour is visible
    // even if the veh_backfire particle ignores the tint.
    void DrawGlow(Vehicle v)
    {
        if (!glow || Game.GameTime >= glowUntil || glowHandle != v.Handle) return;
        foreach (Vector3 o in glowOffs)
        {
            Vector3 w = v.GetOffsetPosition(o);
            Function.Call(Hash.DRAW_LIGHT_WITH_RANGE, w.X, w.Y, w.Z,
                (int)(glowR * 255f), (int)(glowG * 255f), (int)(glowB * 255f), 1.6f, glowIntensity * Math.Max(0f, (glowUntil - Game.GameTime) / 140f));
        }
    }

    static void Rainbow(double t, out float r, out float g, out float b)
    {
        r = (float)(0.5 + 0.5 * Math.Sin(t));
        g = (float)(0.5 + 0.5 * Math.Sin(t + 2.094));
        b = (float)(0.5 + 0.5 * Math.Sin(t + 4.188));
    }

    // ------------------------------------------------------------------ menu
    void Say(string message) { GTA.UI.Screen.ShowSubtitle(message, 2000); }
    void Change(int d)
    {
        switch (sel)
        {
            case 0: enabled = !enabled; break;
            case 1: playSound = !playSound; break;
            case 2: playSub = !playSub; break;
            case 3:
                if (setNames.Count > 0)
                {
                    int i = setNames.IndexOf(soundSet);
                    i = (i + d + setNames.Count) % setNames.Count;
                    soundSet = setNames[i];
                    LoadSet();
                    Pop(); // preview
                }
                break;
            case 4: inputThreshold = Clamp(inputThreshold + 0.1f * d, 0.1f, 1f); break;
            case 5: minSpeed = Clamp(minSpeed + 2f * d, 0f, 60f); break;
            case 6:
                minIntervalMs = (int)Clamp(minIntervalMs + 20 * d, 30, 1000);
                if (maxIntervalMs < minIntervalMs) maxIntervalMs = minIntervalMs;
                break;
            case 7:
                maxIntervalMs = (int)Clamp(maxIntervalMs + 20 * d, 30, 1500);
                if (minIntervalMs > maxIntervalMs) minIntervalMs = maxIntervalMs;
                break;
            case 8: flameScale = Clamp(flameScale + 0.25f * d, 0.25f, 15f); break;
            case 9: triggerMode = (triggerMode + d + 3) % 3; break;
            case 10: flameBursts = (int)Clamp(flameBursts + d, 1, 10); break;
            case 11:
                gain = Clamp(gain + (gain < 6f ? 0.25f : 1f) * d, 0.25f, 20f);
                LoadSet();
                if (ampSkipped > 0) Say(vi ? ampSkipped + " file không phải WAV 16-bit, không tăng được" : ampSkipped + " file not 16-bit WAV, cannot amplify");
                Pop(); // preview
                break;
            case 12: shiftPops = !shiftPops; break;
            case 13: colorMode = (colorMode + d + ColorModes) % ColorModes; break;
            case 14: autoPops = !autoPops; break;
            case 15: vi = !vi; break;
            case 16: bigFlame = !bigFlame; break;
            case 17: cruisePops = !cruisePops; break;
            case 18:
                if (pops.Count > 0)
                {
                    int total = pops.Count + 2; // -2 (random per drive), -1 (random per pop), 0 .. Count-1
                    soundIndex = ((soundIndex + 2 + d) % total + total) % total - 2;
                    Pop(); // preview
                }
                break;
            case 19: cruiseStyle = (cruiseStyle + d + 5) % 5; break;
            case 20: flameFx = (flameFx + d + FxNames.Length) % FxNames.Length; break;
            case 21: volleyMode = (volleyMode + d + 4) % 4; break;
            case 22:
                SaveConfig();
                break;
        }
    }

    static float Clamp(float v, float lo, float hi) { return float.IsNaN(v) ? lo : (v < lo ? lo : (v > hi ? hi : v)); }

    string Label(int i)
    {
        string on = vi ? "BẬT" : "ON", off = vi ? "TẮT" : "OFF";
        switch (i)
        {
            case 0: return (vi ? "Nổ pô: " : "Exhaust pops: ") + (enabled ? on : off);
            case 1: return (vi ? "Âm thanh: " : "Sound: ") + (playSound ? on : off);
            case 2: return (vi ? "Âm thanh phụ (SUB): " : "Sub sound: ") + (playSub ? on : off);
            case 3: return (vi ? "Bộ âm thanh: " : "Sound set: ") + soundSet + " (" + pops.Count + (vi ? " tiếng nổ" : " pops") + (sub != null ? " + SUB" : "") + ")";
            case 4: return (vi ? "Ngưỡng ga/phanh: " : "Throttle/brake threshold: ") + inputThreshold.ToString("0.0");
            case 5: return (vi ? "Tốc độ tối thiểu (m/s): " : "Min speed (m/s): ") + minSpeed.ToString("0");
            case 6: return (vi ? "Khoảng cách nổ tối thiểu (ms): " : "Min interval (ms): ") + minIntervalMs;
            case 7: return (vi ? "Khoảng cách nổ tối đa (ms): " : "Max interval (ms): ") + maxIntervalMs;
            case 8: return (vi ? "Kích thước lửa: " : "Flame size: ") + flameScale.ToString("0.00");
            case 9:
                string[] mv = { "Ga + phanh", "Nhả ga (anti-lag)", "Cả hai" };
                string[] me = { "Throttle + brake", "Lift throttle (anti-lag)", "Both" };
                return (vi ? "Kiểu kích hoạt: " : "Trigger: ") + (vi ? mv[triggerMode] : me[triggerMode]);
            case 10: return (vi ? "Số tia lửa mỗi lần nổ: " : "Flame bursts per pop: ") + flameBursts;
            case 11: return (vi ? "Âm lượng tiếng nổ: x" : "Pop volume: x") + gain.ToString("0.00");
            case 12: return (vi ? "Nổ khi sang số: " : "Upshift pops: ") + (shiftPops ? on : off);
            case 13:
                string[] cv = { "Mặc định (cam)", "Xanh dương", "Tím", "Xanh lá", "Đỏ", "Hồng", "Xanh ngọc", "Trắng", "Cầu vồng", "Ngẫu nhiên" };
                string[] ce = { "Default (orange)", "Blue", "Purple", "Green", "Red", "Pink", "Cyan", "White", "Rainbow", "Random" };
                return (vi ? "Màu lửa: " : "Flame colour: ") + (vi ? cv[colorMode] : ce[colorMode]) + (colorMode > 0 && flameFx == 0 ? (vi ? " (veh_backfire không ăn màu)" : " (veh_backfire ignores colour)") : "");
            case 14: return (vi ? "Tự nổ khi đang chạy: " : "Auto pops while driving: ") + (autoPops ? on : off);
            case 15: return (vi ? "Ngôn ngữ: Tiếng Việt" : "Language: English");
            case 16: return (vi ? "Lửa lớn: " : "Big flame: ") + (bigFlame ? on : off);
            case 17: return (vi ? "Nổ liên tục khi chạy: " : "Cruise pops (always): ") + (cruisePops ? on : off);
            case 21:
                string[] vv = { "TẮT", "3-4 giây/đợt", "6-7 giây/đợt", "3-7 giây/đợt" };
                string[] ve = { "OFF", "every 3-4 s", "every 6-7 s", "every 3-7 s" };
                return (vi ? "Nổ từng đợt: " : "Volley pops: ") + (vi ? vv[volleyMode] : ve[volleyMode]);
            case 20: return (vi ? "Hiệu ứng: " : "Effect: ") + FxLabels[flameFx];
            case 19:
                string[] sv = { "Liên tục", "Nhịp đều", "Chùm 3 tiếng rồi nghỉ", "Lách tách (ngẫu nhiên)", "Theo ga" };
                string[] se = { "Continuous", "Steady beat", "Bursts of 3", "Crackle (random)", "Follow throttle" };
                return (vi ? "Kiểu nổ liên tục: " : "Cruise rhythm: ") + (vi ? sv[cruiseStyle] : se[cruiseStyle]);
            case 18: return (vi ? "Chọn tiếng nổ: " : "Pop sound: ") + (soundIndex >= 0 && soundIndex < popNames.Count ? popNames[soundIndex] + " (" + (soundIndex + 1) + "/" + pops.Count + ")" : (soundIndex == -2 ? (vi ? "Ngẫu nhiên mỗi lần lên xe" : "Random each drive") : (vi ? "Ngẫu nhiên" : "Random")));
            default: return vi ? "[ Lưu cài đặt ]" : "[ Save to ini ]";
        }
    }

    void NormalizeSettings()
    {
        minIntervalMs = (int)Clamp(minIntervalMs, 30, 1000);
        maxIntervalMs = (int)Clamp(maxIntervalMs, minIntervalMs, 1500);
        inputThreshold = Clamp(inputThreshold, 0.1f, 1f);
        minSpeed = Clamp(minSpeed, 0f, 60f);
        liftMinSpeed = Clamp(liftMinSpeed, 0f, 60f);
        liftMinRpm = Clamp(liftMinRpm, 0.1f, 1f);
        liftDurationMs = (int)Clamp(liftDurationMs, 100, 5000);
        flameScale = Clamp(flameScale, 0.25f, 15f);
        flameBursts = (int)Clamp(flameBursts, 1, 10);
        gain = Clamp(gain, 0.25f, 20f);
        triggerMode = (int)Clamp(triggerMode, 0, 2);
        colorMode = (int)Clamp(colorMode, 0, ColorModes - 1);
        quality = (int)Clamp(quality, 0, 2);
        soundIndex = Math.Max(-2, soundIndex);
        exhaustX = Clamp(exhaustX, -2f, 2f);
        exhaustY = Clamp(exhaustY, -2f, 2f);
        exhaustZ = Clamp(exhaustZ, -2f, 2f);
        rotX = Clamp(rotX, -180f, 180f);
        rotY = Clamp(rotY, -180f, 180f);
        rotZ = Clamp(rotZ, -180f, 180f);
        glowIntensity = Clamp(glowIntensity, 0f, 1.5f);
    }

    NativeMenu Sub(NativeMenu parent, string title)
    {
        var m = new NativeMenu(title, "DYZA16 | BACKFIRE V4");
        parent.Add(m);
        pool.Add(m);
        return m;
    }

    void ActionItem(NativeMenu m, string name, Action action)
    {
        var item = new NativeItem(name);
        item.Activated += (sender, args) => { action(); RefreshUI(); };
        m.Add(item);
    }

    void ToggleItem(NativeMenu m, Func<string> label, Action action)
    {
        var item = new NativeItem(label());
        item.Activated += (sender, args) => { action(); RefreshUI(); };
        m.Add(item);
        refreshUi.Add(() => item.Title = label());
    }

    void Adjust(NativeMenu parent, string name, Func<string> value, Action<int> change)
    {
        var m = Sub(parent, name);
        var current = new NativeItem(value());
        m.Add(current);
        refreshUi.Add(() => current.Title = value());
        ActionItem(m, vi ? "Tăng / Tiếp theo" : "Increase / Next", () => change(1));
        ActionItem(m, vi ? "Giảm / Trước" : "Decrease / Previous", () => change(-1));
        ActionItem(m, vi ? "Thử lửa" : "Preview", QueuePreview);
    }

    void OldToggle(NativeMenu m, int id)
    {
        ToggleItem(m, () => Label(id), () => { sel = id; Change(1); });
    }
    void OldAdjust(NativeMenu m, string name, int id)
    {
        Adjust(m, name, () => Label(id), d => { sel = id; Change(d); });
    }

    void RefreshUI() { foreach (Action a in refreshUi) a(); }
    string B(string label, bool val) { return label + ": " + (val ? "ON" : "OFF"); }

    void BuildUI()
    {
        pool.Add(root);
        OldToggle(root, 0);
        var presets = Sub(root, "Preset");
        ActionItem(presets, "OEM / Daily", () => Preset(0));
        ActionItem(presets, "Sport / Crackle", () => Preset(1));
        ActionItem(presets, "Race / Anti-lag", () => Preset(2));
        ActionItem(presets, "Flame Show", () => Preset(3));
        ActionItem(presets, "Rainbow Show", () => Preset(4));
        var effects = Sub(root, "Hiệu ứng / Effects");
        var library = Sub(effects, "Thư viện PTFX");
        for (int i = 0; i < FxNames.Length; i++)
        {
            int id = i;
            ToggleItem(library, () => (flameFx == id ? "[X] " : "[ ] ") + FxLabels[id], () => { flameFx = id; QueuePreview(); });
        }
        OldAdjust(effects, "Màu lửa / Color", 13);
        OldAdjust(effects, "Kích thước / Scale", 8);
        OldAdjust(effects, "Số tia / Bursts", 10);
        OldToggle(effects, 16);
        ToggleItem(effects, () => B("Dynamic scale", varyScale), () => varyScale = !varyScale);
        ToggleItem(effects, () => B("RPM scale", rpmScale), () => rpmScale = !rpmScale);
        ToggleItem(effects, () => B("Glow", glow), () => glow = !glow);
        Adjust(effects, "Glow intensity", () => glowIntensity.ToString("0.00"), d => glowIntensity = Clamp(glowIntensity + d * 0.05f, 0f, 1.5f));
        var trigger = Sub(root, "Kiểu nổ / Triggers");
        OldAdjust(trigger, "Trigger mode", 9);
        OldToggle(trigger, 12); OldToggle(trigger, 14); OldToggle(trigger, 17);
        ToggleItem(trigger, () => B("Rev limiter", revLimiter), () => revLimiter = !revLimiter);
        OldAdjust(trigger, "Cruise rhythm", 19); OldAdjust(trigger, "Volley", 21);
        OldAdjust(trigger, "Throttle threshold", 4); OldAdjust(trigger, "Min speed", 5);
        OldAdjust(trigger, "Min interval", 6); OldAdjust(trigger, "Max interval", 7);
        Adjust(trigger, "Lift RPM", () => liftMinRpm.ToString("0.00"), d => liftMinRpm = Clamp(liftMinRpm + d * 0.05f, 0.1f, 1f));
        Adjust(trigger, "Lift duration (ms)", () => liftDurationMs.ToString(), d => liftDurationMs = (int)Clamp(liftDurationMs + d * 100, 100, 5000));
        Adjust(trigger, "Lift speed (m/s)", () => liftMinSpeed.ToString("0"), d => liftMinSpeed = Clamp(liftMinSpeed + d, 0f, 60f));
        var audio = Sub(root, "Âm thanh / Audio");
        OldToggle(audio, 1); OldToggle(audio, 2);
        OldAdjust(audio, "Sound set", 3); OldAdjust(audio, "Pop sample", 18); OldAdjust(audio, "Volume", 11);
        ActionItem(audio, "Reload sound sets", () => { ScanSets(); LoadSet(); });
        var tuning = Sub(root, "Căn chỉnh pô / Exhaust");
        ToggleItem(tuning, () => B("Fallback exhaust", fallbackExhaust), () => { fallbackExhaust = !fallbackExhaust; cachedExhaustHandle = 0; });
        Adjust(tuning, "Offset X", () => exhaustX.ToString("0.00"), d => exhaustX = Clamp(exhaustX + d * 0.05f, -2f, 2f));
        Adjust(tuning, "Offset Y", () => exhaustY.ToString("0.00"), d => exhaustY = Clamp(exhaustY + d * 0.05f, -2f, 2f));
        Adjust(tuning, "Offset Z", () => exhaustZ.ToString("0.00"), d => exhaustZ = Clamp(exhaustZ + d * 0.05f, -2f, 2f));
        Adjust(tuning, "Rotation X", () => rotX.ToString("0"), d => rotX = Clamp(rotX + d * 5, -180f, 180f));
        Adjust(tuning, "Rotation Y", () => rotY.ToString("0"), d => rotY = Clamp(rotY + d * 5, -180f, 180f));
        Adjust(tuning, "Rotation Z", () => rotZ.ToString("0"), d => rotZ = Clamp(rotZ + d * 5, -180f, 180f));
        ActionItem(tuning, "Reset alignment", () => { exhaustX = exhaustZ = rotX = rotY = rotZ = 0f; exhaustY = -0.05f; cachedExhaustHandle = 0; });
        var perf = Sub(root, "Hiệu năng / Performance");
        ToggleItem(perf, () => "Quality: " + new[] { "Low (8)", "Balanced (16)", "Ultra (32)" }[quality], () => quality = (quality + 1) % 3);
        OldToggle(perf, 15);
        ActionItem(root, "Thử lửa / Preview", QueuePreview);
        ActionItem(root, "Lưu / Save INI", SaveConfig);
        ActionItem(root, "Reload INI", () => { LoadConfig(); NormalizeSettings(); ScanSets(); LoadSet(); cachedExhaustHandle = 0; });
        RefreshUI();
    }

    void Preset(int p)
    {
        flameFx = p == 3 ? 12 : p == 4 ? 2 : 0;
        flameScale = new[] { 0.75f, 1.5f, 2.5f, 4f, 3f }[p];
        flameBursts = new[] { 1, 2, 3, 4, 3 }[p];
        minIntervalMs = new[] { 240, 140, 90, 90, 120 }[p];
        maxIntervalMs = new[] { 450, 300, 180, 180, 220 }[p];
        colorMode = p == 4 ? 8 : 0;
        triggerMode = 2; autoPops = p >= 1; shiftPops = true;
        revLimiter = p >= 2; bigFlame = p == 3;
        cruisePops = p >= 3; cruiseStyle = p == 3 ? 2 : 3;
        glow = false; volleyMode = 0; enabled = true;
        QueuePreview();
    }

    Vehicle PreviewVehicle()
    {
        Ped p = Game.Player.Character;
        if (p == null || !p.Exists() || !p.IsInVehicle()) return null;
        Vehicle v = p.CurrentVehicle;
        return v != null && v.Exists() && v.Driver == p && v.IsEngineRunning ? v : null;
    }

    void QueuePreview()
    {
        Vehicle v = PreviewVehicle();
        if (v == null) { Say("Sit in driver seat with engine on."); return; }
        if (unchecked(Game.GameTime - lastPreview) < 250 && lastPreview != 0) return;
        lastPreview = Game.GameTime;
        previewHandle = v.Handle;
        previewUntil = Game.GameTime + 1500;
        LoadCore();
    }

    void ServicePreview()
    {
        if (previewUntil == 0) return;
        Vehicle v = PreviewVehicle();
        if (v == null || v.Handle != previewHandle || Game.GameTime >= previewUntil) { previewUntil = 0; return; }
        DrawGlow(v);
        if (!LoadCore()) return;
        previewUntil = 0;
        Flames(v); Pop();
    }
}
