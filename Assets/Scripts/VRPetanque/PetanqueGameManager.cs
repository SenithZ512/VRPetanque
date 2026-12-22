using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace VRPetanque
{
    /// <summary>
    /// Core Pétanque Rules & Game Loop Manager:
    /// - Launches/places the Jack (Cochonnet) 6–10 m down the gravel court.
    /// - 3 steel boules per side per end.
    /// - Official turn alternation: whichever team's closest boule is farther from the jack throws next.
    /// - Real-time 3D Distance Indicator lines from the jack to both sides' closest boules.
    /// - Anti-softlock settle timeout (6.5 s max) forces any slow ball to stop.
    /// - Automatic end scoring and 2-stage progression (Pointer -> Shooter).
    /// </summary>
    public class PetanqueGameManager : MonoBehaviour
    {
        [Header("Court Geometry (auto-wired)")]
        public Transform playerCircleTransform;
        public Vector2 courtBoundsMin = new Vector2(-2.25f, 0.2f);
        public Vector2 courtBoundsMax = new Vector2(2.25f, 14.8f);
        public Vector2 jackDistanceRange = new Vector2(6.5f, 9.6f);

        [Header("Rules & Anti-Softlock")]
        public int boulesPerTeam = 3;
        public int targetScoreToWinStage = 7;
        [Tooltip("Maximum seconds to wait for balls to stop rolling before forcing a full stop (Anti-Softlock).")]
        public float maxSettleTimeout = 6.5f;

        [Header("Prefabs (auto-wired)")]
        public PetanqueBall playerBoulePrefab;
        public PetanqueBall enemyBoulePrefab;
        public PetanqueBall jackPrefab;

        [Header("Scene Systems (auto-wired)")]
        public VRBouleThrower playerThrower;
        public EnemyRivalAI enemyRival;
        public PetanqueScoreboardUI scoreboardUI;
        public PetanqueAudioFeedback audioFeedback;
        public PetanqueVFXController vfxController;
        public CourtTerrainManager terrainManager;

        [Header("Real-Time 3D Distance Indicators")]
        public LineRenderer playerDistanceLine;
        public LineRenderer enemyDistanceLine;
        public Text playerDistanceLabel;
        public Text enemyDistanceLabel;
        public Transform playerDistanceLabelRoot;
        public Transform enemyDistanceLabelRoot;

        public Vector3 PlayerCirclePosition => playerCircleTransform != null ? playerCircleTransform.position : new Vector3(0f, 0f, 1.0f);
        public Vector3 CourtForward => Vector3.forward;
        public PetanqueBall JackBall => _jackBall;
        public int PlayerScore { get; private set; }
        public int EnemyScore { get; private set; }
        public int CurrentStageIndex { get; private set; }
        public float PlayerSpecialGauge { get; private set; }
        public bool IsPlayerSpecialReady => PlayerSpecialGauge >= 100f;
        public bool IsGameplayActive { get; private set; }
        public string CurrentStatusMessage { get; private set; } = "Welcome to VR Petanque!";

        private PetanqueBall _jackBall;
        private readonly List<PetanqueBall> _playerBoules = new List<PetanqueBall>();
        private readonly List<PetanqueBall> _enemyBoules = new List<PetanqueBall>();

        private int _playerNextIndex;
        private int _enemyNextIndex;
        private bool _waitingForPlayerThrow;
        private PetanqueTeam _endStarter = PetanqueTeam.Player;
        private Coroutine _matchCoroutine;
        private float _statusOverrideTimer;
        private string _statusOverrideText;

        private void Start()
        {
            InitializeBallPools();
            ConfigureDistanceLines();
            StartStage(0);
        }

        private void Update()
        {
            if (_statusOverrideTimer > 0f)
            {
                _statusOverrideTimer -= Time.deltaTime;
                if (_statusOverrideTimer <= 0f) _statusOverrideText = null;
            }

            UpdateDistanceIndicators();
            UpdateScoreboard();
        }

        private void InitializeBallPools()
        {
            Vector3 park = new Vector3(0f, -5f, -5f);

            if (_jackBall == null && jackPrefab != null)
            {
                _jackBall = Instantiate(jackPrefab, park, Quaternion.identity);
                WireBall(_jackBall, PetanqueTeam.None);
                _jackBall.ParkAndHide(park);
            }

            int count = Mathf.Max(1, boulesPerTeam);
            while (_playerBoules.Count < count && playerBoulePrefab != null)
            {
                var b = Instantiate(playerBoulePrefab, park, Quaternion.identity);
                WireBall(b, PetanqueTeam.Player);
                b.ParkAndHide(park);
                _playerBoules.Add(b);
            }

            while (_enemyBoules.Count < count && enemyBoulePrefab != null)
            {
                var b = Instantiate(enemyBoulePrefab, park, Quaternion.identity);
                WireBall(b, PetanqueTeam.Enemy);
                b.ParkAndHide(park);
                _enemyBoules.Add(b);
            }
        }

        private void WireBall(PetanqueBall ball, PetanqueTeam team)
        {
            if (ball == null) return;
            ball.team = team;
            ball.gameManager = this;
            ball.audioFeedback = audioFeedback;
            ball.playerThrower = playerThrower;
            ball.terrainManager = terrainManager;
            ball.vfxController = vfxController;
        }

        private void ConfigureDistanceLines()
        {
            if (playerDistanceLine != null)
            {
                if (playerDistanceLine.sharedMaterial == null)
                    playerDistanceLine.sharedMaterial = PetanqueCompat.CreateLineMaterial("PlayerDistMat", Color.cyan);
                playerDistanceLine.enabled = false;
            }
            if (enemyDistanceLine != null)
            {
                if (enemyDistanceLine.sharedMaterial == null)
                    enemyDistanceLine.sharedMaterial = PetanqueCompat.CreateLineMaterial("EnemyDistMat", new Color(1f, 0.35f, 0.2f));
                enemyDistanceLine.enabled = false;
            }
        }

        // =========================================================================
        // Stage & Match Flow
        // =========================================================================

        public void StartStage(int stageIndex)
        {
            if (_matchCoroutine != null) StopCoroutine(_matchCoroutine);

            CurrentStageIndex = Mathf.Clamp(stageIndex, 0, 1);
            PlayerScore = 0;
            EnemyScore = 0;
            PlayerSpecialGauge = 50f;
            _endStarter = PetanqueTeam.Player;

            if (enemyRival != null) enemyRival.ApplyStage(CurrentStageIndex);
            if (terrainManager != null) terrainManager.ApplyStageTerrain(CurrentStageIndex);
            if (vfxController != null) vfxController.SetJackZoneVisible(false);
            if (playerThrower != null) playerThrower.ClearPlayerTurn();

            _matchCoroutine = StartCoroutine(MatchLoopRoutine());
        }

        public void RestartCurrentStage()
        {
            ShowStatusMessage("Restarting Stage...", 1.5f);
            StartStage(CurrentStageIndex);
        }

        private IEnumerator MatchLoopRoutine()
        {
            IsGameplayActive = true;
            string rivalName = enemyRival != null && enemyRival.ActiveStage != null
                ? enemyRival.ActiveStage.rivalName
                : "Rival";

            SetBaseStatus("Match Start vs " + rivalName + "!");
            yield return new WaitForSeconds(1.2f);

            while (PlayerScore < targetScoreToWinStage && EnemyScore < targetScoreToWinStage)
            {
                yield return RunSingleEndRoutine();

                if (PlayerScore >= targetScoreToWinStage || EnemyScore >= targetScoreToWinStage)
                    break;

                yield return new WaitForSeconds(2.2f);
            }

            IsGameplayActive = false;

            if (PlayerScore >= targetScoreToWinStage)
            {
                if (audioFeedback != null) audioFeedback.PlayStageWin(PlayerCirclePosition);
                if (enemyRival != null) enemyRival.PlayDefeatReaction();

                if (CurrentStageIndex < 1)
                {
                    SetBaseStatus("STAGE CLEARED! Advancing to Stage " + (CurrentStageIndex + 2) + "...");
                    yield return new WaitForSeconds(3.5f);
                    StartStage(CurrentStageIndex + 1);
                }
                else
                {
                    SetBaseStatus("CHAMPION! You defeated all 2 stages! Press R (or Menu) to play again.");
                }
            }
            else
            {
                if (audioFeedback != null) audioFeedback.PlayStageLose(PlayerCirclePosition);
                if (enemyRival != null) enemyRival.PlayCelebrate();
                SetBaseStatus("DEFEAT! Restarting Stage in 3.5s... (or press R)");
                yield return new WaitForSeconds(3.5f);
                StartStage(CurrentStageIndex);
            }
        }

        private IEnumerator RunSingleEndRoutine()
        {
            ResetBallsForNewEnd();
            if (enemyRival != null) enemyRival.OnEndStarted();

            // Interactive Jack (Cochonnet) throw by whichever side won the previous end!
            yield return ThrowJackRoutine();

            // First throw of the end
            PetanqueTeam nextTeam = _endStarter;

            while (_playerNextIndex < _playerBoules.Count || _enemyNextIndex < _enemyBoules.Count)
            {
                if (nextTeam == PetanqueTeam.Player && _playerNextIndex < _playerBoules.Count)
                {
                    PetanqueBall b = _playerBoules[_playerNextIndex++];
                    SetBaseStatus("YOUR TURN (" + GetRemainingBoules(PetanqueTeam.Player) + " left after this)");
                    _waitingForPlayerThrow = true;
                    if (playerThrower != null) playerThrower.BeginPlayerTurn(b);

                    while (_waitingForPlayerThrow)
                        yield return null;

                    yield return WaitForAllBallsToSettle();

                    // Reward good pointing throws with Special Gauge charge
                    if (_jackBall != null && b.IsInPlay && PetanqueCompat.FlatDistance(b.transform.position, _jackBall.transform.position) < 0.7f)
                        AddPlayerSpecialGauge(25f);
                }
                else if (nextTeam == PetanqueTeam.Enemy && _enemyNextIndex < _enemyBoules.Count)
                {
                    PetanqueBall b = _enemyBoules[_enemyNextIndex++];
                    SetBaseStatus("RIVAL'S TURN...");
                    if (enemyRival != null)
                        yield return enemyRival.ExecuteThrowRoutine(b, false);
                    else
                        b.Launch(Vector3.forward * 6f + Vector3.up * 4f, Vector3.zero, PetanqueTeam.Enemy);

                    yield return WaitForAllBallsToSettle();
                }

                // Official Pétanque rule: whichever side is farther from the jack throws next
                nextTeam = DetermineNextThrowingTeam();
            }

            // Score the end
            ScoreCompletedEnd();
        }

        private void ResetBallsForNewEnd()
        {
            Vector3 park = new Vector3(0f, -5f, -5f);
            _playerNextIndex = 0;
            _enemyNextIndex = 0;
            if (playerThrower != null) playerThrower.ClearPlayerTurn();

            if (_jackBall != null) _jackBall.ParkAndHide(park);
            for (int i = 0; i < _playerBoules.Count; i++) _playerBoules[i].ParkAndHide(park);
            for (int i = 0; i < _enemyBoules.Count; i++) _enemyBoules[i].ParkAndHide(park);
        }

        private IEnumerator ThrowJackRoutine()
        {
            if (_jackBall == null) yield break;

            if (vfxController != null) vfxController.SetJackZoneVisible(true);

            if (_endStarter == PetanqueTeam.Player && playerThrower != null)
            {
                SetBaseStatus("THROW THE JACK (Cochonnet) into the 6m - 10m zone!");
                _waitingForPlayerThrow = true;
                playerThrower.BeginPlayerTurn(_jackBall);

                while (_waitingForPlayerThrow)
                    yield return null;

                yield return WaitForAllBallsToSettle();
            }
            else if (enemyRival != null)
            {
                SetBaseStatus("Rival throws the Jack (Cochonnet)...");
                yield return enemyRival.ExecuteThrowRoutine(_jackBall, true);
                yield return WaitForAllBallsToSettle();
            }
            else
            {
                PlaceJackInValidZone();
            }

            if (vfxController != null) vfxController.SetJackZoneVisible(false);

            // Validate 6m - 10m distance and court bounds (anti-softlock: auto-clamp if out of range)
            float dist = PetanqueCompat.FlatDistance(PlayerCirclePosition, _jackBall.transform.position);
            Vector3 p = _jackBall.transform.position;
            bool inCourt = p.x >= courtBoundsMin.x + 0.25f && p.x <= courtBoundsMax.x - 0.25f
                        && p.z >= courtBoundsMin.y + 5.0f && p.z <= courtBoundsMax.y - 0.5f;

            if (!inCourt || dist < 6.0f || dist > 10.2f)
            {
                PlaceJackInValidZone();
                dist = PetanqueCompat.FlatDistance(PlayerCirclePosition, _jackBall.transform.position);
                ShowStatusMessage("Jack out of 6-10m zone — placed at " + dist.ToString("0.0") + "m!", 2.0f);
            }
            else
            {
                ShowStatusMessage("Jack set at " + dist.ToString("0.0") + "m!", 1.5f);
            }
            yield return new WaitForSeconds(0.6f);
        }

        private void PlaceJackInValidZone()
        {
            if (_jackBall == null) return;
            float dist = Random.Range(jackDistanceRange.x, jackDistanceRange.y);
            float lateral = Random.Range(-1.15f, 1.15f);
            Vector3 pos = PlayerCirclePosition + CourtForward * dist + Vector3.right * lateral;
            pos.x = Mathf.Clamp(pos.x, courtBoundsMin.x + 0.5f, courtBoundsMax.x - 0.5f);
            pos.z = Mathf.Clamp(pos.z, courtBoundsMin.y + 6.0f, courtBoundsMax.y - 1.2f);
            pos.y = _jackBall.radius + 0.02f;

            _jackBall.PlaceKinematic(pos, Quaternion.identity);
            _jackBall.Launch(new Vector3(0f, -0.15f, 0f), Vector3.zero, PetanqueTeam.None);
            _jackBall.ForceStop();
        }

        private IEnumerator WaitForAllBallsToSettle()
        {
            yield return new WaitForSeconds(0.35f);

            float elapsed = 0f;
            while (elapsed < maxSettleTimeout)
            {
                if (AreAllActiveBallsStopped())
                    break;
                elapsed += Time.deltaTime;
                yield return null;
            }

            // Anti-softlock guarantee: force any lingering rolling ball to stop
            ForceStopAllActiveBalls();
            CheckOutOfBoundsBalls();
            yield return new WaitForSeconds(0.25f);
        }

        private bool AreAllActiveBallsStopped()
        {
            if (_jackBall != null && _jackBall.gameObject.activeInHierarchy && !_jackBall.IsStopped)
                return false;

            for (int i = 0; i < _playerBoules.Count; i++)
            {
                if (_playerBoules[i] != null && _playerBoules[i].IsInPlay && !_playerBoules[i].IsStopped)
                    return false;
            }
            for (int i = 0; i < _enemyBoules.Count; i++)
            {
                if (_enemyBoules[i] != null && _enemyBoules[i].IsInPlay && !_enemyBoules[i].IsStopped)
                    return false;
            }
            return true;
        }

        private void ForceStopAllActiveBalls()
        {
            if (_jackBall != null && _jackBall.gameObject.activeInHierarchy) _jackBall.ForceStop();
            for (int i = 0; i < _playerBoules.Count; i++)
                if (_playerBoules[i] != null && _playerBoules[i].IsInPlay) _playerBoules[i].ForceStop();
            for (int i = 0; i < _enemyBoules.Count; i++)
                if (_enemyBoules[i] != null && _enemyBoules[i].IsInPlay) _enemyBoules[i].ForceStop();
        }

        private void CheckOutOfBoundsBalls()
        {
            CheckBallBounds(_playerBoules);
            CheckBallBounds(_enemyBoules);

            // If jack was knocked outside court, clamp it back gently
            if (_jackBall != null && _jackBall.gameObject.activeInHierarchy)
            {
                Vector3 p = _jackBall.transform.position;
                bool outside = p.x < courtBoundsMin.x - 0.3f || p.x > courtBoundsMax.x + 0.3f
                            || p.z < courtBoundsMin.y - 0.3f || p.z > courtBoundsMax.y + 0.3f;
                if (outside)
                {
                    p.x = Mathf.Clamp(p.x, courtBoundsMin.x + 0.4f, courtBoundsMax.x - 0.4f);
                    p.z = Mathf.Clamp(p.z, courtBoundsMin.y + 4.0f, courtBoundsMax.y - 0.8f);
                    p.y = _jackBall.radius + 0.04f;
                    _jackBall.transform.position = p;
                    _jackBall.ForceStop();
                }
            }
        }

        private void CheckBallBounds(List<PetanqueBall> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                PetanqueBall b = list[i];
                if (b == null || !b.IsInPlay) continue;
                Vector3 p = b.transform.position;
                if (p.x < courtBoundsMin.x - 0.45f || p.x > courtBoundsMax.x + 0.45f ||
                    p.z < courtBoundsMin.y - 0.6f || p.z > courtBoundsMax.y + 0.45f)
                {
                    b.MarkOutOfBounds();
                }
            }
        }

        private PetanqueTeam DetermineNextThrowingTeam()
        {
            bool playerHas = _playerNextIndex < _playerBoules.Count;
            bool enemyHas = _enemyNextIndex < _enemyBoules.Count;

            if (!playerHas && !enemyHas) return PetanqueTeam.None;
            if (!playerHas) return PetanqueTeam.Enemy;
            if (!enemyHas) return PetanqueTeam.Player;

            GetClosestBallToJack(PetanqueTeam.Player, out float pDist);
            GetClosestBallToJack(PetanqueTeam.Enemy, out float eDist);

            // Whichever team is farther from the jack throws next
            return pDist >= eDist ? PetanqueTeam.Player : PetanqueTeam.Enemy;
        }

        private void ScoreCompletedEnd()
        {
            GetClosestBallToJack(PetanqueTeam.Player, out float pBest);
            GetClosestBallToJack(PetanqueTeam.Enemy, out float eBest);

            if (pBest < eBest && pBest < 90f)
            {
                int pts = CountBoulesCloserThan(_playerBoules, eBest);
                PlayerScore += pts;
                AddPlayerSpecialGauge(20f);
                _endStarter = PetanqueTeam.Player;
                SetBaseStatus("END COMPLETE! YOU score +" + pts + " point(s)!");
                if (audioFeedback != null) audioFeedback.PlayScoreChime(PlayerCirclePosition);
                if (enemyRival != null) enemyRival.AdjustMorale(-10f * pts);
            }
            else if (eBest < pBest && eBest < 90f)
            {
                int pts = CountBoulesCloserThan(_enemyBoules, pBest);
                EnemyScore += pts;
                _endStarter = PetanqueTeam.Enemy;
                SetBaseStatus("END COMPLETE! RIVAL scores +" + pts + " point(s)!");
                if (enemyRival != null) enemyRival.PlayCelebrate();
            }
            else
            {
                SetBaseStatus("END COMPLETE! Tie — 0 points.");
            }
        }

        private int CountBoulesCloserThan(List<PetanqueBall> list, float thresholdDist)
        {
            if (_jackBall == null) return 0;
            Vector3 jackPos = _jackBall.transform.position;
            int count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                PetanqueBall b = list[i];
                if (b == null || !b.IsInPlay) continue;
                if (PetanqueCompat.FlatDistance(b.transform.position, jackPos) + 0.002f < thresholdDist)
                    count++;
            }
            return Mathf.Max(1, count);
        }

        // =========================================================================
        // Callbacks & Queries
        // =========================================================================

        public void NotifyPlayerThrewBall(PetanqueBall ball, ThrowMode mode)
        {
            _waitingForPlayerThrow = false;
        }

        public void NotifyBallCollision(PetanqueBall a, PetanqueBall b, float impactSpeed, Vector3 impactPoint)
        {
            if (impactSpeed < 1.5f) return;

            bool playerHitEnemy =
                (a.team == PetanqueTeam.Player && b.team == PetanqueTeam.Enemy) ||
                (b.team == PetanqueTeam.Player && a.team == PetanqueTeam.Enemy);

            if (playerHitEnemy)
            {
                if (enemyRival != null) enemyRival.PlayShockFlinch();

                PetanqueBall playerBall = a.team == PetanqueTeam.Player ? a : b;
                bool isShootingHit = playerBall.LastThrowMode == ThrowMode.Shooting || impactSpeed >= 3.2f;
                if (isShootingHit && impactSpeed >= 2.2f)
                {
                    AddPlayerSpecialGauge(35f);
                    bool isCarreau = impactSpeed >= 4.0f || playerBall.ActiveSpecial == BallSpecialType.HeavyIron;
                    string callout = isCarreau ? "CARREAU!!" : "DIRECT HIT!";
                    Color color = isCarreau ? new Color(1f, 0.86f, 0.18f) : new Color(0.32f, 0.94f, 1f);
                    if (vfxController != null)
                        vfxController.TriggerCarreauHit(impactPoint, callout, color, true);
                    ShowStatusMessage(callout + " (+35% Special Gauge)", 2.0f);
                }
            }
        }

        public void AddPlayerSpecialGauge(float amount)
        {
            PlayerSpecialGauge = Mathf.Clamp(PlayerSpecialGauge + amount, 0f, 100f);
        }

        public void ConsumePlayerSpecial()
        {
            PlayerSpecialGauge = 0f;
        }

        public int GetRemainingBoules(PetanqueTeam team)
        {
            if (team == PetanqueTeam.Player) return Mathf.Max(0, _playerBoules.Count - _playerNextIndex);
            if (team == PetanqueTeam.Enemy) return Mathf.Max(0, _enemyBoules.Count - _enemyNextIndex);
            return 0;
        }

        public PetanqueBall GetClosestBallToJack(PetanqueTeam team, out float closestDist)
        {
            closestDist = 999f;
            if (_jackBall == null || !_jackBall.gameObject.activeInHierarchy) return null;

            List<PetanqueBall> list = team == PetanqueTeam.Player ? _playerBoules : _enemyBoules;
            Vector3 jackPos = _jackBall.transform.position;
            PetanqueBall best = null;

            for (int i = 0; i < list.Count; i++)
            {
                PetanqueBall b = list[i];
                if (b == null || !b.IsInPlay) continue;
                float d = PetanqueCompat.FlatDistance(b.transform.position, jackPos);
                if (d < closestDist)
                {
                    closestDist = d;
                    best = b;
                }
            }
            return best;
        }

        public void ShowStatusMessage(string msg, float duration = 2.0f)
        {
            _statusOverrideText = msg;
            _statusOverrideTimer = duration;
        }

        private void SetBaseStatus(string msg)
        {
            CurrentStatusMessage = msg;
        }

        // =========================================================================
        // Real-Time 3D Distance Lines & Scoreboard Refresh
        // =========================================================================

        private void UpdateDistanceIndicators()
        {
            if (_jackBall == null || !_jackBall.gameObject.activeInHierarchy)
            {
                if (playerDistanceLine != null) playerDistanceLine.enabled = false;
                if (enemyDistanceLine != null) enemyDistanceLine.enabled = false;
                if (playerDistanceLabelRoot != null) playerDistanceLabelRoot.gameObject.SetActive(false);
                if (enemyDistanceLabelRoot != null) enemyDistanceLabelRoot.gameObject.SetActive(false);
                if (vfxController != null) vfxController.UpdateHoldingPointRing(null, PetanqueTeam.None);
                return;
            }

            Vector3 jackPos = _jackBall.transform.position;
            PetanqueBall pBest = GetClosestBallToJack(PetanqueTeam.Player, out float pDist);
            PetanqueBall eBest = GetClosestBallToJack(PetanqueTeam.Enemy, out float eDist);

            UpdateSingleDistanceLine(playerDistanceLine, playerDistanceLabelRoot, playerDistanceLabel, jackPos, pBest, pDist, "YOU ");
            UpdateSingleDistanceLine(enemyDistanceLine, enemyDistanceLabelRoot, enemyDistanceLabel, jackPos, eBest, eDist, "RIVAL ");

            if (vfxController != null)
            {
                if (pBest != null && pDist + 0.004f < eDist)
                    vfxController.UpdateHoldingPointRing(pBest, PetanqueTeam.Player);
                else if (eBest != null && eDist + 0.004f < pDist)
                    vfxController.UpdateHoldingPointRing(eBest, PetanqueTeam.Enemy);
                else
                    vfxController.UpdateHoldingPointRing(null, PetanqueTeam.None);
            }
        }

        private void UpdateSingleDistanceLine(LineRenderer lr, Transform labelRoot, Text label, Vector3 jackPos, PetanqueBall target, float dist, string prefix)
        {
            bool show = target != null && dist < 90f;
            if (lr != null)
            {
                lr.enabled = show;
                if (show)
                {
                    lr.positionCount = 2;
                    lr.SetPosition(0, new Vector3(jackPos.x, 0.025f, jackPos.z));
                    lr.SetPosition(1, new Vector3(target.transform.position.x, 0.025f, target.transform.position.z));
                }
            }
            if (labelRoot != null)
            {
                labelRoot.gameObject.SetActive(show);
                if (show)
                {
                    Vector3 mid = (jackPos + target.transform.position) * 0.5f;
                    labelRoot.position = new Vector3(mid.x, 0.28f, mid.z);
                    Camera cam = Camera.main;
                    if (cam != null)
                    {
                        Vector3 away = labelRoot.position - cam.transform.position;
                        away.y = 0f;
                        if (away.sqrMagnitude > 1e-4f)
                            labelRoot.rotation = Quaternion.LookRotation(away.normalized, Vector3.up);
                    }
                    if (label != null) label.text = prefix + dist.ToString("0.00") + "m";
                }
            }
        }

        private void UpdateScoreboard()
        {
            if (scoreboardUI == null) return;
            GetClosestBallToJack(PetanqueTeam.Player, out float pDist);
            GetClosestBallToJack(PetanqueTeam.Enemy, out float eDist);

            string title = enemyRival != null && enemyRival.ActiveStage != null
                ? enemyRival.ActiveStage.rivalName
                : "VR Petanque";
            string msg = !string.IsNullOrEmpty(_statusOverrideText) ? _statusOverrideText : CurrentStatusMessage;

            string terrainInfo = terrainManager != null ? terrainManager.ActiveTerrainSummary : "Flat Gravel";
            scoreboardUI.Refresh(
                title,
                PlayerScore,
                EnemyScore,
                targetScoreToWinStage,
                GetRemainingBoules(PetanqueTeam.Player),
                GetRemainingBoules(PetanqueTeam.Enemy),
                pDist,
                eDist,
                terrainInfo,
                Mathf.RoundToInt(PlayerSpecialGauge),
                msg);
        }
    }
}
