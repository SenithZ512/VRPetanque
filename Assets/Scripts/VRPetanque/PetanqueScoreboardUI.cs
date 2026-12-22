using UnityEngine;
using UnityEngine.UI;

namespace VRPetanque
{
    /// <summary>
    /// World-Space 3D Scoreboard standing beside the Pétanque court (VR-safe, never Screen Space Overlay).
    /// Displays rival name, scores, remaining boules, closest distances to jack (m), Minion KO count, and status.
    /// </summary>
    public class PetanqueScoreboardUI : MonoBehaviour
    {
        [Header("World-Space Text Fields (auto-wired)")]
        public Text headerStageText;
        public Text playerScoreText;
        public Text enemyScoreText;
        public Text boulesRemainingText;
        public Text distanceReadoutText;
        public Text terrainAndSpecialText;
        public Text statusBannerText;

        public void Refresh(
            string stageTitle,
            int playerScore,
            int enemyScore,
            int targetScore,
            int playerBoulesLeft,
            int enemyBoulesLeft,
            float playerClosestDist,
            float enemyClosestDist,
            string terrainInfo,
            int specialGaugePct,
            string statusMessage)
        {
            if (headerStageText != null)
                headerStageText.text = stageTitle + "  (First to " + targetScore + ")";

            if (playerScoreText != null)
                playerScoreText.text = "YOU\n" + playerScore;

            if (enemyScoreText != null)
                enemyScoreText.text = "RIVAL\n" + enemyScore;

            if (boulesRemainingText != null)
                boulesRemainingText.text =
                    "Boules Left:   YOU [" + MakeDots(playerBoulesLeft, 3) + "]   |   RIVAL [" + MakeDots(enemyBoulesLeft, 3) + "]";

            if (distanceReadoutText != null)
            {
                string pDist = playerClosestDist < 90f ? playerClosestDist.ToString("0.00") + " m" : "--";
                string eDist = enemyClosestDist < 90f ? enemyClosestDist.ToString("0.00") + " m" : "--";
                string leader = "TIE";
                if (playerClosestDist < 90f || enemyClosestDist < 90f)
                {
                    if (playerClosestDist + 0.005f < enemyClosestDist) leader = "YOU HOLD POINT";
                    else if (enemyClosestDist + 0.005f < playerClosestDist) leader = "RIVAL HOLDS POINT";
                }
                distanceReadoutText.text = "Closest to Jack:   YOU " + pDist + "   |   RIVAL " + eDist + "   (" + leader + ")";
            }

            if (terrainAndSpecialText != null)
            {
                string spec = specialGaugePct >= 100 ? "READY! (Press E / Stick Click)" : specialGaugePct + "%";
                terrainAndSpecialText.text = "Court: " + terrainInfo + "   |   Special: " + spec;
            }

            if (statusBannerText != null)
                statusBannerText.text = statusMessage;
        }

        private static string MakeDots(int remaining, int max)
        {
            string s = "";
            for (int i = 0; i < max; i++)
                s += i < remaining ? "O" : ".";
            return s;
        }
    }
}
