using UnityEngine;

namespace VRPetanque
{
    public enum PetanqueBallType
    {
        Boule = 0,
        Cochonnet = 1
    }

    public enum BallSpecialType
    {
        None = 0,
        HeavyIron = 1,
        SpinLock = 2
    }

    /// <summary>
    /// Realistic Pétanque ball physics:
    /// - Steel Boule (~0.72 kg): low bounce on gravel, increased damping & rolling resistance while grounded.
    /// - Jack / Cochonnet (~0.025 kg): lightweight wood ball that flies far when struck.
    /// - Anti-tunneling: ContinuousDynamic + Interpolate.
    /// - Anti-softlock: forces full stop below stopSpeedThreshold.
    /// - Triggers 3D spatial audio & VR haptic feedback on steel/gravel/wood impacts.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    [RequireComponent(typeof(SphereCollider))]
    public class PetanqueBall : MonoBehaviour
    {
        [Header("Ball Identity")]
        public PetanqueBallType ballType = PetanqueBallType.Boule;
        public PetanqueTeam team = PetanqueTeam.Player;

        [Header("Physics Properties")]
        [Tooltip("Steel boule ~0.72 kg, Jack (Cochonnet) ~0.025 kg")]
        public float massKg = 0.72f;
        public float radius = 0.0375f;

        [Header("Gravel Rolling & Damping")]
        public float airLinearDamping = 0.01f;
        public float airAngularDamping = 0.05f;
        public float groundLinearDamping = 0.48f;
        public float groundAngularDamping = 2.1f;
        [Tooltip("Rolling friction deceleration factor on gravel (a = mu * g).")]
        public float rollingFriction = 0.115f;
        [Tooltip("Subtle sideways gravel deflection while rolling.")]
        public float gravelDeflection = 0.03f;

        [Header("Anti-Softlock Stop")]
        public float stopSpeedThreshold = 0.06f;
        public float stopConfirmSeconds = 0.22f;

        [Header("Special & Boss Power Boules")]
        public float powerBouleMassKg = 1.42f;
        public float powerKnockbackImpulse = 1.25f;
        public Color powerGlowColor = new Color(1f, 0.72f, 0.12f);
        public Color spinLockGlowColor = new Color(0.18f, 1f, 0.76f);
        public float spinLockGroundDampingMult = 5.2f;
        public float spinLockFrictionMult = 4.6f;

        [Header("References (auto-wired by Editor Setup)")]
        public Rigidbody body;
        public SphereCollider sphereCollider;
        public Renderer visualRenderer;
        public TrailRenderer trailRenderer;
        public AudioSource rollingAudioSource;
        public Light powerLight;
        public ParticleSystem powerParticles;
        public PetanqueGameManager gameManager;
        public PetanqueAudioFeedback audioFeedback;
        public VRBouleThrower playerThrower;
        public CourtTerrainManager terrainManager;
        public PetanqueVFXController vfxController;

        public bool IsThrown { get; private set; }
        public bool IsDead { get; private set; }
        public bool IsHeld { get; private set; }
        public bool IsPowerBoule { get; private set; }
        public BallSpecialType ActiveSpecial { get; private set; } = BallSpecialType.None;
        public PetanqueTeam LastThrower { get; private set; }
        public ThrowMode LastThrowMode { get; private set; } = ThrowMode.Pointing;
        public bool IsGrounded => _groundTimer > 0f;
        public bool IsInPlay => IsThrown && !IsDead && !IsHeld && gameObject.activeInHierarchy;

        public float CurrentSpeed => body != null ? PetanqueCompat.GetVelocity(body).magnitude : 0f;

        public bool IsStopped
        {
            get
            {
                if (body == null || body.isKinematic || !gameObject.activeInHierarchy) return true;
                if (body.IsSleeping()) return true;
                return PetanqueCompat.GetVelocity(body).magnitude < stopSpeedThreshold
                    && body.angularVelocity.magnitude < 2.2f;
            }
        }

        private static int _nextBallUid;
        private int _ballUid;
        private float _groundTimer;
        private float _stillTimer;
        private float _lastSurfaceSfxTime;
        private float _baseMass;
        private Color _defaultTrailStart = Color.white;
        private MaterialPropertyBlock _propBlock;

        private void Reset()
        {
            body = GetComponent<Rigidbody>();
            sphereCollider = GetComponent<SphereCollider>();
            visualRenderer = GetComponent<Renderer>();
        }

        private void Awake()
        {
            if (body == null) body = GetComponent<Rigidbody>();
            if (sphereCollider == null) sphereCollider = GetComponent<SphereCollider>();
            if (visualRenderer == null) visualRenderer = GetComponent<Renderer>();

            _ballUid = ++_nextBallUid;
            _propBlock = new MaterialPropertyBlock();
            _baseMass = massKg;
            PetanqueCompat.ConfigureBallBody(body, massKg);

            if (trailRenderer != null)
            {
                _defaultTrailStart = trailRenderer.startColor;
                trailRenderer.emitting = false;
            }
            if (powerLight != null) powerLight.enabled = false;
            if (powerParticles != null) powerParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            if (rollingAudioSource != null && audioFeedback != null)
            {
                audioFeedback.ConfigureSpatialSource(rollingAudioSource, 0.5f, 16f);
                rollingAudioSource.loop = true;
                rollingAudioSource.volume = 0f;
                if (ballType == PetanqueBallType.Boule)
                {
                    rollingAudioSource.clip = audioFeedback.RollingLoopClip;
                    if (rollingAudioSource.clip != null) rollingAudioSource.Play();
                }
            }
        }

        // =========================================================================
        // Lifecycle Control
        // =========================================================================

        public void ParkAndHide(Vector3 parkPos)
        {
            DetachFromHand();
            IsThrown = false;
            IsDead = false;
            IsHeld = false;
            SetPowerBoule(false);
            SetSpecialMode(BallSpecialType.None);

            if (body != null) PetanqueCompat.SetKinematicSafe(body, true);
            transform.SetPositionAndRotation(parkPos, Quaternion.identity);
            if (trailRenderer != null) { trailRenderer.emitting = false; trailRenderer.Clear(); }
            if (visualRenderer != null && _propBlock != null)
                PetanqueCompat.ApplyTint(visualRenderer, _propBlock, Color.white, false);

            gameObject.SetActive(false);
        }

        public void PlaceKinematic(Vector3 pos, Quaternion rot)
        {
            gameObject.SetActive(true);
            DetachFromHand();
            IsThrown = false;
            IsDead = false;
            IsHeld = false;
            if (body != null) PetanqueCompat.SetKinematicSafe(body, true);
            transform.SetPositionAndRotation(pos, rot);
            if (trailRenderer != null) { trailRenderer.emitting = false; trailRenderer.Clear(); }
        }

        public void AttachToHand(Transform hand, Vector3 localOffset)
        {
            if (hand == null) return;
            gameObject.SetActive(true);
            if (body != null) PetanqueCompat.SetKinematicSafe(body, true);
            transform.SetParent(hand, false);
            transform.localPosition = localOffset;
            transform.localRotation = Quaternion.identity;
            IsHeld = true;
            if (trailRenderer != null) { trailRenderer.emitting = false; trailRenderer.Clear(); }
        }

        public void DetachFromHand()
        {
            if (transform.parent != null)
                transform.SetParent(null, true);
            IsHeld = false;
        }

        public void Launch(Vector3 velocity, Vector3 angularVelocity, PetanqueTeam thrower, ThrowMode mode = ThrowMode.Pointing)
        {
            gameObject.SetActive(true);
            DetachFromHand();
            IsHeld = false;
            IsThrown = true;
            IsDead = false;
            LastThrower = thrower;
            LastThrowMode = mode;
            _stillTimer = 0f;
            _groundTimer = 0f;

            if (body != null)
            {
                PetanqueCompat.SetKinematicSafe(body, false);
                bool heavy = IsPowerBoule || ActiveSpecial == BallSpecialType.HeavyIron;
                body.mass = heavy ? powerBouleMassKg : (_baseMass > 0f ? _baseMass : massKg);
                PetanqueCompat.SetDamping(body, airLinearDamping, airAngularDamping);
                body.WakeUp();
                PetanqueCompat.SetVelocity(body, velocity);
                body.angularVelocity = angularVelocity;
            }

            if (trailRenderer != null)
            {
                trailRenderer.Clear();
                trailRenderer.emitting = true;
            }

            if (audioFeedback != null)
                audioFeedback.PlayThrowWhoosh(transform.position, Mathf.Clamp01(velocity.magnitude / 9.5f));
        }

        public void ForceStop()
        {
            if (body == null || body.isKinematic) return;
            PetanqueCompat.SetVelocity(body, Vector3.zero);
            body.angularVelocity = Vector3.zero;
            body.Sleep();
            _stillTimer = 0f;
            if (trailRenderer != null) trailRenderer.emitting = false;
        }

        public void MarkOutOfBounds()
        {
            if (IsDead) return;
            IsDead = true;
            if (trailRenderer != null) trailRenderer.emitting = false;
            if (visualRenderer != null && _propBlock != null)
                PetanqueCompat.ApplyTint(visualRenderer, _propBlock, new Color(0.28f, 0.28f, 0.28f), true);
        }

        public void SetPowerBoule(bool active)
        {
            IsPowerBoule = active;
            ApplySpecialVisuals(active ? BallSpecialType.HeavyIron : ActiveSpecial);
        }

        public void SetSpecialMode(BallSpecialType special)
        {
            ActiveSpecial = special;
            ApplySpecialVisuals(IsPowerBoule ? BallSpecialType.HeavyIron : special);
        }

        private void ApplySpecialVisuals(BallSpecialType visualType)
        {
            bool active = visualType != BallSpecialType.None;
            bool heavy = visualType == BallSpecialType.HeavyIron;
            Color glow = heavy ? powerGlowColor : spinLockGlowColor;

            if (body != null)
                body.mass = heavy ? powerBouleMassKg : (_baseMass > 0f ? _baseMass : massKg);
            if (powerLight != null)
            {
                powerLight.color = glow;
                powerLight.enabled = active;
            }
            if (powerParticles != null)
            {
                var main = powerParticles.main;
                main.startColor = glow;
                if (active) powerParticles.Play(true);
                else powerParticles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
            if (trailRenderer != null)
            {
                trailRenderer.startColor = active ? glow : _defaultTrailStart;
                trailRenderer.widthMultiplier = active ? 2.1f : 1f;
            }
            if (visualRenderer != null && _propBlock != null)
                PetanqueCompat.ApplyTint(visualRenderer, _propBlock, glow, active);
        }

        // =========================================================================
        // Physics Step
        // =========================================================================

        private void FixedUpdate()
        {
            if (body == null || body.isKinematic)
            {
                UpdateRollingAudio(0f, false);
                return;
            }

            if (_groundTimer > 0f) _groundTimer -= Time.fixedDeltaTime;
            bool grounded = IsGrounded;

            float terrainFricMult = 1f;
            Vector3 terrainAccel = Vector3.zero;
            if (terrainManager != null)
                terrainManager.SampleForces(transform.position, grounded, out terrainFricMult, out terrainAccel);

            bool spinLock = ActiveSpecial == BallSpecialType.SpinLock && grounded;
            float linDamp = grounded ? groundLinearDamping * (spinLock ? spinLockGroundDampingMult : 1f) : airLinearDamping;
            float angDamp = grounded ? groundAngularDamping * (spinLock ? 2.5f : 1f) : airAngularDamping;
            PetanqueCompat.SetDamping(body, linDamp, angDamp);

            if (terrainAccel.sqrMagnitude > 1e-6f)
                body.AddForce(terrainAccel, ForceMode.Acceleration);

            Vector3 vel = PetanqueCompat.GetVelocity(body);
            Vector3 flatVel = new Vector3(vel.x, 0f, vel.z);
            float flatSpeed = flatVel.magnitude;

            if (grounded && flatSpeed > 0.0005f)
            {
                // Gravel rolling resistance (scaled by rough/slick patch & Spin Lock)
                Vector3 dir = flatVel / flatSpeed;
                float effectiveFric = rollingFriction * terrainFricMult * (spinLock ? spinLockFrictionMult : 1f);
                float decel = effectiveFric * Physics.gravity.magnitude * Time.fixedDeltaTime;
                body.AddForce(-dir * Mathf.Min(flatSpeed, decel), ForceMode.VelocityChange);

                // Subtle gravel pebble deflection
                if (gravelDeflection > 0f && flatSpeed > 0.18f)
                {
                    Vector3 side = new Vector3(-dir.z, 0f, dir.x);
                    float jitter = PetanqueCompat.NextGaussian() * gravelDeflection * flatSpeed * Time.fixedDeltaTime;
                    body.AddForce(side * jitter, ForceMode.VelocityChange);
                }
            }

            // Anti-softlock stop threshold
            if (grounded && vel.magnitude < stopSpeedThreshold && body.angularVelocity.magnitude < 2.6f)
            {
                _stillTimer += Time.fixedDeltaTime;
                if (_stillTimer >= stopConfirmSeconds)
                    ForceStop();
            }
            else
            {
                _stillTimer = 0f;
            }

            if (trailRenderer != null && trailRenderer.emitting && grounded && vel.magnitude < 0.55f)
                trailRenderer.emitting = false;

            if (transform.position.y < -2.5f)
            {
                MarkOutOfBounds();
                ForceStop();
                PetanqueCompat.SetKinematicSafe(body, true);
            }

            UpdateRollingAudio(flatSpeed, grounded);
        }

        private void UpdateRollingAudio(float flatSpeed, bool grounded)
        {
            if (rollingAudioSource == null || rollingAudioSource.clip == null) return;
            float targetVol = grounded ? Mathf.Clamp01(flatSpeed / 3.5f) * 0.5f : 0f;
            rollingAudioSource.volume = Mathf.MoveTowards(rollingAudioSource.volume, targetVol, Time.fixedDeltaTime * 4.5f);
            rollingAudioSource.pitch = 0.78f + Mathf.Clamp(flatSpeed, 0f, 5f) * 0.11f;
        }

        // =========================================================================
        // Collisions (No CompareTag — uses GetComponentInParent)
        // =========================================================================

        private void OnCollisionStay(Collision collision)
        {
            if (collision == null || collision.collider == null) return;
            var surface = collision.collider.GetComponentInParent<PetanqueSurface>();
            if (surface != null && surface.IsGround)
                _groundTimer = 0.08f;
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (collision == null || collision.collider == null) return;
            float impactSpeed = collision.relativeVelocity.magnitude;

            var otherBall = collision.collider.GetComponentInParent<PetanqueBall>();
            if (otherBall != null)
            {
                HandleBallCollision(otherBall, collision, impactSpeed);
                return;
            }

            var surface = collision.collider.GetComponentInParent<PetanqueSurface>();
            if (surface != null)
            {
                if (surface.IsGround) _groundTimer = 0.08f;

                if (impactSpeed > 0.35f && Time.time - _lastSurfaceSfxTime > 0.06f && audioFeedback != null)
                {
                    _lastSurfaceSfxTime = Time.time;
                    float k = Mathf.Clamp01(impactSpeed / 7f) * (ballType == PetanqueBallType.Cochonnet ? 0.45f : 1f);
                    if (surface.surfaceType == SurfaceType.WoodBorder)
                        audioFeedback.PlayWoodKnock(transform.position, k);
                    else
                    {
                        audioFeedback.PlayGravelLand(transform.position, k);
                        if (vfxController != null && impactSpeed > 1.8f && ballType == PetanqueBallType.Boule)
                            vfxController.PlayGravelDust(transform.position, k);
                    }
                }

                if ((IsPowerBoule || ActiveSpecial == BallSpecialType.HeavyIron) && surface.IsGround && impactSpeed > 2f && audioFeedback != null)
                    audioFeedback.PlayPowerImpact(transform.position);
            }
        }

        private void HandleBallCollision(PetanqueBall other, Collision collision, float impactSpeed)
        {
            // Heavy Iron / Boss Power Boule bonus knockback
            if ((IsPowerBoule || ActiveSpecial == BallSpecialType.HeavyIron) && other.body != null && !other.body.isKinematic)
            {
                Vector3 push = other.transform.position - transform.position;
                push.y = 0f;
                if (push.sqrMagnitude > 1e-5f)
                {
                    other.body.AddForce(
                        push.normalized * (powerKnockbackImpulse * Mathf.Clamp01(impactSpeed / 5f)) + Vector3.up * 0.06f,
                        ForceMode.Impulse);
                }
                if (audioFeedback != null) audioFeedback.PlayPowerImpact(transform.position);
            }

            // Ensure only one ball of the pair plays audio / triggers callbacks
            if (_ballUid >= other._ballUid) return;
            if (impactSpeed < 0.16f) return;

            Vector3 point = collision.contactCount > 0
                ? collision.GetContact(0).point
                : (transform.position + other.transform.position) * 0.5f;
            float intensity = Mathf.Clamp01(impactSpeed / 8f);

            if (audioFeedback != null)
            {
                if (ballType == PetanqueBallType.Cochonnet || other.ballType == PetanqueBallType.Cochonnet)
                    audioFeedback.PlayJackHit(point, intensity);
                else
                    audioFeedback.PlayMetalClack(point, intensity);
            }

            bool playerInvolved = team == PetanqueTeam.Player || other.team == PetanqueTeam.Player
                               || LastThrower == PetanqueTeam.Player || other.LastThrower == PetanqueTeam.Player;
            if (playerThrower != null && playerInvolved && impactSpeed > 0.45f)
                playerThrower.SendHapticPulse(Mathf.Lerp(0.25f, 1f, intensity), Mathf.Lerp(0.04f, 0.14f, intensity));

            if (gameManager != null)
                gameManager.NotifyBallCollision(this, other, impactSpeed, point);
        }
    }
}
