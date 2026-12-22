using UnityEngine;

namespace VRPetanque
{
    public enum TerrainPatchKind
    {
        CrossSlopeRight = 0
    }

    /// <summary>
    /// Stage-based Court Terrain Manager:
    /// - Stage 0 (Pointer): Classic flat gravel court, calm weather.
    /// - Stage 1 (Shooter): Gentle cross-slope zone in mid-court that curves rolling boules.
    /// </summary>
    public class CourtTerrainManager : MonoBehaviour
    {
        [Header("Stage Visual Groups (auto-wired)")]
        public GameObject stage2SlopeGroup;

        [Header("Stage 2: Cross-Slope Zone")]
        public Vector3 slopeZoneCenter = new Vector3(0f, 0f, 7.5f);
        public Vector2 slopeZoneHalfExtents = new Vector2(2.15f, 3.2f);
        [Tooltip("Lateral acceleration (m/s^2) pulling rolling boules across the slope.")]
        public float slopeLateralAccel = 0.52f;

        public int ActiveStageIndex { get; private set; }
        public string ActiveTerrainSummary { get; private set; } = "Flat Gravel (Calm)";

        public void ApplyStageTerrain(int stageIndex)
        {
            ActiveStageIndex = Mathf.Clamp(stageIndex, 0, 1);

            if (stage2SlopeGroup != null)
                stage2SlopeGroup.SetActive(ActiveStageIndex == 1);

            if (ActiveStageIndex == 0)
            {
                ActiveTerrainSummary = "Flat Gravel (Calm)";
            }
            else
            {
                ActiveTerrainSummary = "Cross-Slope Court (Rolls curve right)";
            }
        }

        /// <summary>
        /// Returns terrain rolling-friction multiplier and extra acceleration (slope) for a ball at worldPos.
        /// </summary>
        public void SampleForces(Vector3 worldPos, bool isGrounded, out float frictionMultiplier, out Vector3 extraAccel)
        {
            frictionMultiplier = 1f;
            extraAccel = Vector3.zero;

            if (ActiveStageIndex == 1 && isGrounded)
            {
                if (IsInsideRect(worldPos, slopeZoneCenter, slopeZoneHalfExtents))
                    extraAccel += Vector3.right * slopeLateralAccel;
            }
        }

        private static bool IsInsideRect(Vector3 pos, Vector3 center, Vector2 halfExtents)
        {
            return Mathf.Abs(pos.x - center.x) <= halfExtents.x
                && Mathf.Abs(pos.z - center.z) <= halfExtents.y;
        }
    }
}
