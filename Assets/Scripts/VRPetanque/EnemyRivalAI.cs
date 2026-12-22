using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;

namespace VRPetanque
{
    public enum RivalArchetype
    {
        Pointer = 0,
        Shooter = 1
    }

    [Serializable]
    public class RivalStageConfig
    {
        public string rivalName = "Stage 1: Pierre (Pointer)";
        public RivalArchetype archetype = RivalArchetype.Pointer;
        public Color jerseyColor = new Color(0.22f, 0.62f, 0.36f);
        [Tooltip("Horizontal aim spread (degrees, 1-sigma).")]
        public float aimSpreadDeg = 2.4f;
        [Tooltip("Speed spread fraction (0.05 = 5%, 1-sigma).")]
        public float speedSpreadPct = 0.055f;
        public float pointingAngleDeg = 52f;
        public float shootingAngleDeg = 14f;
        public float moveSpeed = 1.8f;
        public float voicePitch = 1.05f;
        public bool wearsCrown = false;
        public int powerBoulesPerEnd = 0;
    }

    /// <summary>
    /// 3D Rival Pétanque Opponent:
    /// - Walks to the throwing circle, aims, winds up, throws with real projectile ballistics.
    /// - Reacts with procedural animations: jump/cheer on score, flinch/shake when player knocks their boule away.
    /// - 2 Stage Progression: Pointer -> Shooter.
    /// - Displays a World-Space Name + Morale/HP gauge above head.
    /// </summary>
    public class EnemyRivalAI : MonoBehaviour
    {
        private enum RivalAnimState
        {
            Idle,
            Walking,
            Aiming,
            Throwing,
            Celebrating,
            Defeated
        }

        [Header("Scene Links (auto-wired)")]
        public PetanqueGameManager gameManager;
        public PetanqueAudioFeedback audioFeedback;
        public Camera viewCamera;
        public Transform idleStandPoint;
        public Transform throwCirclePoint;

        [Header("3D Character Rig")]
        public Transform bodyRoot;
        public Transform torsoPivot;
        public Transform headPivot;
        public Transform leftArmPivot;
        public Transform rightArmPivot;
        public Transform leftLegPivot;
        public Transform rightLegPivot;
        public Transform handSocket;
        public Transform mouthMesh;
        public GameObject bossCrown;
        public Renderer[] outfitRenderers;
        public ParticleSystem bossAuraParticles;
        public Light bossAuraLight;

        [Header("World-Space Morale Gauge")]
        public Transform gaugeRoot;
        public RectTransform moraleFillRect;
        public Image moraleFillImage;
        public Text rivalNameText;
        public Text rivalMoodText;

        [Header("Stage Profiles (0: Pointer, 1: Shooter)")]
        public RivalStageConfig[] stageConfigs = CreateDefaultStages();
        [Range(0.3f, 2.5f)] public float difficultyErrorScale = 1.0f;

        [Header("Ballistic Tuning")]
        public float pointingRollOffset = 0.9f;
        public float powerBouleSpeedBoost = 1.14f;

        public RivalStageConfig ActiveStage { get; private set; }
        public int CurrentStageIndex { get; private set; }
        public float Morale { get; private set; } = 100f;

        private RivalAnimState _animState = RivalAnimState.Idle;
        private float _stateElapsed;
        private float _walkCycle;
        private float _throwArmAngle;
        private float _flinchTimer;
        private float _crouchAmount;
        private int _powerBoulesRemaining;
        private bool _hasLookTarget;
        private Vector3 _lookTargetPos;
        private Coroutine _walkBackRoutine;
        private MaterialPropertyBlock _propBlock;

        public static RivalStageConfig[] CreateDefaultStages()
        {
            return new[]
            {
                new RivalStageConfig
                {
                    rivalName = "Stage 1: Pierre (Pointer)",
                    archetype = RivalArchetype.Pointer,
                    jerseyColor = new Color(0.22f, 0.62f, 0.36f),
                    aimSpreadDeg = 5.2f,
                    speedSpreadPct = 0.10f,
                    pointingAngleDeg = 53f,
                    shootingAngleDeg = 15f,
                    moveSpeed = 1.75f,
                    voicePitch = 1.06f,
                    wearsCrown = false,
                    powerBoulesPerEnd = 0
                },
                new RivalStageConfig
                {
                    rivalName = "Stage 2: Marcel (Shooter)",
                    archetype = RivalArchetype.Shooter,
                    jerseyColor = new Color(0.88f, 0.44f, 0.14f),
                    aimSpreadDeg = 3.8f,
                    speedSpreadPct = 0.075f,
                    pointingAngleDeg = 46f,
                    shootingAngleDeg = 13f,
                    moveSpeed = 1.95f,
                    voicePitch = 0.94f,
                    wearsCrown = false,
                    powerBoulesPerEnd = 0
                }
            };
        }

        private void Awake()
        {
            _propBlock = new MaterialPropertyBlock();
            if (stageConfigs == null || stageConfigs.Length == 0)
                stageConfigs = CreateDefaultStages();
            ApplyStage(0);
        }

        private void Start()
        {
            if (idleStandPoint != null)
                transform.SetPositionAndRotation(idleStandPoint.position, idleStandPoint.rotation);
        }

        // =========================================================================
        // Stage & State Setup
        // =========================================================================

        public void ApplyStage(int stageIndex)
        {
            if (stageConfigs == null || stageConfigs.Length == 0)
                stageConfigs = CreateDefaultStages();

            CurrentStageIndex = Mathf.Clamp(stageIndex, 0, stageConfigs.Length - 1);
            ActiveStage = stageConfigs[CurrentStageIndex] ?? new RivalStageConfig();
            Morale = 100f;
            _powerBoulesRemaining = ActiveStage.powerBoulesPerEnd;

            if (bossCrown != null) bossCrown.SetActive(ActiveStage.wearsCrown);
            if (outfitRenderers != null && _propBlock != null)
            {
                for (int i = 0; i < outfitRenderers.Length; i++)
                    PetanqueCompat.ApplyTint(outfitRenderers[i], _propBlock, ActiveStage.jerseyColor, true);
            }

            SetBossAura(false);
            if (rivalNameText != null) rivalNameText.text = ActiveStage.rivalName;
            RefreshMoraleUI();
            ResetToIdleSpot();
        }

        public void OnEndStarted()
        {
            _powerBoulesRemaining = ActiveStage != null ? ActiveStage.powerBoulesPerEnd : 0;
            SetBossAura(false);
        }

        public void ResetToIdleSpot()
        {
            StopWalkBack();
            if (idleStandPoint != null)
                transform.SetPositionAndRotation(idleStandPoint.position, idleStandPoint.rotation);
            SetAnimState(RivalAnimState.Idle);
        }

        // =========================================================================
        // Emotional Reactions
        // =========================================================================

        public void AdjustMorale(float delta)
        {
            Morale = Mathf.Clamp(Morale + delta, 0f, 100f);
            RefreshMoraleUI();
        }

        public void PlayShockFlinch()
        {
            _flinchTimer = 0.95f;
            AdjustMorale(-10f);
            if (audioFeedback != null)
                audioFeedback.PlayRivalVoice(GetHeadPosition(), RivalReactionVoice.Shock, ActiveStage != null ? ActiveStage.voicePitch : 1f);
        }

        public void PlayCelebrate()
        {
            StopWalkBack();
            SetAnimState(RivalAnimState.Celebrating);
            AdjustMorale(12f);
            if (audioFeedback != null)
                audioFeedback.PlayRivalVoice(GetHeadPosition(), RivalReactionVoice.Celebrate, ActiveStage != null ? ActiveStage.voicePitch : 1f);
        }

        public void PlayDefeatReaction()
        {
            StopWalkBack();
            SetAnimState(RivalAnimState.Defeated);
            AdjustMorale(-15f);
            if (audioFeedback != null)
                audioFeedback.PlayRivalVoice(GetHeadPosition(), RivalReactionVoice.Defeat, ActiveStage != null ? ActiveStage.voicePitch : 1f);
        }

        private Vector3 GetHeadPosition() => headPivot != null ? headPivot.position : transform.position + Vector3.up * 1.6f;

        // =========================================================================
        // AI Throw Execution
        // =========================================================================

        public IEnumerator ExecuteThrowRoutine(PetanqueBall ball, bool isJack = false)
        {
            if (ball == null || gameManager == null) yield break;
            StopWalkBack();

            // 1. Walk to throwing position
            if (throwCirclePoint != null)
                yield return WalkToPoint(throwCirclePoint.position, gameManager.CourtForward, 4.0f);

            // 2. Hold boule/jack in hand
            if (handSocket != null) ball.AttachToHand(handSocket, Vector3.zero);
            else ball.PlaceKinematic(transform.position + Vector3.up * 1.0f, Quaternion.identity);

            // 3. Decide tactical plan (Jack throw OR Point vs Shoot vs Boss Power Boule)
            ShotPlan plan = isJack ? PlanJackThrow() : DecideShot();
            gameManager.ShowStatusMessage(ActiveStage.rivalName + " - " + plan.callout, 2.2f);
            _lookTargetPos = plan.aimPoint;
            _hasLookTarget = true;

            if (plan.usePowerBoule)
            {
                ball.SetPowerBoule(true);
                SetBossAura(true);
                if (audioFeedback != null)
                {
                    audioFeedback.PlayPowerCharge(transform.position + Vector3.up);
                    audioFeedback.PlayRivalVoice(GetHeadPosition(), RivalReactionVoice.Taunt, ActiveStage.voicePitch);
                }
            }

            // 4. Aim phase
            SetAnimState(RivalAnimState.Aiming);
            float aimDuration = plan.usePowerBoule ? 1.25f : 0.72f;
            float t = 0f;
            while (t < aimDuration)
            {
                t += Time.deltaTime;
                FacePoint(plan.aimPoint, 8f);
                yield return null;
            }

            // 5. Wind-up & underhand release
            SetAnimState(RivalAnimState.Throwing);
            if (audioFeedback != null)
                audioFeedback.PlayRivalVoice(GetHeadPosition(), RivalReactionVoice.ThrowEffort, ActiveStage.voicePitch);

            const float windUpDur = 0.42f;
            const float swingDur = 0.26f;
            t = 0f;
            while (t < windUpDur)
            {
                t += Time.deltaTime;
                _throwArmAngle = Mathf.Lerp(0f, 60f, Mathf.SmoothStep(0f, 1f, t / windUpDur));
                yield return null;
            }

            bool released = false;
            t = 0f;
            while (t < swingDur)
            {
                t += Time.deltaTime;
                _throwArmAngle = Mathf.Lerp(60f, -100f, t / swingDur);
                if (!released && _throwArmAngle <= -35f)
                {
                    released = true;
                    LaunchPlannedShot(ball, plan);
                }
                yield return null;
            }
            if (!released) LaunchPlannedShot(ball, plan);

            // 6. Follow-through & walk back to side
            yield return new WaitForSeconds(0.32f);
            _throwArmAngle = 0f;
            SetBossAura(false);
            SetAnimState(RivalAnimState.Idle);
            _hasLookTarget = false;

            if (idleStandPoint != null && isActiveAndEnabled)
                _walkBackRoutine = StartCoroutine(WalkToPoint(idleStandPoint.position, idleStandPoint.forward, 4.5f));
        }

        private struct ShotPlan
        {
            public bool isJack;
            public bool isShooting;
            public bool usePowerBoule;
            public Vector3 aimPoint;
            public float elevationDeg;
            public string callout;
        }

        private ShotPlan PlanJackThrow()
        {
            float dist = UnityEngine.Random.Range(6.6f, 9.3f);
            float side = UnityEngine.Random.Range(-1.05f, 1.05f);
            Vector3 target = gameManager.PlayerCirclePosition + gameManager.CourtForward * dist + Vector3.right * side;
            target.y = 0.02f;
            return new ShotPlan
            {
                isJack = true,
                isShooting = false,
                usePowerBoule = false,
                aimPoint = target - gameManager.CourtForward * 0.65f,
                elevationDeg = 48f,
                callout = "Throws the Jack!"
            };
        }

        private ShotPlan DecideShot()
        {
            Vector3 jackPos = gameManager.JackBall != null
                ? gameManager.JackBall.transform.position
                : gameManager.PlayerCirclePosition + gameManager.CourtForward * 8f;

            PetanqueBall playerClosest = gameManager.GetClosestBallToJack(PetanqueTeam.Player, out float playerDist);
            bool shoot = false;
            bool usePower = false;

            switch (ActiveStage.archetype)
            {
                case RivalArchetype.Pointer:
                    shoot = false;
                    break;

                case RivalArchetype.Shooter:
                    shoot = playerClosest != null && playerDist < 0.85f && UnityEngine.Random.value < 0.55f;
                    break;
            }

            Vector3 releaseOrigin = handSocket != null ? handSocket.position : transform.position + Vector3.up;
            var plan = new ShotPlan();

            if (shoot && playerClosest != null)
            {
                plan.isShooting = true;
                plan.usePowerBoule = usePower;
                if (usePower) _powerBoulesRemaining--;
                plan.aimPoint = playerClosest.transform.position;
                plan.aimPoint.y = Mathf.Max(plan.aimPoint.y, playerClosest.radius);
                plan.elevationDeg = ActiveStage.shootingAngleDeg;
                plan.callout = usePower ? "POWER BOULE STRIKE!!" : "SHOOTS your boule!";
            }
            else
            {
                Vector3 toJack = PetanqueCompat.Flat(jackPos - releaseOrigin);
                if (toJack.sqrMagnitude < 1e-4f) toJack = gameManager.CourtForward;
                toJack.Normalize();

                Vector3 desiredStop = jackPos - toJack * UnityEngine.Random.Range(0.18f, 0.55f);
                plan.isShooting = false;
                plan.usePowerBoule = false;
                plan.aimPoint = desiredStop - toJack * pointingRollOffset;
                plan.aimPoint.y = 0.01f;
                plan.elevationDeg = ActiveStage.pointingAngleDeg;
                plan.callout = "Points near the jack";
            }

            return plan;
        }

        private void LaunchPlannedShot(PetanqueBall ball, ShotPlan plan)
        {
            if (ball == null) return;
            Vector3 origin = ball.transform.position;
            float g = Physics.gravity.magnitude;
            float angle = plan.elevationDeg;
            bool solved = PetanqueCompat.SolveBallisticVelocity(origin, plan.aimPoint, angle, g, out Vector3 vel);

            for (int i = 0; !solved && i < 8; i++)
            {
                angle += 5.5f;
                solved = PetanqueCompat.SolveBallisticVelocity(origin, plan.aimPoint, angle, g, out vel);
            }

            if (!solved)
                vel = (PetanqueCompat.Flat(plan.aimPoint - origin).normalized + Vector3.up * 0.65f).normalized * 6.5f;

            // Apply realistic stage accuracy error + morale stress (keep jack throws steadier so the end starts cleanly)
            float moraleFactor = 1f + (1f - Morale / 100f) * 0.5f;
            float jackDamp = plan.isJack ? 0.35f : 1f;
            float errScale = difficultyErrorScale * moraleFactor * jackDamp;
            float yawErr = PetanqueCompat.NextGaussian() * ActiveStage.aimSpreadDeg * errScale;
            float speedErr = 1f + PetanqueCompat.NextGaussian() * ActiveStage.speedSpreadPct * errScale;

            vel = Quaternion.AngleAxis(yawErr, Vector3.up) * vel * speedErr;
            if (plan.usePowerBoule) vel *= powerBouleSpeedBoost;

            Vector3 flat = PetanqueCompat.Flat(vel);
            Vector3 backspin = !plan.isShooting && flat.sqrMagnitude > 1e-4f
                ? -Vector3.Cross(Vector3.up, flat.normalized) * 16f
                : Vector3.zero;

            ball.Launch(vel, backspin, PetanqueTeam.Enemy, plan.isShooting ? ThrowMode.Shooting : ThrowMode.Pointing);
        }

        // =========================================================================
        // Locomotion & Procedural Animation
        // =========================================================================

        private IEnumerator WalkToPoint(Vector3 destination, Vector3 faceDir, float maxSeconds)
        {
            SetAnimState(RivalAnimState.Walking);
            destination.y = transform.position.y;
            float speed = ActiveStage != null ? Mathf.Max(0.4f, ActiveStage.moveSpeed) : 1.8f;
            float elapsed = 0f;

            while (elapsed < maxSeconds)
            {
                Vector3 to = destination - transform.position;
                to.y = 0f;
                if (to.magnitude < 0.05f) break;

                transform.position += Vector3.ClampMagnitude(to, speed * Time.deltaTime);
                transform.rotation = Quaternion.Slerp(
                    transform.rotation,
                    Quaternion.LookRotation(to.normalized, Vector3.up),
                    Time.deltaTime * 10f);

                elapsed += Time.deltaTime;
                yield return null;
            }

            transform.position = destination;
            Vector3 flatFace = PetanqueCompat.Flat(faceDir);
            if (flatFace.sqrMagnitude > 1e-4f)
                transform.rotation = Quaternion.LookRotation(flatFace.normalized, Vector3.up);

            if (_animState == RivalAnimState.Walking)
                SetAnimState(RivalAnimState.Idle);
            _walkBackRoutine = null;
        }

        private void StopWalkBack()
        {
            if (_walkBackRoutine != null)
            {
                StopCoroutine(_walkBackRoutine);
                _walkBackRoutine = null;
            }
        }

        private void FacePoint(Vector3 worldPos, float turnSpeed)
        {
            Vector3 dir = PetanqueCompat.Flat(worldPos - transform.position);
            if (dir.sqrMagnitude < 1e-4f) return;
            transform.rotation = Quaternion.Slerp(
                transform.rotation,
                Quaternion.LookRotation(dir.normalized, Vector3.up),
                Time.deltaTime * turnSpeed);
        }

        private void SetAnimState(RivalAnimState next)
        {
            _animState = next;
            _stateElapsed = 0f;
            if (next != RivalAnimState.Throwing) _throwArmAngle = 0f;
        }

        private void SetBossAura(bool on)
        {
            if (bossAuraParticles != null)
            {
                if (on) bossAuraParticles.Play(true);
                else bossAuraParticles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
            if (bossAuraLight != null) bossAuraLight.enabled = on;
        }

        private void LateUpdate()
        {
            float dt = Time.deltaTime;
            _stateElapsed += dt;
            if (_flinchTimer > 0f) _flinchTimer -= dt;

            float bob = 0f, torsoPitch = 0f, torsoRoll = 0f, headPitch = 0f;
            float lArm = 0f, rArm = 0f, lArmOut = 0f, rArmOut = 0f, lLeg = 0f, rLeg = 0f;
            float desiredCrouch = 0f;
            Vector3 mouthScale = new Vector3(0.1f, 0.022f, 0.03f);
            string moodLabel = "Ready";

            switch (_animState)
            {
                case RivalAnimState.Idle:
                    float breath = Mathf.Sin(Time.time * 2.1f);
                    bob = breath * 0.008f;
                    lArm = 5f + breath * 2f;
                    rArm = 5f - breath * 2f;
                    lArmOut = 6f; rArmOut = -6f;
                    moodLabel = Morale > 65f ? "Confident" : Morale > 35f ? "Focused" : "Rattled!";
                    break;

                case RivalAnimState.Walking:
                    _walkCycle += dt * (ActiveStage != null ? ActiveStage.moveSpeed : 1.8f) * 5.2f;
                    float s = Mathf.Sin(_walkCycle);
                    lLeg = s * 28f; rLeg = -s * 28f;
                    lArm = -s * 22f; rArm = s * 22f;
                    bob = Mathf.Abs(Mathf.Cos(_walkCycle)) * 0.04f;
                    torsoPitch = 4f;
                    moodLabel = "Stepping up";
                    break;

                case RivalAnimState.Aiming:
                    desiredCrouch = 0.12f;
                    torsoPitch = 16f;
                    headPitch = -12f;
                    rArm = -18f; lArm = -28f; lArmOut = 18f;
                    lLeg = -10f; rLeg = 12f;
                    moodLabel = "Aiming...";
                    break;

                case RivalAnimState.Throwing:
                    desiredCrouch = 0.1f;
                    torsoPitch = 12f + Mathf.Clamp(-_throwArmAngle * 0.08f, -6f, 8f);
                    rArm = _throwArmAngle;
                    lArm = -34f; lArmOut = 20f;
                    lLeg = -12f; rLeg = 14f;
                    moodLabel = "Throwing!";
                    break;

                case RivalAnimState.Celebrating:
                    bob = Mathf.Abs(Mathf.Sin(_stateElapsed * 7.5f)) * 0.26f;
                    lArm = -165f + Mathf.Sin(_stateElapsed * 14f) * 12f;
                    rArm = -165f - Mathf.Sin(_stateElapsed * 14f) * 12f;
                    lArmOut = 16f; rArmOut = -16f;
                    mouthScale = new Vector3(0.14f, 0.05f, 0.03f);
                    moodLabel = "YES!!";
                    if (_stateElapsed > 2.2f) SetAnimState(RivalAnimState.Idle);
                    break;

                case RivalAnimState.Defeated:
                    torsoPitch = 26f;
                    headPitch = 22f;
                    desiredCrouch = 0.08f;
                    mouthScale = new Vector3(0.08f, 0.014f, 0.03f);
                    moodLabel = "Oh no...";
                    if (_stateElapsed > 2.2f) SetAnimState(RivalAnimState.Idle);
                    break;
            }

            if (_flinchTimer > 0f)
            {
                float k = Mathf.Clamp01(_flinchTimer / 0.95f);
                torsoPitch = Mathf.Lerp(torsoPitch, -18f, k);
                torsoRoll = Mathf.Sin(Time.time * 52f) * 7f * k;
                if (_animState != RivalAnimState.Throwing)
                {
                    lArm = Mathf.Lerp(lArm, -125f, k);
                    rArm = Mathf.Lerp(rArm, -125f, k);
                }
                mouthScale = Vector3.Lerp(mouthScale, new Vector3(0.06f, 0.07f, 0.03f), k);
                moodLabel = "SHOCKED!";
            }

            _crouchAmount = Mathf.Lerp(_crouchAmount, desiredCrouch, dt * 8f);

            if (bodyRoot != null)
            {
                Vector3 jitter = _flinchTimer > 0f ? UnityEngine.Random.insideUnitSphere * (0.02f * Mathf.Clamp01(_flinchTimer)) : Vector3.zero;
                jitter.y = 0f;
                bodyRoot.localPosition = new Vector3(0f, bob - _crouchAmount, 0f) + jitter;
            }
            if (torsoPivot != null) torsoPivot.localRotation = Quaternion.Euler(torsoPitch, 0f, torsoRoll);
            if (headPivot != null)
            {
                Quaternion targetRot = Quaternion.Euler(headPitch, 0f, 0f);
                if (_hasLookTarget && torsoPivot != null && _flinchTimer <= 0f)
                {
                    Vector3 lookDir = _lookTargetPos - headPivot.position;
                    if (lookDir.sqrMagnitude > 1e-4f)
                    {
                        Quaternion worldLook = Quaternion.LookRotation(lookDir.normalized, Vector3.up);
                        targetRot = Quaternion.Slerp(targetRot, Quaternion.Inverse(torsoPivot.rotation) * worldLook, 0.6f);
                    }
                }
                headPivot.localRotation = Quaternion.Slerp(headPivot.localRotation, targetRot, dt * 10f);
            }
            if (leftArmPivot != null) leftArmPivot.localRotation = Quaternion.Euler(lArm, 0f, -lArmOut);
            if (rightArmPivot != null) rightArmPivot.localRotation = Quaternion.Euler(rArm, 0f, -rArmOut);
            if (leftLegPivot != null) leftLegPivot.localRotation = Quaternion.Euler(lLeg, 0f, 0f);
            if (rightLegPivot != null) rightLegPivot.localRotation = Quaternion.Euler(rLeg, 0f, 0f);
            if (mouthMesh != null) mouthMesh.localScale = Vector3.Lerp(mouthMesh.localScale, mouthScale, dt * 12f);
            if (rivalMoodText != null) rivalMoodText.text = moodLabel + " | Morale " + Mathf.RoundToInt(Morale) + "%";

            // Billboard World-Space gauge toward player camera
            if (gaugeRoot != null)
            {
                Camera cam = viewCamera != null && viewCamera.isActiveAndEnabled ? viewCamera : Camera.main;
                if (cam != null)
                {
                    Vector3 away = gaugeRoot.position - cam.transform.position;
                    away.y = 0f;
                    if (away.sqrMagnitude > 1e-4f)
                        gaugeRoot.rotation = Quaternion.LookRotation(away.normalized, Vector3.up);
                }
            }
        }

        private void RefreshMoraleUI()
        {
            float ratio = Mathf.Clamp01(Morale / 100f);
            if (moraleFillRect != null)
                moraleFillRect.localScale = new Vector3(ratio, 1f, 1f);
            if (moraleFillImage != null)
                moraleFillImage.color = Color.Lerp(new Color(0.92f, 0.22f, 0.16f), new Color(0.24f, 0.88f, 0.34f), ratio);
        }
    }
}
