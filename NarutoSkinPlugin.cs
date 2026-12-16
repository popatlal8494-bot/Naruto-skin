using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace NarutoSkin
{
    // Hornet skin -> Naruto skin (pixel), attack effect, audio swap.
    // Game-specific classes (tk2d etc.) are reached ONLY via reflection, so nothing is guessed at compile time.
    // STATUS: not compiled / not tested. Run DumpMode first and read the dump file.
    [BepInPlugin("community.narutoskin", "Naruto Skin", "0.1.0")]
    public sealed class NarutoSkinPlugin : BaseUnityPlugin
    {
        ConfigEntry<bool> dumpMode, swapTextures, swapSprites, swapAudio, attackFx;
        ConfigEntry<string> playerName, attackClipKeywords;
        ConfigEntry<float> pixelsPerUnit, fxScale, fxFps;

        string root, texDir, spriteDir, audioDir, fxDir;
        GameObject player;
        float nextScan, nextAudioScan;
        bool dumped;
        string lastClip = "";
        readonly Dictionary<string, Texture2D> texCache = new Dictionary<string, Texture2D>();
        readonly Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();
        readonly Dictionary<string, AudioClip> audioCache = new Dictionary<string, AudioClip>();
        readonly HashSet<int> swappedMats = new HashSet<int>();
        List<Sprite> fxFrames;

        void Awake()
        {
            dumpMode = Config.Bind("Debug", "DumpMode", true, "Player/animation/texture/audio names ko dump file me likhta hai.");
            playerName = Config.Bind("Player", "ObjectName", "Hero_Hornet", "Player GameObject ka naam (dump se confirm karo).");
            swapTextures = Config.Bind("Skin", "SwapAtlasTextures", true, "Assets/Textures/<textureName>.png se atlas texture badlo (original atlas ke same size/layout me).");
            swapSprites = Config.Bind("Skin", "SwapSpriteRenderers", true, "Assets/Sprites/<spriteName>.png se SpriteRenderer ke sprites badlo.");
            pixelsPerUnit = Config.Bind("Skin", "PixelsPerUnit", 64f, "Naye sprite ka PPU.");
            attackFx = Config.Bind("Attack", "Enabled", true, "Attack par Naruto-style effect + frames chalao.");
            attackClipKeywords = Config.Bind("Attack", "ClipKeywords", "slash,attack", "Comma-separated; animation clip name me ye shabd ho to attack maana jaye.");
            fxScale = Config.Bind("Attack", "FxScale", 1f, "Effect size.");
            fxFps = Config.Bind("Attack", "FxFps", 18f, "Effect frames per second.");
            swapAudio = Config.Bind("Audio", "Enabled", true, "Assets/Audio/<originalClipName>.wav se audio badlo.");

            root = Path.Combine(Path.GetDirectoryName(Info.Location), "Assets");
            texDir = Path.Combine(root, "Textures");
            spriteDir = Path.Combine(root, "Sprites");
            audioDir = Path.Combine(root, "Audio");
            fxDir = Path.Combine(root, "AttackFx");
            Logger.LogInfo("NarutoSkin loaded. root=" + root);
        }

        void LateUpdate()
        {
            if (player == null && Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 1f;
                player = GameObject.Find(playerName.Value);
                if (player != null) { Logger.LogInfo("Player found: " + player.name); swappedMats.Clear(); }
            }
            if (player != null)
            {
                if (dumpMode.Value && !dumped) { dumped = true; try { Dump(); } catch (Exception e) { Logger.LogError(e); } }
                try { SwapSkin(); } catch (Exception e) { Logger.LogError(e); }
                if (attackFx.Value) { try { WatchAttack(); } catch (Exception e) { Logger.LogError(e); } }
            }
            if (swapAudio.Value && Time.unscaledTime >= nextAudioScan)
            {
                nextAudioScan = Time.unscaledTime + 0.2f;
                try { SwapAudio(); } catch (Exception e) { Logger.LogError(e); }
            }
        }

        // ---------- SKIN ----------
        void SwapSkin()
        {
            foreach (var r in player.GetComponentsInChildren<Renderer>(true))
            {
                if (swapTextures.Value)
                {
                    foreach (var m in r.sharedMaterials)
                    {
                        if (m == null || m.mainTexture == null) continue;
                        int id = m.GetInstanceID();
                        if (swappedMats.Contains(id)) continue;
                        swappedMats.Add(id);
                        var t = LoadTexture(Path.Combine(texDir, m.mainTexture.name + ".png"));
                        if (t != null) { m.mainTexture = t; Logger.LogInfo("Texture swapped: " + m.mainTexture.name); }
                    }
                }
                var sr = r as SpriteRenderer;
                if (swapSprites.Value && sr != null && sr.sprite != null)
                {
                    string n = sr.sprite.name;
                    Sprite s;
                    if (!spriteCache.TryGetValue(n, out s))
                    {
                        var t = LoadTexture(Path.Combine(spriteDir, n + ".png"));
                        s = t == null ? null : Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f), pixelsPerUnit.Value);
                        if (s != null) s.name = n;
                        spriteCache[n] = s;
                    }
                    if (s != null && sr.sprite != s) sr.sprite = s;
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
                    t.filterMode = FilterMode.Point;   // pixelated look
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
                    StartCoroutine(PlayFx());
                    PlayAttackSound();
                    return;
                }
            }
        }

        // tk2dSpriteAnimator.CurrentClip.name ya UnityEngine.Animator -- reflection se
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
                        if (t != null) fxFrames.Add(Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f), pixelsPerUnit.Value));
                    }
                }
            }
            if (fxFrames.Count == 0) yield break;
            var go = new GameObject("NarutoAttackFx");
            var sr = go.AddComponent<SpriteRenderer>();
            sr.sortingOrder = 100;
            float facing = player.transform.lossyScale.x < 0 ? -1f : 1f;
            go.transform.position = player.transform.position + new Vector3(1.2f * facing, 0.2f, -0.1f);
            go.transform.localScale = new Vector3(fxScale.Value * facing, fxScale.Value, 1f);
            for (int i = 0; i < fxFrames.Count; i++)
            {
                sr.sprite = fxFrames[i];
                yield return new WaitForSeconds(1f / Mathf.Max(1f, fxFps.Value));
            }
            Destroy(go);
        }

        void PlayAttackSound()
        {
            var clip = LoadWav(Path.Combine(audioDir, "naruto_attack.wav"));
            if (clip != null) AudioSource.PlayClipAtPoint(clip, player.transform.position);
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

        // PCM 16-bit WAV only
        static AudioClip ParseWav(byte[] b, string name)
        {
            int ch = BitConverter.ToInt16(b, 22), hz = BitConverter.ToInt32(b, 24), bits = BitConverter.ToInt16(b, 34);
            if (bits != 16) throw new Exception("sirf 16-bit PCM WAV support hai");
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
            sb.AppendLine("Player: " + player.name);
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
