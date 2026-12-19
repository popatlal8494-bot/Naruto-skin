using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace NarutoSkin
{
    // v0.3: Overlay mode. Hornet ke renderers chhupte hain, unki jagah Naruto ke frames chalte hain.
    // Game ki classes ko sirf reflection se chhua jata hai. NOT TESTED in-game.
    [BepInPlugin("community.narutoskin", "Naruto Skin", "0.3.3")]
    public sealed class NarutoSkinPlugin : BaseUnityPlugin
    {
        ConfigEntry<bool> dumpMode, overlayOn, swapTextures, swapAudio, attackFx, showStatus;
        ConfigEntry<string> playerName, attackClipKeywords, keepNames;
        ConfigEntry<float> heroHeight, footOffsetY, animFps, attackTime, fxScale, fxFps;

        string root, overlayDir, texDir, audioDir, fxDir, overlayOverride;
        GameObject player, overlayGo;
        SpriteRenderer overlaySr;
        float nextFind, nextHide, nextAudioScan, attackUntil, attackStart;
        bool dumped, framesLoaded, sortCopied, faceRight = true;
        Vector3 lastPos, smoothV;
        string lastClip = "";
        Dictionary<string, List<Sprite>> frames = new Dictionary<string, List<Sprite>>();
        readonly Dictionary<string, Texture2D> texCache = new Dictionary<string, Texture2D>();
        readonly Dictionary<string, AudioClip> audioCache = new Dictionary<string, AudioClip>();
        readonly HashSet<int> swappedMats = new HashSet<int>();
        List<Sprite> fxFrames;

        void Awake()
        {
            try
            {
                Logger.LogMessage("NarutoSkin 0.3.3 Awake reached");
                File.WriteAllText(Path.Combine(Application.persistentDataPath, "NarutoSkin_loaded.txt"),
                    "NarutoSkin 0.3.3 loaded at " + DateTime.Now.ToString("s"));
            }
            catch (Exception e) { Logger.LogError(e); }
            showStatus = Config.Bind("Debug", "ShowStatusText", true, "Screen par peela status text dikhao (mod load hua ya nahi).");
            dumpMode = Config.Bind("Debug", "DumpMode", true, "Player/clip/audio names ko NarutoSkin_dump.txt me likhta hai.");
            playerName = Config.Bind("Player", "ObjectName", "Hero_Hornet", "Player GameObject ka naam.");
            overlayOn = Config.Bind("Overlay", "Enabled", true, "Hornet ki jagah Naruto frames dikhao.");
            heroHeight = Config.Bind("Overlay", "HeightUnits", 2.0f, "Naruto ki unchai (world units). Chhota/bada karna ho to badlo.");
            footOffsetY = Config.Bind("Overlay", "FootOffsetY", -0.85f, "Player center se pair tak ka offset. Naruto hawa me/zameen me dhansa dikhe to badlo.");
            animFps = Config.Bind("Overlay", "AnimFps", 10f, "Walk/run animation speed.");
            keepNames = Config.Bind("Overlay", "KeepVisibleNames", "slash,effect,dust,particle,shadow,glow,light,flash,sound", "Jin objects ke naam me ye shabd ho, unhe chhupana nahi.");
            attackClipKeywords = Config.Bind("Attack", "ClipKeywords", "slash,attack", "Animation clip naam me ye ho to attack pose chalao.");
            attackTime = Config.Bind("Attack", "PoseSeconds", 0.3f, "Attack pose kitni der dikhe.");
            attackFx = Config.Bind("Attack", "ExtraFxEnabled", false, "AttackFx frames bhi chalao (Overlay ON ho to zarurat nahi).");
            fxScale = Config.Bind("Attack", "FxScale", 1f, "Extra effect size.");
            fxFps = Config.Bind("Attack", "FxFps", 18f, "Extra effect fps.");
            swapTextures = Config.Bind("Skin", "SwapAtlasTextures", true, "Assets/Textures/<texture>.png se atlas badlo (optional).");
            swapAudio = Config.Bind("Audio", "Enabled", true, "Assets/Audio/<clip naam>.wav se awaaz badlo.");

            root = FindAssetsRoot();
            overlayDir = overlayOverride != null ? overlayOverride : Path.Combine(root, "Overlay");
            texDir = Path.Combine(root, "Textures");
            audioDir = Path.Combine(root, "Audio");
            fxDir = Path.Combine(root, "AttackFx");
            Logger.LogInfo("NarutoSkin v0.3.3 loaded. Assets root=" + root + " exists=" + Directory.Exists(root));
        }

        string FindAssetsRoot()
        {
            string dllDir = null;
            try { dllDir = Path.GetDirectoryName(Info.Location); } catch { }
            var cands = new List<string>();
            if (!string.IsNullOrEmpty(dllDir)) cands.Add(Path.Combine(dllDir, "Assets"));
            cands.Add(Path.Combine(Application.persistentDataPath, "NarutoSkin/Assets"));
            cands.Add(Path.Combine(Application.persistentDataPath, "Assets"));
            foreach (var c in cands) if (Directory.Exists(Path.Combine(c, "Overlay"))) return c;

            // Fallback: Assets kahin bhi ho (import ne alag jagah rakha ho), dhoondh lo.
            var roots = new List<string>();
            if (!string.IsNullOrEmpty(dllDir)) roots.Add(dllDir);
            roots.Add(Application.persistentDataPath);
            foreach (var r in roots)
            {
                try
                {
                    foreach (var d in Directory.GetDirectories(r, "Overlay", SearchOption.AllDirectories))
                        if (File.Exists(Path.Combine(d, "idle_01.png"))) return Path.GetDirectoryName(d);
                }
                catch (Exception) { }
            }
            foreach (var r in roots)
            {
                try
                {
                    var f = Directory.GetFiles(r, "idle_01.png", SearchOption.AllDirectories);
                    if (f.Length > 0) { overlayOverride = Path.GetDirectoryName(f[0]); return Path.GetDirectoryName(overlayOverride); }
                }
                catch (Exception) { }
            }
            return cands[cands.Count > 0 ? 0 : 0 < cands.Count ? 0 : 0];
        }

        void Start()
        {
            try { LoadOverlayFrames(); } catch (Exception e) { Logger.LogError(e); }
        }

        void OnGUI()
        {
            if (!showStatus.Value) return;
            var st = new GUIStyle(GUI.skin.label);
            st.fontSize = Mathf.Max(16, Screen.height / 45);
            st.normal.textColor = Color.yellow;
            string t = "NarutoSkin 0.3.3 | assets=" + (Directory.Exists(root) ? "OK" : "NOT FOUND")
                + " | frames=" + frames.Count + " | " + (root != null && root.Length > 40 ? root.Substring(root.Length - 40) : root) + " | player=" + (player != null ? player.name : "none");
            GUI.Label(new Rect(Screen.width * 0.30f, 4f, Screen.width * 0.7f, st.fontSize * 2f), t, st);
        }

        void LateUpdate()
        {
            if (player == null)
            {
                if (overlayGo != null) overlayGo.SetActive(false);
                if (Time.unscaledTime >= nextFind)
                {
                    nextFind = Time.unscaledTime + 2f;
                    player = GameObject.Find(playerName.Value);
                    if (player == null)
                    {
                        foreach (var mb in FindObjectsOfType<MonoBehaviour>())
                            if (mb != null && mb.GetType().Name == "HeroController") { player = mb.gameObject; break; }
                    }
                    if (player != null) { Logger.LogInfo("Player found: " + player.name); swappedMats.Clear(); lastPos = player.transform.position; sortCopied = false; }
                }
            }
            if (player != null)
            {
                if (dumpMode.Value && !dumped) { dumped = true; try { Dump(); } catch (Exception e) { Logger.LogError(e); } }
                if (swapTextures.Value) { try { SwapTextures(); } catch (Exception e) { Logger.LogError(e); } }
                try { WatchAttack(); } catch (Exception e) { Logger.LogError(e); }
                if (overlayOn.Value) { try { UpdateOverlay(); } catch (Exception e) { Logger.LogError(e); } }
            }
            if (swapAudio.Value && Time.unscaledTime >= nextAudioScan)
            {
                nextAudioScan = Time.unscaledTime + 0.2f;
                try { SwapAudio(); } catch (Exception e) { Logger.LogError(e); }
            }
        }

        // ---------- OVERLAY ----------
        void LoadOverlayFrames()
        {
            framesLoaded = true;
            frames = new Dictionary<string, List<Sprite>>();
            if (!Directory.Exists(overlayDir)) { Logger.LogWarning("Overlay folder nahi mila: " + overlayDir); return; }
            var files = Directory.GetFiles(overlayDir, "*.png");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            float ppu = 100f;
            foreach (var f in files)
            {
                if (!Path.GetFileName(f).StartsWith("idle_")) continue;
                var t0 = LoadTexture(f);
                if (t0 != null) { ppu = t0.height / Mathf.Max(0.1f, heroHeight.Value); break; }
            }
            foreach (var f in files)
            {
                var t = LoadTexture(f);
                if (t == null) continue;
                string n = Path.GetFileNameWithoutExtension(f);
                int i = n.LastIndexOf('_');
                string st = i > 0 ? n.Substring(0, i) : n;
                List<Sprite> l;
                if (!frames.TryGetValue(st, out l)) { l = new List<Sprite>(); frames[st] = l; }
                l.Add(Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0f), ppu));
            }
            Logger.LogInfo("Overlay states loaded: " + frames.Count);
        }

        void UpdateOverlay()
        {
            if (!framesLoaded) LoadOverlayFrames();
            if (!frames.ContainsKey("idle")) return;   // frames nahi to Hornet ko haath mat lagao
            if (overlayGo == null)
            {
                overlayGo = new GameObject("NarutoOverlay");
                DontDestroyOnLoad(overlayGo);
                overlaySr = overlayGo.AddComponent<SpriteRenderer>();
                overlaySr.sortingOrder = 100;
            }
            overlayGo.SetActive(true);

            if (Time.unscaledTime >= nextHide)
            {
                nextHide = Time.unscaledTime + 0.1f;
                HideHornet();
            }

            Vector3 pos = player.transform.position;
            float dt = Mathf.Max(0.0001f, Time.unscaledDeltaTime);
            Vector3 v = (pos - lastPos) / dt;
            lastPos = pos;
            if (v.magnitude > 80f) v = Vector3.zero;
            smoothV = Vector3.Lerp(smoothV, v, 0.3f);
            float vx = smoothV.x, vy = smoothV.y;
            if (Mathf.Abs(vx) > 0.5f) faceRight = vx > 0f;

            string state;
            if (Time.unscaledTime < attackUntil && frames.ContainsKey("attack")) state = "attack";
            else if (vy > 1.5f && frames.ContainsKey("rise")) state = "rise";
            else if (vy < -2.5f && frames.ContainsKey("fall")) state = "fall";
            else if (Mathf.Abs(vx) > 5f && frames.ContainsKey("run")) state = "run";
            else if (Mathf.Abs(vx) > 0.5f && frames.ContainsKey("walk")) state = "walk";
            else state = "idle";

            var list = frames[state];
            int idx = 0;
            if (list.Count > 1)
            {
                float t = state == "attack" ? Time.unscaledTime - attackStart : Time.unscaledTime;
                idx = ((int)(t * animFps.Value)) % list.Count;
            }
            overlaySr.sprite = list[idx];
            overlaySr.flipX = !faceRight;   // frames right ki taraf dekhte hain
            overlayGo.transform.position = pos + new Vector3(0f, footOffsetY.Value, -0.01f);
        }

        void HideHornet()
        {
            string[] keep = keepNames.Value.ToLowerInvariant().Split(',');
            foreach (var r in player.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                if (r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                string n = r.gameObject.name.ToLowerInvariant();
                bool kept = false;
                foreach (var k in keep) { var kk = k.Trim(); if (kk.Length > 0 && n.Contains(kk)) { kept = true; break; } }
                if (kept) continue;
                if (!sortCopied && r.enabled)
                {
                    overlaySr.sortingLayerID = r.sortingLayerID;
                    overlaySr.sortingOrder = r.sortingOrder + 1;
                    sortCopied = true;
                }
                r.enabled = false;
            }
        }

        // ---------- SKIN (optional atlas swap) ----------
        void SwapTextures()
        {
            foreach (var r in player.GetComponentsInChildren<Renderer>(true))
            {
                foreach (var m in r.sharedMaterials)
                {
                    if (m == null || m.mainTexture == null) continue;
                    int id = m.GetInstanceID();
                    if (swappedMats.Contains(id)) continue;
                    swappedMats.Add(id);
                    var t = LoadTexture(Path.Combine(texDir, m.mainTexture.name + ".png"));
                    if (t != null) m.mainTexture = t;
                }
            }
        }

        Texture2D LoadTexture(string path)
        {
            Texture2D t;
            if (texCache.TryGetValue(path, out t)) return t;
            t = null;
            if (File.Exists(path))
            {
                t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (ImageConversion.LoadImage(t, File.ReadAllBytes(path)))
                {
                    t.filterMode = FilterMode.Point;   // pixelated
                    t.wrapMode = TextureWrapMode.Clamp;
                    t.name = Path.GetFileNameWithoutExtension(path);
                }
                else t = null;
            }
            texCache[path] = t;
            return t;
        }

        // ---------- ATTACK ----------
        void WatchAttack()
        {
            string clip = CurrentClipName();
            if (clip == null || clip == lastClip) return;
            lastClip = clip;
            foreach (var kw in attackClipKeywords.Value.Split(','))
            {
                var k = kw.Trim();
                if (k.Length > 0 && clip.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    attackStart = Time.unscaledTime;
                    attackUntil = attackStart + attackTime.Value;
                    if (attackFx.Value) StartCoroutine(PlayFx());
                    var c = LoadWav(Path.Combine(audioDir, "naruto_attack.wav"));
                    if (c != null) AudioSource.PlayClipAtPoint(c, player.transform.position);
                    return;
                }
            }
        }

        string CurrentClipName()
        {
            foreach (var c in player.GetComponentsInChildren<Component>(true))
            {
                if (c == null) continue;
                var ty = c.GetType();
                if (ty.Name == "tk2dSpriteAnimator")
                {
                    var p = ty.GetProperty("CurrentClip");
                    var clip = p != null ? p.GetValue(c, null) : null;
                    if (clip != null) { var f = clip.GetType().GetField("name"); if (f != null) return f.GetValue(clip) as string; }
                }
            }
            var an = player.GetComponentInChildren<Animator>();
            if (an != null && an.runtimeAnimatorController != null)
            {
                var ci = an.GetCurrentAnimatorClipInfo(0);
                if (ci.Length > 0) return ci[0].clip.name;
            }
            return null;
        }

        System.Collections.IEnumerator PlayFx()
        {
            if (fxFrames == null)
            {
                fxFrames = new List<Sprite>();
                if (Directory.Exists(fxDir))
                {
                    var files = Directory.GetFiles(fxDir, "*.png");
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    foreach (var f in files)
                    {
                        var t = LoadTexture(f);
                        if (t != null) fxFrames.Add(Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f), 64f));
                    }
                }
            }
            if (fxFrames.Count == 0) yield break;
            var go = new GameObject("NarutoAttackFx");
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sortingOrder = 101;
            float facing = faceRight ? 1f : -1f;
            go.transform.position = player.transform.position + new Vector3(1.2f * facing, 0.2f, -0.1f);
            go.transform.localScale = new Vector3(fxScale.Value * facing, fxScale.Value, 1f);
            for (int i = 0; i < fxFrames.Count; i++)
            {
                sr.sprite = fxFrames[i];
                yield return new WaitForSeconds(1f / Mathf.Max(1f, fxFps.Value));
            }
            Destroy(go);
        }

        // ---------- AUDIO ----------
        void SwapAudio()
        {
            foreach (var s in FindObjectsOfType<AudioSource>())
            {
                if (s == null || s.clip == null) continue;
                var rep = LoadWav(Path.Combine(audioDir, s.clip.name + ".wav"));
                if (rep == null || s.clip == rep) continue;
                bool was = s.isPlaying; float t = s.time;
                s.clip = rep;
                if (was) { s.Play(); s.time = Mathf.Min(t, Mathf.Max(0f, rep.length - 0.01f)); }
            }
        }

        AudioClip LoadWav(string path)
        {
            AudioClip c;
            if (audioCache.TryGetValue(path, out c)) return c;
            c = null;
            if (File.Exists(path))
            {
                try { c = ParseWav(File.ReadAllBytes(path), Path.GetFileNameWithoutExtension(path)); }
                catch (Exception e) { Logger.LogError("WAV fail " + path + ": " + e.Message); }
            }
            audioCache[path] = c;
            return c;
        }

        static AudioClip ParseWav(byte[] b, string name)
        {
            int ch = BitConverter.ToInt16(b, 22), hz = BitConverter.ToInt32(b, 24), bits = BitConverter.ToInt16(b, 34);
            if (bits != 16) throw new Exception("sirf 16-bit PCM WAV");
            int pos = 12, dataPos = -1, dataLen = 0;
            while (pos + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int len = BitConverter.ToInt32(b, pos + 4);
                if (id == "data") { dataPos = pos + 8; dataLen = Math.Min(len, b.Length - dataPos); break; }
                pos += 8 + len;
            }
            if (dataPos < 0) throw new Exception("data chunk nahi mila");
            int n = dataLen / 2;
            var f = new float[n];
            for (int i = 0; i < n; i++) f[i] = BitConverter.ToInt16(b, dataPos + i * 2) / 32768f;
            var clip = AudioClip.Create(name, n / ch, ch, hz, false);
            clip.SetData(f, 0);
            return clip;
        }

        // ---------- DUMP ----------
        void Dump()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Assets root: " + root + " (exists=" + Directory.Exists(root) + ")");
            sb.AppendLine("Overlay states: " + string.Join(",", new List<string>(frames.Keys).ToArray()));
            sb.AppendLine("Player: " + player.name + " pos=" + player.transform.position);
            foreach (var c in player.GetComponentsInChildren<Component>(true))
                if (c != null) sb.AppendLine("  component: " + c.gameObject.name + " : " + c.GetType().FullName);
            foreach (var r in player.GetComponentsInChildren<Renderer>(true))
                foreach (var m in r.sharedMaterials)
                    if (m != null) sb.AppendLine("  material: " + m.name + " texture=" + (m.mainTexture != null ? m.mainTexture.name + " " + m.mainTexture.width + "x" + m.mainTexture.height : "null"));
            foreach (var c in player.GetComponentsInChildren<Component>(true))
            {
                if (c == null || c.GetType().Name != "tk2dSpriteAnimator") continue;
                var lib = c.GetType().GetProperty("Library");
                var libObj = lib != null ? lib.GetValue(c, null) : null;
                var clipsF = libObj != null ? libObj.GetType().GetField("clips") : null;
                var clips = clipsF != null ? clipsF.GetValue(libObj) as Array : null;
                if (clips == null) continue;
                foreach (var cl in clips)
                {
                    var nm = cl.GetType().GetField("name").GetValue(cl);
                    var fr = cl.GetType().GetField("frames").GetValue(cl) as Array;
                    sb.AppendLine("  clip: " + nm + " frames=" + (fr != null ? fr.Length : 0));
                }
            }
            foreach (var a in Resources.FindObjectsOfTypeAll<AudioClip>())
                sb.AppendLine("  audioclip: " + a.name + " len=" + a.length.ToString("0.00"));
            var path = Path.Combine(Application.persistentDataPath, "NarutoSkin_dump.txt");
            File.WriteAllText(path, sb.ToString());
            Logger.LogInfo("Dump written: " + path);
        }
    }
}
