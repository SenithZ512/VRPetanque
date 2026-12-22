using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using XRInputDevice = UnityEngine.XR.InputDevice;
using XRCommonUsages = UnityEngine.XR.CommonUsages;
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
using UnityEngine.InputSystem;
#endif

namespace VRPetanque
{
    /// <summary>
    /// Unified VR (OpenXR / Meta Quest) + Desktop Fallback throwing & comfort rig.
    ///
    /// VR Mode (UnityEngine.XR.InputDevices):
    /// - Grip / Trigger: Grab & release boule with 6-frame Rolling Average Velocity tracking.
    /// - A / X: Summon active boule directly into hand.
    /// - B / Y: Toggle Pointing / Shooting mode.
    /// - Left Thumbstick Forward: Arc Teleport (VR Comfort) to inspect distances.
    /// - Right Thumbstick Left/Right: Snap Turn (VR Comfort).
    /// - Public OnXRGrab / OnXRRelease hooks ready for XRGrabInteractable events.
    ///
    /// Desktop Fallback Mode (automatic when no VR headset is active):
    /// - Hold LMB: Charge power with live Trajectory LineRenderer; release to throw.
    /// - Hold RMB: Look around.
    /// - A / D: Strafe inside the throwing circle.
    /// - Q / Tab: Toggle Pointing / Shooting mode.
    /// - Scroll Wheel: Adjust loft angle.
    /// - Space: Overview camera near the jack.
    /// - R: Restart current stage.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class VRBouleThrower : MonoBehaviour
    {
        public enum HandSide
        {
            None = 0,
            Left = 1,
            Right = 2
        }

        [Header("Rig Hierarchy (auto-wired)")]
        public Transform cameraOffset;
        public Transform headTransform;
        public Camera headCamera;
        public Transform leftHandTransform;
        public Transform rightHandTransform;
        public GameObject leftHandVisual;
        public GameObject rightHandVisual;
        public Transform ballPedestalPoint;

        [Header("Visual Guides (Sprites/Default LineRenderers)")]
        public LineRenderer trajectoryLine;
        public Transform landingRing;
        public LineRenderer teleportLine;
        public Transform teleportReticle;

        [Header("World-Space HUD (VR-safe, never Overlay)")]
        public GameObject desktopHudCanvas;
        public Text desktopHudText;
        public RectTransform desktopPowerBarFill;
        public GameObject wristHudCanvas;
        public Text wristHudText;

        [Header("Game Links")]
        public PetanqueGameManager gameManager;
        public PetanqueAudioFeedback audioFeedback;

        [Header("VR Throwing & Velocity Tracking")]
        [Range(4, 10)] public int velocitySampleFrames = 6;
        public float throwVelocityMultiplier = 1.15f;
        public float shootingBoostMultiplier = 1.08f;
        public float pointingBackspin = 18f;
        [Tooltip("Direct proximity grab distance (meters).")]
        public float grabDistance = 0.65f;
        [Tooltip("Allow magnetic grab when squeezing Grip/Trigger within 1.6m of the waiting boule.")]
        public bool allowEasyMagneticGrab = true;
        public float magneticGrabDistance = 1.65f;
        [Tooltip("Keep the waiting boule floating comfortably at waist height relative to your head.")]
        public bool followHeadWaistHolster = true;
        public float gripPressThreshold = 0.35f;
        public float gripReleaseThreshold = 0.20f;
        public float minThrowSpeed = 0.45f;
        public Vector3 handHoldOffset = new Vector3(0f, -0.02f, 0.05f);

        [Header("VR Comfort (Teleport & Snap Turn)")]
        public bool enableTeleport = true;
        public bool enableSnapTurn = true;
        public float snapTurnDegrees = 45f;
        public float deviceModeEyeHeight = 1.6f;
        public Vector2 teleportBoundsMin = new Vector2(-3.5f, -1.5f);
        public Vector2 teleportBoundsMax = new Vector2(3.5f, 16.0f);

        [Header("Desktop Fallback Tuning")]
        public float desktopEyeHeight = 1.62f;
        public float lookSensitivity = 1.0f;
        public float circleStrafeLimit = 0.24f;
        public float circleStrafeSpeed = 0.65f;
        public float chargeCycleSeconds = 1.35f;
        public float pointingElevationDeg = 46f;
        public float shootingElevationDeg = 13f;
        public Vector2 pointingSpeedRange = new Vector2(3.2f, 10.6f);
        public Vector2 shootingSpeedRange = new Vector2(6.2f, 14.2f);
        public Vector3 desktopHandOffset = new Vector3(0.22f, -0.28f, 0.52f);

        public ThrowMode CurrentThrowMode { get; private set; } = ThrowMode.Pointing;
        public bool IsHoldingBall => _heldBall != null;
        public bool IsXRActive => _xrActive;

        private bool _xrActive;
        private bool _modeInitialized;
        private bool _originConfigured;
        private float _originRecheckTimer;

        private PetanqueBall _activeTurnBall;
        private PetanqueBall _heldBall;
        private HandSide _heldHand = HandSide.None;

        // Rolling average velocity buffers
        private Vector3[] _leftPosBuf, _rightPosBuf;
        private Quaternion[] _leftRotBuf, _rightRotBuf;
        private float[] _leftTimeBuf, _rightTimeBuf;
        private int _leftHead, _rightHead, _leftCount, _rightCount;

        // VR button edge states
        private bool _lGrabLatch, _rGrabLatch;
        private bool _lHoverLatch, _rHoverLatch;
        private bool _lPrimaryLatch, _rPrimaryLatch;
        private bool _lSecondaryLatch, _rSecondaryLatch;
        private bool _stickClickLatch;
        private bool _menuLatch;
        private BallSpecialType _armedSpecial = BallSpecialType.None;

        // VR comfort state
        private bool _snapTurnLatch;
        private bool _teleportAiming;
        private bool _teleportValid;
        private Vector3 _teleportDestination;
        private readonly Vector3[] _teleportArc = new Vector3[44];
        private static readonly List<XRInputSubsystem> _xrSubsystems = new List<XRInputSubsystem>();

        // Desktop state
        private float _yaw;
        private float _pitch = 7f;
        private float _strafeOffset;
        private float _loftAdjustment;
        private bool _isCharging;
        private float _chargeStartTime;
        private float _currentCharge;
        private readonly Vector3[] _trajArc = new Vector3[60];

        private void Awake()
        {
            AllocateVelocityBuffers();
        }

        private void OnEnable()
        {
            Application.onBeforeRender += OnBeforeRenderUpdate;
        }

        private void OnDisable()
        {
            Application.onBeforeRender -= OnBeforeRenderUpdate;
        }

        private void Start()
        {
            SetTrajectoryVisible(false);
            SetTeleportVisible(false);

            if (trajectoryLine != null && trajectoryLine.sharedMaterial == null)
                trajectoryLine.sharedMaterial = PetanqueCompat.CreateLineMaterial("TrajectoryLineMat", Color.white);
            if (teleportLine != null && teleportLine.sharedMaterial == null)
                teleportLine.sharedMaterial = PetanqueCompat.CreateLineMaterial("TeleportLineMat", Color.cyan);
        }

        private void AllocateVelocityBuffers()
        {
            int cap = Mathf.Clamp(velocitySampleFrames, 4, 10) + 1;
            _leftPosBuf = new Vector3[cap];
            _rightPosBuf = new Vector3[cap];
            _leftRotBuf = new Quaternion[cap];
            _rightRotBuf = new Quaternion[cap];
            _leftTimeBuf = new float[cap];
            _rightTimeBuf = new float[cap];
            _leftHead = _rightHead = _leftCount = _rightCount = 0;
        }

        private void OnBeforeRenderUpdate()
        {
            if (_xrActive) UpdateXRDevicePoses();
        }

        private void Update()
        {
            bool xrNow = XRSettings.isDeviceActive;
            if (!_modeInitialized || xrNow != _xrActive)
            {
                SwitchMode(xrNow);
            }

            if (_xrActive)
                UpdateVRMode();
            else
                UpdateDesktopMode();

            UpdateWorldSpaceHud();
        }

        private void SwitchMode(bool useXR)
        {
            _modeInitialized = true;
            _xrActive = useXR;
            _originConfigured = false;
            _isCharging = false;
            _teleportAiming = false;

            if (_heldBall != null)
            {
                ReturnBallToPedestal(_heldBall);
                _heldBall = null;
                _heldHand = HandSide.None;
            }

            SetTrajectoryVisible(false);
            SetTeleportVisible(false);

            if (leftHandVisual != null) leftHandVisual.SetActive(useXR);
            if (rightHandVisual != null) rightHandVisual.SetActive(useXR);
            if (desktopHudCanvas != null) desktopHudCanvas.SetActive(!useXR);
            if (wristHudCanvas != null) wristHudCanvas.SetActive(useXR);

            if (!useXR && cameraOffset != null)
                cameraOffset.localPosition = Vector3.zero;

            if (_activeTurnBall != null)
                PresentTurnBall();
        }

        // =========================================================================
        // Turn Interface (called by PetanqueGameManager)
        // =========================================================================

        public void BeginPlayerTurn(PetanqueBall ball)
        {
            _activeTurnBall = ball;
            _armedSpecial = BallSpecialType.None;
            if (ball == null) return;

            if (_xrActive && gameManager != null)
            {
                Vector3 circle = gameManager.PlayerCirclePosition;
                if (GetHeadFlatDistanceTo(circle) > 0.85f)
                    ReturnRigToCircle(circle, gameManager.CourtForward);
            }

            PresentTurnBall();
            SendHapticPulse(0.22f, 0.05f);
        }

        public void ClearPlayerTurn()
        {
            _activeTurnBall = null;
            _heldBall = null;
            _heldHand = HandSide.None;
            _armedSpecial = BallSpecialType.None;
            _isCharging = false;
            SetTrajectoryVisible(false);
        }

        private void PresentTurnBall()
        {
            if (_activeTurnBall == null) return;
            if (!_xrActive)
            {
                if (rightHandTransform != null)
                {
                    _activeTurnBall.AttachToHand(rightHandTransform, Vector3.zero);
                    _heldBall = _activeTurnBall;
                    _heldHand = HandSide.Right;
                }
            }
            else
            {
                Vector3 pos = ballPedestalPoint != null
                    ? ballPedestalPoint.position
                    : transform.position + new Vector3(0.35f, 1.0f, 0.35f);
                _activeTurnBall.PlaceKinematic(pos, Quaternion.identity);
            }
        }

        private void ReturnBallToPedestal(PetanqueBall ball)
        {
            if (ball == null) return;
            if (!_xrActive)
            {
                ball.DetachFromHand();
                return;
            }
            Vector3 pos = ballPedestalPoint != null
                ? ballPedestalPoint.position
                : transform.position + new Vector3(0.35f, 1.0f, 0.35f);
            ball.PlaceKinematic(pos, Quaternion.identity);
        }

        // =========================================================================
        // Public XRGrabInteractable Hooks
        // =========================================================================

        /// <summary>
        /// Public hook for XRGrabInteractable SelectEntered (or internal VR grab).
        /// </summary>
        public void OnXRGrab(PetanqueBall ball, HandSide side)
        {
            if (ball == null || side == HandSide.None) return;
            if (_activeTurnBall != null && ball != _activeTurnBall) return;

            Transform hand = side == HandSide.Left ? leftHandTransform : rightHandTransform;
            if (hand == null) return;

            ball.AttachToHand(hand, handHoldOffset);
            _heldBall = ball;
            _heldHand = side;
            ResetVelocityBuffers();

            SendHandHaptic(side, 0.38f, 0.06f);
            if (audioFeedback != null) audioFeedback.PlayUiClick(hand.position);
        }

        /// <summary>
        /// Parameterless overload for easy UnityEvent binding in XRGrabInteractable.
        /// </summary>
        public void OnXRGrab()
        {
            if (_activeTurnBall != null)
                OnXRGrab(_activeTurnBall, HandSide.Right);
        }

        /// <summary>
        /// Public hook for XRGrabInteractable SelectExited (or internal VR release).
        /// </summary>
        public void OnXRRelease()
        {
            if (_heldBall != null && _heldHand != HandSide.None)
                ReleaseVRBall(_heldHand);
        }

        // =========================================================================
        // VR Mode (OpenXR / Meta Quest)
        // =========================================================================

        private void UpdateVRMode()
        {
            _originRecheckTimer -= Time.unscaledDeltaTime;
            if (!_originConfigured || _originRecheckTimer <= 0f)
            {
                ConfigureTrackingOrigin();
                _originRecheckTimer = 3f;
            }

            UpdateXRDevicePoses();

            SampleHandPose(leftHandTransform, _leftPosBuf, _leftRotBuf, _leftTimeBuf, ref _leftHead, ref _leftCount);
            SampleHandPose(rightHandTransform, _rightPosBuf, _rightRotBuf, _rightTimeBuf, ref _rightHead, ref _rightCount);

            XRInputDevice leftDev = InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);
            XRInputDevice rightDev = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);

            PollVRHand(HandSide.Left, leftDev, ref _lGrabLatch, ref _lPrimaryLatch, ref _lSecondaryLatch);
            PollVRHand(HandSide.Right, rightDev, ref _rGrabLatch, ref _rPrimaryLatch, ref _rSecondaryLatch);

            bool menuPressed = ReadXRBool(leftDev, XRCommonUsages.menuButton) || ReadXRBool(rightDev, XRCommonUsages.menuButton);
            if (menuPressed && !_menuLatch && gameManager != null)
                gameManager.RestartCurrentStage();
            _menuLatch = menuPressed;

            bool stickClick = ReadXRBool(leftDev, XRCommonUsages.primary2DAxisClick) || ReadXRBool(rightDev, XRCommonUsages.primary2DAxisClick);
            if (stickClick && !_stickClickLatch)
                TryActivateOrCycleSpecial();
            _stickClickLatch = stickClick;

            if (enableSnapTurn) UpdateSnapTurn(rightDev);
            if (enableTeleport) UpdateTeleport(leftDev);

            // Keep waiting boule floating comfortably at waist height right in front-right of player
            if (_activeTurnBall != null && _heldBall == null && !_activeTurnBall.IsThrown)
            {
                UpdateWaistHolsterPosition();
                Vector3 targetPos = ballPedestalPoint != null
                    ? ballPedestalPoint.position
                    : transform.position + new Vector3(0.28f, 1.0f, 0.32f);
                if (Vector3.Distance(_activeTurnBall.transform.position, targetPos) > 0.01f)
                    _activeTurnBall.PlaceKinematic(targetPos, Quaternion.identity);

                // Subtle hover pulse & haptic tick when hand enters grab range
                UpdateHandHoverFeedback(HandSide.Left, leftHandTransform, ref _lHoverLatch);
                UpdateHandHoverFeedback(HandSide.Right, rightHandTransform, ref _rHoverLatch);
            }
        }

        private void UpdateWaistHolsterPosition()
        {
            if (!followHeadWaistHolster || headTransform == null || ballPedestalPoint == null) return;
            Vector3 fwd = PetanqueCompat.Flat(headTransform.forward);
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            float waistY = Mathf.Clamp(headTransform.position.y - 0.52f, 0.72f, 1.25f);
            Vector3 desired = headTransform.position + fwd * 0.34f + right * 0.24f;
            desired.y = waistY;
            ballPedestalPoint.position = Vector3.Lerp(ballPedestalPoint.position, desired, Time.deltaTime * 6f);
        }

        private void UpdateHandHoverFeedback(HandSide side, Transform hand, ref bool hoverLatch)
        {
            if (hand == null || _activeTurnBall == null) return;
            bool inRange = Vector3.Distance(hand.position, _activeTurnBall.transform.position) <= grabDistance;
            if (inRange && !hoverLatch)
                SendHandHaptic(side, 0.14f, 0.03f);
            hoverLatch = inRange;
        }

        private void ConfigureTrackingOrigin()
        {
            _originConfigured = true;
            bool floorActive = false;
            _xrSubsystems.Clear();
            SubsystemManager.GetSubsystems(_xrSubsystems);
            for (int i = 0; i < _xrSubsystems.Count; i++)
            {
                var sub = _xrSubsystems[i];
                if (sub == null || !sub.running) continue;
                if (sub.GetTrackingOriginMode() == TrackingOriginModeFlags.Floor)
                {
                    floorActive = true;
                    continue;
                }
                if ((sub.GetSupportedTrackingOriginModes() & TrackingOriginModeFlags.Floor) != 0)
                {
                    if (sub.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor))
                        floorActive = true;
                }
            }
            if (cameraOffset != null)
                cameraOffset.localPosition = new Vector3(0f, floorActive ? 0f : deviceModeEyeHeight, 0f);
        }

        private void UpdateXRDevicePoses()
        {
            if (headTransform != null)
            {
                XRInputDevice hmd = InputDevices.GetDeviceAtXRNode(XRNode.CenterEye);
                if (!hmd.isValid) hmd = InputDevices.GetDeviceAtXRNode(XRNode.Head);
                ApplyXRPose(hmd, headTransform, true);
            }
            if (leftHandTransform != null)
                ApplyXRPose(InputDevices.GetDeviceAtXRNode(XRNode.LeftHand), leftHandTransform, false);
            if (rightHandTransform != null)
                ApplyXRPose(InputDevices.GetDeviceAtXRNode(XRNode.RightHand), rightHandTransform, false);
        }

        private static void ApplyXRPose(XRInputDevice device, Transform target, bool isHead)
        {
            if (!device.isValid || target == null) return;
            Vector3 pos = Vector3.zero;
            Quaternion rot = Quaternion.identity;
            bool hasPos = isHead && device.TryGetFeatureValue(XRCommonUsages.centerEyePosition, out pos);
            if (!hasPos) hasPos = device.TryGetFeatureValue(XRCommonUsages.devicePosition, out pos);
            bool hasRot = isHead && device.TryGetFeatureValue(XRCommonUsages.centerEyeRotation, out rot);
            if (!hasRot) hasRot = device.TryGetFeatureValue(XRCommonUsages.deviceRotation, out rot);

            if (hasPos) target.localPosition = pos;
            if (hasRot) target.localRotation = rot;
        }

        private void PollVRHand(HandSide side, XRInputDevice dev, ref bool grabLatch, ref bool primLatch, ref bool secLatch)
        {
            if (!dev.isValid) return;

            float gripVal = Mathf.Max(ReadXRFloat(dev, XRCommonUsages.grip), ReadXRFloat(dev, XRCommonUsages.trigger));
            bool gripBtn = ReadXRBool(dev, XRCommonUsages.gripButton) || ReadXRBool(dev, XRCommonUsages.triggerButton);
            bool pressed = gripVal > gripPressThreshold || gripBtn;
            bool released = gripVal < gripReleaseThreshold && !gripBtn;

            if (!grabLatch && pressed)
            {
                grabLatch = true;
                TryGrabVR(side, false);
            }
            else if (grabLatch && released)
            {
                grabLatch = false;
                if (_heldBall != null && _heldHand == side)
                    ReleaseVRBall(side);
            }

            bool primary = ReadXRBool(dev, XRCommonUsages.primaryButton);
            if (primary && !primLatch) TryGrabVR(side, true);
            primLatch = primary;

            bool secondary = ReadXRBool(dev, XRCommonUsages.secondaryButton);
            if (secondary && !secLatch) ToggleThrowMode();
            secLatch = secondary;
        }

        private void TryGrabVR(HandSide side, bool summon)
        {
            if (_heldBall != null || _activeTurnBall == null || _activeTurnBall.IsThrown) return;
            Transform hand = side == HandSide.Left ? leftHandTransform : rightHandTransform;
            if (hand == null) return;

            float dist = Vector3.Distance(hand.position, _activeTurnBall.transform.position);
            float maxDist = allowEasyMagneticGrab ? Mathf.Max(grabDistance, magneticGrabDistance) : grabDistance;
            if (!summon && dist > maxDist)
                return;

            OnXRGrab(_activeTurnBall, side);
        }

        private void ReleaseVRBall(HandSide side)
        {
            PetanqueBall ball = _heldBall;
            if (ball == null) return;

            ComputeRollingHandVelocity(side, out Vector3 linearVel, out Vector3 angularVel);
            linearVel *= throwVelocityMultiplier;
            if (CurrentThrowMode == ThrowMode.Shooting)
                linearVel *= shootingBoostMultiplier;

            _heldBall = null;
            _heldHand = HandSide.None;

            if (linearVel.magnitude < minThrowSpeed)
            {
                ReturnBallToPedestal(ball);
                if (gameManager != null) gameManager.ShowStatusMessage("Too gentle! Swing to throw.", 1.8f);
                return;
            }

            Vector3 flatDir = PetanqueCompat.Flat(linearVel);
            if (CurrentThrowMode == ThrowMode.Pointing && flatDir.sqrMagnitude > 1e-4f)
                angularVel += -Vector3.Cross(Vector3.up, flatDir.normalized) * pointingBackspin;

            CommitPlayerThrow(ball, linearVel, angularVel);
            SendHandHaptic(side, 0.65f, 0.08f);
        }

        private static void SampleHandPose(Transform hand, Vector3[] posBuf, Quaternion[] rotBuf, float[] timeBuf, ref int head, ref int count)
        {
            if (hand == null || posBuf == null || posBuf.Length == 0) return;
            head = (head + 1) % posBuf.Length;
            posBuf[head] = hand.position;
            rotBuf[head] = hand.rotation;
            timeBuf[head] = Time.unscaledTime;
            if (count < posBuf.Length) count++;
        }

        private void ComputeRollingHandVelocity(HandSide side, out Vector3 linearVel, out Vector3 angularVel)
        {
            linearVel = Vector3.zero;
            angularVel = Vector3.zero;

            bool isLeft = side == HandSide.Left;
            Vector3[] pBuf = isLeft ? _leftPosBuf : _rightPosBuf;
            Quaternion[] rBuf = isLeft ? _leftRotBuf : _rightRotBuf;
            float[] tBuf = isLeft ? _leftTimeBuf : _rightTimeBuf;
            int head = isLeft ? _leftHead : _rightHead;
            int count = isLeft ? _leftCount : _rightCount;

            if (pBuf == null || count < 2) return;

            int oldest = (head - (count - 1) + pBuf.Length) % pBuf.Length;
            float dt = tBuf[head] - tBuf[oldest];
            if (dt <= 0.0005f) return;

            linearVel = (pBuf[head] - pBuf[oldest]) / dt;

            Quaternion delta = rBuf[head] * Quaternion.Inverse(rBuf[oldest]);
            delta.ToAngleAxis(out float angleDeg, out Vector3 axis);
            if (angleDeg > 180f) angleDeg -= 360f;
            if (!float.IsNaN(axis.x) && axis.sqrMagnitude > 0.25f)
                angularVel = Vector3.ClampMagnitude(axis.normalized * (angleDeg * Mathf.Deg2Rad / dt), 40f);
        }

        private void ResetVelocityBuffers()
        {
            _leftCount = 0;
            _rightCount = 0;
        }

        // =========================================================================
        // VR Comfort: Snap Turn & Arc Teleport
        // =========================================================================

        private void UpdateSnapTurn(XRInputDevice rightDev)
        {
            if (IsHoldingBall || !rightDev.isValid) return;
            Vector2 stick = ReadXRStick(rightDev);
            if (!_snapTurnLatch && Mathf.Abs(stick.x) > 0.65f)
            {
                _snapTurnLatch = true;
                Vector3 pivot = headTransform != null ? headTransform.position : transform.position;
                transform.RotateAround(pivot, Vector3.up, Mathf.Sign(stick.x) * snapTurnDegrees);
                ResetVelocityBuffers();
            }
            else if (_snapTurnLatch && Mathf.Abs(stick.x) < 0.3f)
            {
                _snapTurnLatch = false;
            }
        }

        private void UpdateTeleport(XRInputDevice leftDev)
        {
            if (IsHoldingBall || !leftDev.isValid)
            {
                if (_teleportAiming)
                {
                    _teleportAiming = false;
                    SetTeleportVisible(false);
                }
                return;
            }

            Vector2 stick = ReadXRStick(leftDev);
            if (!_teleportAiming)
            {
                if (stick.y > 0.65f) _teleportAiming = true;
                else return;
            }

            if (stick.y > 0.3f)
            {
                Transform src = leftHandTransform != null ? leftHandTransform : headTransform;
                if (src == null) return;
                int pts = PetanqueCompat.SampleTrajectory(src.position, src.forward * 7.5f, 9.81f, 0f, _teleportArc, 0.045f);
                if (pts >= 2)
                {
                    Vector3 land = _teleportArc[pts - 1];
                    _teleportValid = land.y <= 0.08f;
                    land.x = Mathf.Clamp(land.x, teleportBoundsMin.x, teleportBoundsMax.x);
                    land.z = Mathf.Clamp(land.z, teleportBoundsMin.y, teleportBoundsMax.y);
                    land.y = 0f;
                    _teleportDestination = land;

                    if (teleportLine != null)
                    {
                        teleportLine.enabled = true;
                        teleportLine.positionCount = pts;
                        teleportLine.SetPositions(_teleportArc);
                        Color c = _teleportValid ? new Color(0.3f, 0.9f, 1f, 0.9f) : new Color(1f, 0.3f, 0.3f, 0.6f);
                        teleportLine.startColor = c;
                        teleportLine.endColor = c;
                    }
                    if (teleportReticle != null)
                    {
                        teleportReticle.gameObject.SetActive(_teleportValid);
                        teleportReticle.position = land + Vector3.up * 0.015f;
                    }
                }
            }
            else
            {
                _teleportAiming = false;
                SetTeleportVisible(false);
                if (_teleportValid)
                    TeleportHeadTo(_teleportDestination);
            }
        }

        private void SetTeleportVisible(bool visible)
        {
            if (teleportLine != null) teleportLine.enabled = visible;
            if (teleportReticle != null) teleportReticle.gameObject.SetActive(visible);
        }

        public void TeleportHeadTo(Vector3 worldPos)
        {
            Vector3 headPos = headTransform != null ? headTransform.position : transform.position;
            Vector3 shift = new Vector3(worldPos.x - headPos.x, 0f, worldPos.z - headPos.z);
            transform.position = new Vector3(transform.position.x + shift.x, worldPos.y, transform.position.z + shift.z);
            ResetVelocityBuffers();
        }

        public void ReturnRigToCircle(Vector3 circlePos, Vector3 courtForward)
        {
            if (headTransform != null)
            {
                Vector3 headFwd = PetanqueCompat.Flat(headTransform.forward);
                Vector3 targetFwd = PetanqueCompat.Flat(courtForward);
                if (headFwd.sqrMagnitude > 1e-4f && targetFwd.sqrMagnitude > 1e-4f)
                {
                    float angle = Vector3.SignedAngle(headFwd, targetFwd, Vector3.up);
                    transform.RotateAround(headTransform.position, Vector3.up, angle);
                }
            }
            TeleportHeadTo(circlePos);
        }

        private float GetHeadFlatDistanceTo(Vector3 target)
        {
            Vector3 p = headTransform != null ? headTransform.position : transform.position;
            return PetanqueCompat.FlatDistance(p, target);
        }

        // =========================================================================
        // Haptics
        // =========================================================================

        public void SendHapticPulse(float amplitude, float duration)
        {
            if (!_xrActive) return;
            if (_heldHand != HandSide.None)
            {
                SendHandHaptic(_heldHand, amplitude, duration);
                return;
            }
            SendHandHaptic(HandSide.Left, amplitude * 0.7f, duration);
            SendHandHaptic(HandSide.Right, amplitude, duration);
        }

        public void SendHandHaptic(HandSide side, float amplitude, float duration)
        {
            if (!_xrActive || side == HandSide.None) return;
            XRInputDevice dev = InputDevices.GetDeviceAtXRNode(side == HandSide.Left ? XRNode.LeftHand : XRNode.RightHand);
            if (!dev.isValid) return;
            if (dev.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
                dev.SendHapticImpulse(0u, Mathf.Clamp01(amplitude), Mathf.Max(0.01f, duration));
        }

        private static float ReadXRFloat(XRInputDevice dev, InputFeatureUsage<float> usage)
            => dev.isValid && dev.TryGetFeatureValue(usage, out float v) ? v : 0f;

        private static bool ReadXRBool(XRInputDevice dev, InputFeatureUsage<bool> usage)
            => dev.isValid && dev.TryGetFeatureValue(usage, out bool v) && v;

        private static Vector2 ReadXRStick(XRInputDevice dev)
            => dev.isValid && dev.TryGetFeatureValue(XRCommonUsages.primary2DAxis, out Vector2 v) ? v : Vector2.zero;

        // =========================================================================
        // Desktop Fallback Mode (New Input System & Legacy Input Manager safe)
        // =========================================================================

        private void UpdateDesktopMode()
        {
            if (headTransform == null) return;

            if (WasToggleModePressed()) ToggleThrowMode();
            if (WasSpecialPressed()) TryActivateOrCycleSpecial();
            if (WasRestartPressed() && gameManager != null) gameManager.RestartCurrentStage();

            if (IsRightMouseHeld())
            {
                Vector2 delta = ReadMouseDelta() * lookSensitivity;
                _yaw += delta.x;
                _pitch = Mathf.Clamp(_pitch - delta.y, -55f, 70f);
            }

            float strafeInput = 0f;
            if (IsMoveLeftHeld()) strafeInput -= 1f;
            if (IsMoveRightHeld()) strafeInput += 1f;
            _strafeOffset = Mathf.Clamp(_strafeOffset + strafeInput * circleStrafeSpeed * Time.deltaTime, -circleStrafeLimit, circleStrafeLimit);

            float scroll = ReadMouseScroll();
            if (Mathf.Abs(scroll) > 0.01f)
                _loftAdjustment = Mathf.Clamp(_loftAdjustment + Mathf.Sign(scroll) * 2f, -12f, 14f);

            if (gameManager != null)
            {
                transform.position = gameManager.PlayerCirclePosition;
                transform.rotation = Quaternion.LookRotation(gameManager.CourtForward, Vector3.up);
            }

            bool inspectJack = IsOverviewHeld() && gameManager != null && gameManager.JackBall != null
                            && gameManager.JackBall.gameObject.activeInHierarchy;
            if (inspectJack)
            {
                Vector3 jackPos = gameManager.JackBall.transform.position;
                Vector3 camTarget = jackPos - gameManager.CourtForward * 1.7f + Vector3.up * 2.15f;
                headTransform.position = Vector3.Lerp(headTransform.position, camTarget, Time.deltaTime * 6f);
                headTransform.rotation = Quaternion.Slerp(
                    headTransform.rotation,
                    Quaternion.LookRotation(jackPos - headTransform.position),
                    Time.deltaTime * 8f);
            }
            else
            {
                headTransform.localPosition = new Vector3(_strafeOffset, desktopEyeHeight, 0f);
                headTransform.localRotation = Quaternion.Euler(_pitch, _yaw, 0f);
            }

            if (rightHandTransform != null)
            {
                Quaternion yawOnly = Quaternion.Euler(0f, headTransform.eulerAngles.y, 0f);
                rightHandTransform.position = headTransform.position + yawOnly * desktopHandOffset;
                rightHandTransform.rotation = yawOnly;
            }

            if (_heldBall == null || inspectJack)
            {
                if (_isCharging && inspectJack)
                {
                    _isCharging = false;
                    SetTrajectoryVisible(false);
                }
                return;
            }

            if (WasLeftMousePressed())
            {
                _isCharging = true;
                _chargeStartTime = Time.time;
            }

            if (_isCharging)
            {
                _currentCharge = Mathf.PingPong((Time.time - _chargeStartTime) / Mathf.Max(0.25f, chargeCycleSeconds), 1f);
                Vector3 vel = ComputeDesktopVelocity(_currentCharge);
                UpdateTrajectoryPreview(_heldBall.transform.position, vel);

                if (WasLeftMouseReleased() || !IsLeftMouseHeld())
                {
                    _isCharging = false;
                    PetanqueBall ball = _heldBall;
                    _heldBall = null;
                    _heldHand = HandSide.None;

                    Vector3 flat = PetanqueCompat.Flat(vel);
                    Vector3 spin = CurrentThrowMode == ThrowMode.Pointing && flat.sqrMagnitude > 1e-4f
                        ? -Vector3.Cross(Vector3.up, flat.normalized) * pointingBackspin
                        : Vector3.zero;
                    CommitPlayerThrow(ball, vel, spin);
                }
            }
            else
            {
                _currentCharge = 0f;
                SetTrajectoryVisible(false);
            }
        }

        private Vector3 ComputeDesktopVelocity(float power01)
        {
            Vector3 fwd = PetanqueCompat.Flat(headTransform.forward);
            if (fwd.sqrMagnitude < 1e-4f)
                fwd = gameManager != null ? gameManager.CourtForward : Vector3.forward;
            fwd.Normalize();

            bool isPointing = CurrentThrowMode == ThrowMode.Pointing;
            float angle = Mathf.Clamp((isPointing ? pointingElevationDeg : shootingElevationDeg) + _loftAdjustment, 4f, 74f);
            Vector2 speedRange = isPointing ? pointingSpeedRange : shootingSpeedRange;
            float speed = Mathf.Lerp(speedRange.x, speedRange.y, power01);

            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            Vector3 dir = Quaternion.AngleAxis(-angle, right) * fwd;
            return dir.normalized * speed;
        }

        private void UpdateTrajectoryPreview(Vector3 origin, Vector3 velocity)
        {
            if (trajectoryLine == null) return;
            int pts = PetanqueCompat.SampleTrajectory(origin, velocity, Physics.gravity.magnitude, 0.02f, _trajArc, 0.032f);
            if (pts < 2)
            {
                SetTrajectoryVisible(false);
                return;
            }

            trajectoryLine.enabled = true;
            trajectoryLine.positionCount = pts;
            trajectoryLine.SetPositions(_trajArc);

            Color c = CurrentThrowMode == ThrowMode.Pointing
                ? new Color(0.32f, 0.88f, 1f, 0.92f)
                : new Color(1f, 0.42f, 0.18f, 0.92f);
            trajectoryLine.startColor = c;
            trajectoryLine.endColor = new Color(c.r, c.g, c.b, 0.2f);

            if (landingRing != null)
            {
                landingRing.gameObject.SetActive(true);
                landingRing.position = new Vector3(_trajArc[pts - 1].x, 0.015f, _trajArc[pts - 1].z);
            }
        }

        private void SetTrajectoryVisible(bool visible)
        {
            if (trajectoryLine != null) trajectoryLine.enabled = visible;
            if (landingRing != null) landingRing.gameObject.SetActive(visible);
        }

        // =========================================================================
        // Shared Actions & HUD
        // =========================================================================

        private void CommitPlayerThrow(PetanqueBall ball, Vector3 vel, Vector3 spin)
        {
            if (ball == null) return;
            if (_armedSpecial != BallSpecialType.None && gameManager != null)
            {
                gameManager.ConsumePlayerSpecial();
                ball.SetSpecialMode(_armedSpecial);
            }
            ball.Launch(vel, spin, PetanqueTeam.Player, CurrentThrowMode);
            _activeTurnBall = null;
            _armedSpecial = BallSpecialType.None;
            SetTrajectoryVisible(false);
            if (gameManager != null)
                gameManager.NotifyPlayerThrewBall(ball, CurrentThrowMode);
        }

        public void TryActivateOrCycleSpecial()
        {
            if (_activeTurnBall == null || _activeTurnBall.ballType != PetanqueBallType.Boule) return;
            if (gameManager == null || !gameManager.IsPlayerSpecialReady) return;

            if (_armedSpecial == BallSpecialType.None)
                _armedSpecial = CurrentThrowMode == ThrowMode.Shooting ? BallSpecialType.HeavyIron : BallSpecialType.SpinLock;
            else if (_armedSpecial == BallSpecialType.HeavyIron)
                _armedSpecial = BallSpecialType.SpinLock;
            else
                _armedSpecial = BallSpecialType.None;

            _activeTurnBall.SetSpecialMode(_armedSpecial);
            if (audioFeedback != null && headTransform != null)
            {
                if (_armedSpecial != BallSpecialType.None) audioFeedback.PlayPowerCharge(headTransform.position);
                else audioFeedback.PlayUiClick(headTransform.position);
            }
            SendHapticPulse(0.45f, 0.08f);

            string label = _armedSpecial == BallSpecialType.HeavyIron ? "SPECIAL ARMED: HEAVY IRON (Big Knockback!)"
                         : _armedSpecial == BallSpecialType.SpinLock ? "SPECIAL ARMED: SPIN LOCK (Instant Brake!)"
                         : "Special disarmed";
            gameManager.ShowStatusMessage(label, 1.8f);
        }

        public void ToggleThrowMode()
        {
            CurrentThrowMode = CurrentThrowMode == ThrowMode.Pointing ? ThrowMode.Shooting : ThrowMode.Pointing;
            if (audioFeedback != null && headTransform != null)
                audioFeedback.PlayUiClick(headTransform.position);
            if (gameManager != null)
            {
                string msg = CurrentThrowMode == ThrowMode.Pointing
                    ? "Mode: POINTING (Soft Lob + Backspin)"
                    : "Mode: SHOOTING (Fast Flat Strike)";
                gameManager.ShowStatusMessage(msg, 1.5f);
            }
            SendHapticPulse(0.16f, 0.04f);
        }

        private void UpdateWorldSpaceHud()
        {
            string status = gameManager != null ? gameManager.CurrentStatusMessage : "";
            string modeLabel = CurrentThrowMode == ThrowMode.Pointing ? "POINTING" : "SHOOTING";
            int gauge = gameManager != null ? Mathf.RoundToInt(gameManager.PlayerSpecialGauge) : 0;
            bool specReady = gameManager != null && gameManager.IsPlayerSpecialReady;
            string specText = _armedSpecial != BallSpecialType.None
                ? "SPECIAL: " + (_armedSpecial == BallSpecialType.HeavyIron ? "HEAVY IRON" : "SPIN LOCK")
                : (specReady ? "SPECIAL READY! (" + (_xrActive ? "Stick Click" : "Press E") + ")" : "Special: " + gauge + "%");

            if (!_xrActive)
            {
                if (desktopHudText != null)
                {
                    string loftStr = (_loftAdjustment >= 0f ? "+" : "") + _loftAdjustment.ToString("0");
                    desktopHudText.text =
                        status + "\n" +
                        "Mode: " + modeLabel + "  |  Loft: " + loftStr + " deg  |  " + specText + "\n" +
                        "LMB Hold: Throw | RMB: Look | A/D: Move | Q/Tab: Mode | E: Special | Space: Jack | R: Restart";
                }
                if (desktopPowerBarFill != null)
                    desktopPowerBarFill.localScale = new Vector3(_isCharging ? Mathf.Clamp01(_currentCharge) : 0f, 1f, 1f);
            }
            else if (wristHudText != null)
            {
                wristHudText.text =
                    status + "\n" +
                    "Mode: " + modeLabel + " (B/Y) | " + specText + "\n" +
                    "Grip/Trig: Throw | A/X: Summon\n" +
                    "L-Stick: Teleport | R-Stick: Turn";
            }
        }

        // =========================================================================
        // Dual Input System Wrappers (#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER)
        // =========================================================================

        private static bool WasToggleModePressed()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var kb = Keyboard.current;
            return kb != null && (kb.qKey.wasPressedThisFrame || kb.tabKey.wasPressedThisFrame);
#else
            return Input.GetKeyDown(KeyCode.Q) || Input.GetKeyDown(KeyCode.Tab);
#endif
        }

        private static bool WasSpecialPressed()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var kb = Keyboard.current;
            return kb != null && kb.eKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.E);
#endif
        }

        private static bool WasRestartPressed()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var kb = Keyboard.current;
            return kb != null && kb.rKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.R);
#endif
        }

        private static bool IsMoveLeftHeld()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var kb = Keyboard.current;
            return kb != null && (kb.aKey.isPressed || kb.leftArrowKey.isPressed);
#else
            return Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow);
#endif
        }

        private static bool IsMoveRightHeld()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var kb = Keyboard.current;
            return kb != null && (kb.dKey.isPressed || kb.rightArrowKey.isPressed);
#else
            return Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow);
#endif
        }

        private static bool IsOverviewHeld()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var kb = Keyboard.current;
            return kb != null && kb.spaceKey.isPressed;
#else
            return Input.GetKey(KeyCode.Space);
#endif
        }

        private static bool IsLeftMouseHeld()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var m = Mouse.current;
            return m != null && m.leftButton.isPressed;
#else
            return Input.GetMouseButton(0);
#endif
        }

        private static bool WasLeftMousePressed()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var m = Mouse.current;
            return m != null && m.leftButton.wasPressedThisFrame;
#else
            return Input.GetMouseButtonDown(0);
#endif
        }

        private static bool WasLeftMouseReleased()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var m = Mouse.current;
            return m != null && m.leftButton.wasReleasedThisFrame;
#else
            return Input.GetMouseButtonUp(0);
#endif
        }

        private static bool IsRightMouseHeld()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var m = Mouse.current;
            return m != null && m.rightButton.isPressed;
#else
            return Input.GetMouseButton(1);
#endif
        }

        private static Vector2 ReadMouseDelta()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var m = Mouse.current;
            return m != null ? m.delta.ReadValue() * 0.14f : Vector2.zero;
#else
            try { return new Vector2(Input.GetAxisRaw("Mouse X"), Input.GetAxisRaw("Mouse Y")) * 2.4f; }
            catch (System.ArgumentException) { return Vector2.zero; }
#endif
        }

        private static float ReadMouseScroll()
        {
#if ENABLE_INPUT_SYSTEM && !ENABLE_LEGACY_INPUT_MANAGER
            var m = Mouse.current;
            return m != null ? m.scroll.ReadValue().y : 0f;
#else
            return Input.mouseScrollDelta.y;
#endif
        }
    }
}
