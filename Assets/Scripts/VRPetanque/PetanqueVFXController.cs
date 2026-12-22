using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace VRPetanque
{
    /// <summary>
    /// Game Feel & Visual Feedback Controller:
    /// - Carreau / Direct Hit: brief slow-motion (0.35s unscaled) + steel spark burst + floating 3D callout text.
    /// - Gravel dust puff on heavy landings.
    /// - Glowing ground ring around the boule currently holding the point (closest to the jack).
    /// - Safe Time.timeScale restoration on disable/destroy so slow-mo can never get stuck.
    /// </summary>
    public class PetanqueVFXController : MonoBehaviour
    {
        [Header("Particle Systems (auto-wired)")]
        public ParticleSystem sparkBurstParticles;
        public ParticleSystem gravelDustParticles;

        [Header("Holding-Point Ground Ring (auto-wired)")]
        public Transform holdingPointRing;
        public Renderer holdingPointRingRenderer;

        [Header("Floating 3D Callout (World-Space Canvas, auto-wired)")]
        public Transform calloutRoot;
        public Text calloutText;

        [Header("Valid Jack Zone Marker (6m - 10m, auto-wired)")]
        public GameObject jackZoneHighlight;

        [Header("Tuning")]
        public float slowMoScale = 0.25f;
        public float slowMoDurationUnscaled = 0.35f;

        private Coroutine _slowMoRoutine;
        private Coroutine _calloutRoutine;
        private MaterialPropertyBlock _ringBlock;
        private float _baseFixedDelta = 0.02f;

        private void Awake()
        {
            _baseFixedDelta = Time.fixedDeltaTime > 0.001f ? Time.fixedDeltaTime : 0.02f;
            _ringBlock = new MaterialPropertyBlock();
            if (holdingPointRing != null) holdingPointRing.gameObject.SetActive(false);
            if (calloutRoot != null) calloutRoot.gameObject.SetActive(false);
            if (jackZoneHighlight != null) jackZoneHighlight.SetActive(false);
        }

        private void OnDisable()
        {
            RestoreTimeScale();
        }

        private void OnDestroy()
        {
            RestoreTimeScale();
        }

        private void RestoreTimeScale()
        {
            Time.timeScale = 1f;
            Time.fixedDeltaTime = _baseFixedDelta;
        }

        public void SetJackZoneVisible(bool visible)
        {
            if (jackZoneHighlight != null)
                jackZoneHighlight.SetActive(visible);
        }

        public void PlayGravelDust(Vector3 pos, float intensity)
        {
            if (gravelDustParticles == null) return;
            gravelDustParticles.transform.position = new Vector3(pos.x, Mathf.Max(0.03f, pos.y), pos.z);
            int count = Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(6f, 20f, intensity)), 5, 24);
            gravelDustParticles.Emit(count);
        }

        public void TriggerCarreauHit(Vector3 impactPos, string label, Color textColor, bool useSlowMo)
        {
            if (sparkBurstParticles != null)
            {
                sparkBurstParticles.transform.position = impactPos;
                sparkBurstParticles.Emit(28);
            }
            PlayGravelDust(impactPos, 1f);

            if (_calloutRoutine != null) StopCoroutine(_calloutRoutine);
            _calloutRoutine = StartCoroutine(FloatingCalloutRoutine(impactPos + Vector3.up * 0.45f, label, textColor));

            if (useSlowMo)
            {
                if (_slowMoRoutine != null) StopCoroutine(_slowMoRoutine);
                _slowMoRoutine = StartCoroutine(SlowMotionRoutine());
            }
        }

        private IEnumerator SlowMotionRoutine()
        {
            Time.timeScale = Mathf.Clamp(slowMoScale, 0.1f, 0.9f);
            Time.fixedDeltaTime = _baseFixedDelta * Time.timeScale;

            float elapsed = 0f;
            while (elapsed < slowMoDurationUnscaled)
            {
                elapsed += Time.unscaledDeltaTime;
                yield return null;
            }

            RestoreTimeScale();
            _slowMoRoutine = null;
        }

        private IEnumerator FloatingCalloutRoutine(Vector3 startPos, string label, Color color)
        {
            if (calloutRoot == null || calloutText == null) yield break;

            calloutRoot.gameObject.SetActive(true);
            calloutText.text = label;
            calloutText.color = color;

            float dur = 1.35f;
            float elapsed = 0f;
            while (elapsed < dur)
            {
                elapsed += Time.unscaledDeltaTime;
                float u = Mathf.Clamp01(elapsed / dur);
                calloutRoot.position = startPos + Vector3.up * (u * 0.85f);

                Camera cam = Camera.main;
                if (cam != null)
                {
                    Vector3 away = calloutRoot.position - cam.transform.position;
                    away.y = 0f;
                    if (away.sqrMagnitude > 1e-4f)
                        calloutRoot.rotation = Quaternion.LookRotation(away.normalized, Vector3.up);
                }

                float scale = 0.0032f * (1f + Mathf.Sin(u * Mathf.PI) * 0.25f);
                calloutRoot.localScale = Vector3.one * scale;
                Color c = color;
                c.a = 1f - Mathf.Pow(u, 2.2f);
                calloutText.color = c;
                yield return null;
            }

            calloutRoot.gameObject.SetActive(false);
            _calloutRoutine = null;
        }

        public void UpdateHoldingPointRing(PetanqueBall leaderBall, PetanqueTeam leaderTeam)
        {
            if (holdingPointRing == null) return;
            bool active = leaderBall != null && leaderTeam != PetanqueTeam.None;
            if (holdingPointRing.gameObject.activeSelf != active)
                holdingPointRing.gameObject.SetActive(active);
            if (!active) return;

            Vector3 p = leaderBall.transform.position;
            holdingPointRing.position = new Vector3(p.x, 0.012f, p.z);

            float pulse = 1f + Mathf.Sin(Time.time * 5.2f) * 0.12f;
            holdingPointRing.localScale = new Vector3(0.32f * pulse, 0.005f, 0.32f * pulse);

            if (holdingPointRingRenderer != null && _ringBlock != null)
            {
                Color c = leaderTeam == PetanqueTeam.Player
                    ? new Color(0.2f, 0.92f, 1f, 0.9f)
                    : new Color(1f, 0.36f, 0.2f, 0.9f);
                PetanqueCompat.ApplyTint(holdingPointRingRenderer, _ringBlock, c, true);
            }
        }
    }
}
