using UnityEngine;

namespace VRPetanque
{
    public enum RivalReactionVoice
    {
        ThrowEffort = 0,
        Celebrate = 1,
        Shock = 2,
        Taunt = 3,
        Defeat = 4
    }

    /// <summary>
    /// Procedural 3D Spatial Audio synthesizer using AudioClip.Create.
    /// Zero external .wav dependencies: generates steel clacks, gravel landings, wood knocks,
    /// gravel rolling loop, minion hits/KO, enemy voice reactions, and score chimes at runtime.
    /// </summary>
    public class PetanqueAudioFeedback : MonoBehaviour
    {
        private const int SampleRate = 44100;

        [Header("Audio Mix")]
        [Range(0f, 1f)] public float masterVolume = 0.9f;
        [Range(6, 36)] public int spatialPoolSize = 20;
        public float minSpatialDistance = 0.8f;
        public float maxSpatialDistance = 28f;

        [Header("Park Ambience")]
        public bool enableParkAmbience = true;
        [Range(0f, 1f)] public float ambienceVolume = 0.22f;
        public AudioSource ambienceSource;

        public AudioClip RollingLoopClip
        {
            get
            {
                EnsureClipsBuilt();
                return _rollingClip;
            }
        }

        private AudioSource[] _pool;
        private int _poolCursor;
        private bool _clipsBuilt;
        private float _birdTimer;

        private AudioClip _metalClackClip;
        private AudioClip _jackHitClip;
        private AudioClip _gravelThudClip;
        private AudioClip _woodKnockClip;
        private AudioClip _rollingClip;
        private AudioClip _minionHitClip;
        private AudioClip _minionKoClip;
        private AudioClip _minionKickClip;
        private AudioClip _scoreChimeClip;
        private AudioClip _stageWinClip;
        private AudioClip _stageLoseClip;
        private AudioClip _whooshClip;
        private AudioClip _uiClickClip;
        private AudioClip _powerChargeClip;
        private AudioClip _powerImpactClip;
        private AudioClip _parkWindClip;
        private AudioClip _birdChirpClip;
        private AudioClip[] _rivalVoices;

        private void Awake()
        {
            EnsureClipsBuilt();
            BuildPool();

            if (ambienceSource != null)
            {
                ambienceSource.clip = _parkWindClip;
                ambienceSource.loop = true;
                ambienceSource.spatialBlend = 0f;
                ambienceSource.volume = ambienceVolume * masterVolume;
                ambienceSource.playOnAwake = false;
                if (enableParkAmbience && _parkWindClip != null)
                    ambienceSource.Play();
            }

            _birdTimer = Random.Range(3f, 7f);
        }

        private void Update()
        {
            if (!enableParkAmbience || _birdChirpClip == null) return;
            _birdTimer -= Time.deltaTime;
            if (_birdTimer > 0f) return;

            _birdTimer = Random.Range(4f, 9f);
            Vector2 dir = Random.insideUnitCircle.normalized * Random.Range(8f, 16f);
            Vector3 pos = new Vector3(dir.x, Random.Range(3.5f, 6.5f), dir.y + 6f);
            PlaySpatial(_birdChirpClip, pos, Random.Range(0.22f, 0.42f), Random.Range(0.9f, 1.18f), 2.5f, 40f);
        }

        private void BuildPool()
        {
            if (_pool != null) return;
            int count = Mathf.Clamp(spatialPoolSize, 6, 36);
            _pool = new AudioSource[count];
            for (int i = 0; i < count; i++)
            {
                var go = new GameObject("SpatialVoice_" + i);
                go.transform.SetParent(transform, false);
                var src = go.AddComponent<AudioSource>();
                ConfigureSpatialSource(src, minSpatialDistance, maxSpatialDistance);
                _pool[i] = src;
            }
        }

        public void ConfigureSpatialSource(AudioSource src, float minDist, float maxDist)
        {
            if (src == null) return;
            src.playOnAwake = false;
            src.spatialBlend = 1f;
            src.rolloffMode = AudioRolloffMode.Logarithmic;
            src.minDistance = Mathf.Max(0.1f, minDist);
            src.maxDistance = Mathf.Max(src.minDistance + 1f, maxDist);
            src.dopplerLevel = 0f;
        }

        public void PlaySpatial(AudioClip clip, Vector3 worldPos, float volume, float pitch = 1f, float minDist = -1f, float maxDist = -1f)
        {
            if (clip == null) return;
            if (_pool == null) BuildPool();
            if (_pool == null || _pool.Length == 0) return;

            AudioSource chosen = null;
            for (int i = 0; i < _pool.Length; i++)
            {
                int idx = (_poolCursor + i) % _pool.Length;
                if (_pool[idx] != null && !_pool[idx].isPlaying)
                {
                    chosen = _pool[idx];
                    _poolCursor = (idx + 1) % _pool.Length;
                    break;
                }
            }

            if (chosen == null)
            {
                chosen = _pool[_poolCursor];
                _poolCursor = (_poolCursor + 1) % _pool.Length;
            }

            if (chosen == null) return;

            chosen.transform.position = worldPos;
            chosen.minDistance = minDist > 0f ? minDist : minSpatialDistance;
            chosen.maxDistance = maxDist > 0f ? maxDist : maxSpatialDistance;
            chosen.pitch = Mathf.Clamp(pitch, 0.4f, 2.5f);
            chosen.volume = Mathf.Clamp01(volume * masterVolume);
            chosen.clip = clip;
            chosen.Play();
        }

        // =========================================================================
        // Public Gameplay SFX API
        // =========================================================================

        public void PlayMetalClack(Vector3 pos, float intensity)
        {
            EnsureClipsBuilt();
            PlaySpatial(_metalClackClip, pos, Mathf.Lerp(0.3f, 1f, intensity), Random.Range(0.93f, 1.09f));
        }

        public void PlayJackHit(Vector3 pos, float intensity)
        {
            EnsureClipsBuilt();
            PlaySpatial(_jackHitClip, pos, Mathf.Lerp(0.25f, 0.85f, intensity), Random.Range(0.95f, 1.12f));
        }

        public void PlayGravelLand(Vector3 pos, float intensity)
        {
            EnsureClipsBuilt();
            PlaySpatial(_gravelThudClip, pos, Mathf.Lerp(0.18f, 0.9f, intensity), Random.Range(0.86f, 1.12f));
        }

        public void PlayWoodKnock(Vector3 pos, float intensity)
        {
            EnsureClipsBuilt();
            PlaySpatial(_woodKnockClip, pos, Mathf.Lerp(0.22f, 0.9f, intensity), Random.Range(0.9f, 1.1f));
        }

        public void PlayMinionHit(Vector3 pos, float intensity)
        {
            EnsureClipsBuilt();
            PlaySpatial(_minionHitClip, pos, Mathf.Lerp(0.55f, 1f, intensity), Random.Range(0.9f, 1.15f), 1.2f, 34f);
        }

        public void PlayMinionKO(Vector3 pos)
        {
            EnsureClipsBuilt();
            PlaySpatial(_minionKoClip, pos, 1f, Random.Range(0.94f, 1.06f), 1.5f, 38f);
        }

        public void PlayMinionKick(Vector3 pos)
        {
            EnsureClipsBuilt();
            PlaySpatial(_minionKickClip, pos, 0.85f, Random.Range(0.92f, 1.1f));
        }

        public void PlayScoreChime(Vector3 pos)
        {
            EnsureClipsBuilt();
            PlaySpatial(_scoreChimeClip, pos, 0.82f, 1f, 3f, 50f);
        }

        public void PlayStageWin(Vector3 pos)
        {
            EnsureClipsBuilt();
            PlaySpatial(_stageWinClip, pos, 0.92f, 1f, 3f, 50f);
        }

        public void PlayStageLose(Vector3 pos)
        {
            EnsureClipsBuilt();
            PlaySpatial(_stageLoseClip, pos, 0.85f, 1f, 3f, 50f);
        }

        public void PlayThrowWhoosh(Vector3 pos, float intensity)
        {
            EnsureClipsBuilt();
            PlaySpatial(_whooshClip, pos, Mathf.Lerp(0.08f, 0.45f, intensity), Mathf.Lerp(0.85f, 1.25f, intensity), 0.5f, 14f);
        }

        public void PlayUiClick(Vector3 pos)
        {
            EnsureClipsBuilt();
            PlaySpatial(_uiClickClip, pos, 0.38f, Random.Range(0.96f, 1.05f), 0.4f, 10f);
        }

        public void PlayPowerCharge(Vector3 pos)
        {
            EnsureClipsBuilt();
            PlaySpatial(_powerChargeClip, pos, 0.9f, 1f, 2f, 45f);
        }

        public void PlayPowerImpact(Vector3 pos)
        {
            EnsureClipsBuilt();
            PlaySpatial(_powerImpactClip, pos, 1f, Random.Range(0.95f, 1.05f), 2f, 45f);
        }

        public void PlayRivalVoice(Vector3 pos, RivalReactionVoice voice, float pitch = 1f)
        {
            EnsureClipsBuilt();
            int idx = (int)voice;
            if (_rivalVoices == null || idx < 0 || idx >= _rivalVoices.Length) return;
            PlaySpatial(_rivalVoices[idx], pos, 0.88f, pitch * Random.Range(0.96f, 1.05f), 1.5f, 38f);
        }

        // =========================================================================
        // Procedural Waveform Generators
        // =========================================================================

        private void EnsureClipsBuilt()
        {
            if (_clipsBuilt) return;
            _clipsBuilt = true;
            var rng = new System.Random(2026);

            _metalClackClip = SynthesizeMetalClack(rng);
            _jackHitClip = SynthesizeModal("JackHit", new[] { 980f, 1820f, 2960f }, new[] { 1f, 0.48f, 0.2f }, new[] { 0.038f, 0.024f, 0.014f }, 0.2f, 0.4f, rng);
            _gravelThudClip = SynthesizeGravelThud(rng);
            _woodKnockClip = SynthesizeModal("WoodKnock", new[] { 205f, 460f, 840f, 1340f }, new[] { 1f, 0.55f, 0.32f, 0.14f }, new[] { 0.075f, 0.045f, 0.028f, 0.018f }, 0.32f, 0.45f, rng);
            _rollingClip = SynthesizeRollingLoop(rng);
            _minionHitClip = SynthesizeMinionHit(rng);
            _minionKoClip = SynthesizeMinionKO(rng);
            _minionKickClip = SynthesizeKick(rng);
            _scoreChimeClip = SynthesizeArpeggio("ScoreChime", new[] { 523.25f, 659.25f, 783.99f, 1046.5f }, 0.09f, 0.45f);
            _stageWinClip = SynthesizeArpeggio("StageWin", new[] { 392f, 523.25f, 659.25f, 783.99f, 1046.5f, 1318.5f }, 0.11f, 0.9f);
            _stageLoseClip = SynthesizeArpeggio("StageLose", new[] { 440f, 392f, 349.23f, 293.66f }, 0.18f, 0.75f);
            _whooshClip = SynthesizeWhoosh(rng);
            _uiClickClip = SynthesizeModal("UiClick", new[] { 860f, 1720f }, new[] { 1f, 0.25f }, new[] { 0.045f, 0.025f }, 0.09f, 0f, rng);
            _powerChargeClip = SynthesizePowerCharge();
            _powerImpactClip = SynthesizePowerImpact(rng);
            _parkWindClip = SynthesizeParkWind(rng);
            _birdChirpClip = SynthesizeBirdChirp(rng);

            _rivalVoices = new AudioClip[5];
            _rivalVoices[(int)RivalReactionVoice.ThrowEffort] = SynthesizeVoice("VoiceEffort", 0.22f, 160f, 125f, 640f, 1120f, 1, rng);
            _rivalVoices[(int)RivalReactionVoice.Celebrate] = SynthesizeVoice("VoiceCelebrate", 0.52f, 190f, 300f, 820f, 1280f, 1, rng);
            _rivalVoices[(int)RivalReactionVoice.Shock] = SynthesizeVoice("VoiceShock", 0.32f, 310f, 410f, 500f, 920f, 1, rng);
            _rivalVoices[(int)RivalReactionVoice.Taunt] = SynthesizeVoice("VoiceTaunt", 0.48f, 215f, 175f, 740f, 1180f, 2, rng);
            _rivalVoices[(int)RivalReactionVoice.Defeat] = SynthesizeVoice("VoiceDefeat", 0.72f, 200f, 105f, 470f, 820f, 1, rng);
        }

        private static float NextNoise(System.Random rng) => (float)(rng.NextDouble() * 2.0 - 1.0);

        private static AudioClip CreateNormalizedClip(string clipName, float[] samples)
        {
            float peak = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float a = Mathf.Abs(samples[i]);
                if (a > peak) peak = a;
            }
            if (peak > 1e-6f)
            {
                float gain = 0.9f / peak;
                for (int i = 0; i < samples.Length; i++) samples[i] *= gain;
            }

            AudioClip clip = AudioClip.Create(clipName, Mathf.Max(1, samples.Length), 1, SampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private static AudioClip SynthesizeMetalClack(System.Random rng)
        {
            int len = (int)(SampleRate * 0.5f);
            float[] data = new float[len];
            float[] freqs = { 2380f, 3920f, 5540f, 7420f, 9180f };
            float[] amps = { 1f, 0.72f, 0.48f, 0.3f, 0.16f };
            float[] decay = { 0.2f, 0.13f, 0.085f, 0.055f, 0.035f };
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                float s = 0f;
                for (int k = 0; k < freqs.Length; k++)
                    s += amps[k] * Mathf.Exp(-t / decay[k]) * Mathf.Sin(2f * Mathf.PI * freqs[k] * t);
                if (t < 0.004f) s += NextNoise(rng) * 1.4f * (1f - t / 0.004f);
                data[i] = s;
            }
            return CreateNormalizedClip("MetalClack", data);
        }

        private static AudioClip SynthesizeGravelThud(System.Random rng)
        {
            int len = (int)(SampleRate * 0.28f);
            float[] data = new float[len];
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                lp += (NextNoise(rng) - lp) * 0.18f;
                float env = Mathf.Exp(-t / 0.048f);
                float grit = rng.NextDouble() < 0.03 * Mathf.Exp(-t / 0.07f) ? NextNoise(rng) * 0.85f : 0f;
                float thump = Mathf.Sin(2f * Mathf.PI * (92f - 35f * t) * t) * Mathf.Exp(-t / 0.038f);
                data[i] = lp * env * 1.6f + grit + thump * 0.9f;
            }
            return CreateNormalizedClip("GravelThud", data);
        }

        private static AudioClip SynthesizeModal(string name, float[] freqs, float[] amps, float[] decays, float duration, float click, System.Random rng)
        {
            int len = (int)(SampleRate * duration);
            float[] data = new float[len];
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                float s = 0f;
                for (int k = 0; k < freqs.Length; k++)
                    s += amps[k] * Mathf.Exp(-t / decays[k]) * Mathf.Sin(2f * Mathf.PI * freqs[k] * t);
                if (click > 0f && t < 0.003f)
                    s += NextNoise(rng) * click * (1f - t / 0.003f);
                data[i] = s * Mathf.Clamp01(t / 0.0015f);
            }
            return CreateNormalizedClip(name, data);
        }

        private static AudioClip SynthesizeRollingLoop(System.Random rng)
        {
            int len = SampleRate;
            float[] raw = new float[len];
            float lp1 = 0f, lp2 = 0f;
            for (int i = 0; i < len; i++)
            {
                lp1 += (NextNoise(rng) - lp1) * 0.08f;
                lp2 += (lp1 - lp2) * 0.3f;
                float pebble = rng.NextDouble() < 0.012 ? NextNoise(rng) * 0.65f : 0f;
                raw[i] = lp2 * 2.2f + pebble;
            }
            int fade = 1500;
            for (int i = 0; i < fade; i++)
            {
                float w = i / (float)fade;
                raw[i] = raw[i] * w + raw[len - fade + i] * (1f - w);
            }
            float[] loop = new float[len - fade];
            System.Array.Copy(raw, 0, loop, 0, loop.Length);
            return CreateNormalizedClip("GravelRollLoop", loop);
        }

        private static AudioClip SynthesizeMinionHit(System.Random rng)
        {
            int len = (int)(SampleRate * 0.42f);
            float[] data = new float[len];
            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                float clank = Mathf.Sin(2f * Mathf.PI * 1240f * t) * Mathf.Exp(-t / 0.055f)
                            + Mathf.Sin(2f * Mathf.PI * 2680f * t) * 0.45f * Mathf.Exp(-t / 0.035f);
                float freq = Mathf.Lerp(430f, 95f, t / 0.42f);
                phase += freq / SampleRate;
                float buzz = ((phase % 1f) < 0.5f ? 1f : -1f) * 0.45f * Mathf.Exp(-t / 0.16f);
                float punch = t < 0.018f ? NextNoise(rng) * (1f - t / 0.018f) : 0f;
                data[i] = clank + buzz + punch;
            }
            return CreateNormalizedClip("MinionHit", data);
        }

        private static AudioClip SynthesizeMinionKO(System.Random rng)
        {
            int len = (int)(SampleRate * 0.85f);
            float[] data = new float[len];
            float phase = 0f, lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                float freq = Mathf.Lerp(680f, 55f, Mathf.Sqrt(t / 0.85f));
                phase += freq / SampleRate;
                float saw = (phase % 1f) * 2f - 1f;
                lp += (NextNoise(rng) - lp) * 0.24f;
                float boom = lp * Mathf.Exp(-t / 0.2f) * 1.4f + Mathf.Sin(2f * Mathf.PI * 58f * t) * Mathf.Exp(-t / 0.24f);
                data[i] = saw * 0.5f * Mathf.Exp(-t / 0.48f) + boom;
            }
            return CreateNormalizedClip("MinionKO", data);
        }

        private static AudioClip SynthesizeKick(System.Random rng)
        {
            int len = (int)(SampleRate * 0.18f);
            float[] data = new float[len];
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                data[i] = Mathf.Sin(2f * Mathf.PI * (175f - 280f * t) * t) * Mathf.Exp(-t / 0.048f)
                        + (t < 0.01f ? NextNoise(rng) * 0.55f : 0f);
            }
            return CreateNormalizedClip("MinionKick", data);
        }

        private static AudioClip SynthesizeArpeggio(string name, float[] notes, float step, float tail)
        {
            float total = notes.Length * step + tail;
            int len = (int)(SampleRate * total);
            float[] data = new float[len];
            for (int n = 0; n < notes.Length; n++)
            {
                int start = (int)(n * step * SampleRate);
                for (int i = start; i < len; i++)
                {
                    float t = (i - start) / (float)SampleRate;
                    float env = Mathf.Clamp01(t / 0.01f) * Mathf.Exp(-t / (0.16f + tail * 0.28f));
                    data[i] += (Mathf.Sin(2f * Mathf.PI * notes[n] * t) + 0.28f * Mathf.Sin(4f * Mathf.PI * notes[n] * t)) * env;
                }
            }
            return CreateNormalizedClip(name, data);
        }

        private static AudioClip SynthesizeWhoosh(System.Random rng)
        {
            int len = (int)(SampleRate * 0.36f);
            float[] data = new float[len];
            float lp = 0f, bp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                float env = Mathf.Sin(Mathf.PI * t / 0.36f);
                lp += (NextNoise(rng) - lp) * Mathf.Lerp(0.05f, 0.24f, env);
                bp += (lp - bp) * 0.5f;
                data[i] = (lp - bp) * env * env;
            }
            return CreateNormalizedClip("Whoosh", data);
        }

        private static AudioClip SynthesizePowerCharge()
        {
            int len = SampleRate;
            float[] data = new float[len];
            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                float f = Mathf.Lerp(130f, 880f, t * t);
                phase += f / SampleRate;
                float trem = 0.6f + 0.4f * Mathf.Sin(2f * Mathf.PI * Mathf.Lerp(6f, 20f, t) * t);
                float env = Mathf.Clamp01(t * 4f) * Mathf.Clamp01((1f - t) * 8f);
                data[i] = (Mathf.Sin(2f * Mathf.PI * phase) + 0.38f * Mathf.Sin(6f * Mathf.PI * phase)) * trem * env;
            }
            return CreateNormalizedClip("PowerCharge", data);
        }

        private static AudioClip SynthesizePowerImpact(System.Random rng)
        {
            int len = (int)(SampleRate * 0.72f);
            float[] data = new float[len];
            float lp = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                lp += (NextNoise(rng) - lp) * 0.12f;
                data[i] = Mathf.Sin(2f * Mathf.PI * (72f - 28f * t) * t) * Mathf.Exp(-t / 0.28f) * 1.2f
                        + lp * Mathf.Exp(-t / 0.14f) * 1.8f
                        + Mathf.Sin(2f * Mathf.PI * 2550f * t) * Mathf.Exp(-t / 0.11f) * 0.42f;
            }
            return CreateNormalizedClip("PowerImpact", data);
        }

        private static AudioClip SynthesizeParkWind(System.Random rng)
        {
            int len = SampleRate * 5;
            float[] raw = new float[len];
            float lp1 = 0f, lp2 = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                lp1 += (NextNoise(rng) - lp1) * 0.02f;
                lp2 += (lp1 - lp2) * 0.05f;
                float swell = 0.55f + 0.45f * Mathf.Sin(2f * Mathf.PI * t / 5f);
                raw[i] = lp2 * swell * 5.5f;
            }
            int fade = SampleRate / 2;
            for (int i = 0; i < fade; i++)
            {
                float w = i / (float)fade;
                raw[i] = raw[i] * w + raw[len - fade + i] * (1f - w);
            }
            float[] loop = new float[len - fade];
            System.Array.Copy(raw, 0, loop, 0, loop.Length);
            return CreateNormalizedClip("ParkWind", loop);
        }

        private static AudioClip SynthesizeBirdChirp(System.Random rng)
        {
            int chirps = 4;
            float chirpDur = 0.085f, gap = 0.055f;
            int len = (int)(SampleRate * (chirps * (chirpDur + gap) + 0.08f));
            float[] data = new float[len];
            for (int c = 0; c < chirps; c++)
            {
                int start = (int)(c * (chirpDur + gap) * SampleRate);
                float baseF = 3200f * (1f + NextNoise(rng) * 0.12f);
                float phase = 0f;
                for (int i = 0; i < chirpDur * SampleRate && start + i < len; i++)
                {
                    float t = i / (float)SampleRate;
                    float f = baseF * (1f + 0.35f * Mathf.Sin(Mathf.PI * t / chirpDur));
                    phase += f / SampleRate;
                    data[start + i] += Mathf.Sin(2f * Mathf.PI * phase) * Mathf.Sin(Mathf.PI * t / chirpDur);
                }
            }
            return CreateNormalizedClip("BirdChirp", data);
        }

        private static AudioClip SynthesizeVoice(string name, float dur, float f0Start, float f0End, float form1, float form2, int syllables, System.Random rng)
        {
            int len = (int)(SampleRate * dur);
            float[] src = new float[len];
            float phase = 0f;
            for (int i = 0; i < len; i++)
            {
                float t = i / (float)SampleRate;
                float u = t / dur;
                float f0 = Mathf.Lerp(f0Start, f0End, u);
                phase += f0 / SampleRate;
                float saw = (phase % 1f) * 2f - 1f;
                float syl = syllables > 1 ? Mathf.Abs(Mathf.Sin(Mathf.PI * u * syllables)) : Mathf.Sin(Mathf.PI * Mathf.Min(1f, u * 1.05f));
                float env = Mathf.Clamp01(t / 0.015f) * Mathf.Clamp01((dur - t) / 0.05f) * syl;
                src[i] = (saw + NextNoise(rng) * 0.08f) * env;
            }
            float[] b1 = (float[])src.Clone();
            float[] b2 = (float[])src.Clone();
            ApplyBandPass(b1, form1, 5f);
            ApplyBandPass(b2, form2, 7f);
            float[] outBuf = new float[len];
            for (int i = 0; i < len; i++) outBuf[i] = b1[i] + b2[i] * 0.6f + src[i] * 0.05f;
            return CreateNormalizedClip(name, outBuf);
        }

        private static void ApplyBandPass(float[] buf, float centerFreq, float q)
        {
            float w0 = 2f * Mathf.PI * centerFreq / SampleRate;
            float alpha = Mathf.Sin(w0) / (2f * q);
            float cos = Mathf.Cos(w0);
            float a0 = 1f + alpha;
            float b0 = alpha / a0;
            float b2 = -alpha / a0;
            float a1 = (-2f * cos) / a0;
            float a2 = (1f - alpha) / a0;
            float x1 = 0f, x2 = 0f, y1 = 0f, y2 = 0f;
            for (int i = 0; i < buf.Length; i++)
            {
                float x0 = buf[i];
                float y0 = b0 * x0 + b2 * x2 - a1 * y1 - a2 * y2;
                x2 = x1; x1 = x0; y2 = y1; y1 = y0;
                buf[i] = y0;
            }
        }
    }
}
