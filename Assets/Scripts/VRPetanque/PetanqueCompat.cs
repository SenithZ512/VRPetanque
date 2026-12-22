using System;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_6000_0_OR_NEWER
using PetanquePhysicsMaterial = UnityEngine.PhysicsMaterial;
using PetanquePhysicsCombine = UnityEngine.PhysicsMaterialCombine;
#else
using PetanquePhysicsMaterial = UnityEngine.PhysicMaterial;
using PetanquePhysicsCombine = UnityEngine.PhysicMaterialCombine;
#endif

namespace VRPetanque
{
    public enum PetanqueTeam
    {
        None = 0,
        Player = 1,
        Enemy = 2
    }

    public enum ThrowMode
    {
        Pointing = 0,
        Shooting = 1
    }

    public enum SurfaceType
    {
        Gravel = 0,
        WoodBorder = 1,
        Grass = 2,
        Other = 3
    }

    /// <summary>
    /// Identifies court surfaces without relying on custom Unity Tags (avoids CompareTag exceptions in fresh projects).
    /// </summary>
    [DisallowMultipleComponent]
    public class PetanqueSurface : MonoBehaviour
    {
        public SurfaceType surfaceType = SurfaceType.Gravel;

        public bool IsGround => surfaceType == SurfaceType.Gravel || surfaceType == SurfaceType.Grass;
    }

    /// <summary>
    /// Cross-version compatibility helpers for Unity 2022.3 LTS and Unity 6, plus URP / Built-in shader safety.
    /// </summary>
    public static class PetanqueCompat
    {
        // =========================================================================
        // Rigidbody (Unity 6 vs Unity 2022)
        // =========================================================================

        public static Vector3 GetVelocity(Rigidbody rb)
        {
            if (rb == null) return Vector3.zero;
#if UNITY_6000_0_OR_NEWER
            return rb.linearVelocity;
#else
            return rb.velocity;
#endif
        }

        public static void SetVelocity(Rigidbody rb, Vector3 vel)
        {
            if (rb == null || rb.isKinematic) return;
#if UNITY_6000_0_OR_NEWER
            rb.linearVelocity = vel;
#else
            rb.velocity = vel;
#endif
        }

        public static void SetDamping(Rigidbody rb, float linearDamping, float angularDamping)
        {
            if (rb == null) return;
#if UNITY_6000_0_OR_NEWER
            rb.linearDamping = linearDamping;
            rb.angularDamping = angularDamping;
#else
            rb.drag = linearDamping;
            rb.angularDrag = angularDamping;
#endif
        }

        /// <summary>
        /// Configures anti-tunneling settings (ContinuousDynamic + Interpolate) on a ball Rigidbody.
        /// </summary>
        public static void ConfigureBallBody(Rigidbody rb, float massKg)
        {
            if (rb == null) return;
            rb.mass = Mathf.Max(0.005f, massKg);
            rb.useGravity = true;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            if (!rb.isKinematic)
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            rb.maxAngularVelocity = 55f;
            rb.solverIterations = Mathf.Max(rb.solverIterations, 10);
            rb.solverVelocityIterations = Mathf.Max(rb.solverVelocityIterations, 4);
        }

        /// <summary>
        /// Safely toggles kinematic state while preserving ContinuousDynamic CCD when dynamic.
        /// </summary>
        public static void SetKinematicSafe(Rigidbody rb, bool kinematic)
        {
            if (rb == null) return;
            if (kinematic)
            {
                if (!rb.isKinematic)
                {
                    rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                    rb.isKinematic = true;
                }
            }
            else
            {
                if (rb.isKinematic)
                    rb.isKinematic = false;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                rb.interpolation = RigidbodyInterpolation.Interpolate;
            }
        }

        // =========================================================================
        // PhysicsMaterial (Unity 6) vs PhysicMaterial (Unity 2022)
        // =========================================================================

        public static PetanquePhysicsMaterial CreatePhysicsMaterial(
            string name,
            float dynamicFriction,
            float staticFriction,
            float bounciness,
            PetanquePhysicsCombine bounceCombine = PetanquePhysicsCombine.Minimum)
        {
            var mat = new PetanquePhysicsMaterial(name)
            {
                dynamicFriction = dynamicFriction,
                staticFriction = staticFriction,
                bounciness = bounciness,
                bounceCombine = bounceCombine,
                frictionCombine = PetanquePhysicsCombine.Average
            };
            return mat;
        }

        // =========================================================================
        // Render Pipeline Safe Materials (URP/Lit -> Standard fallback, Sprites/Default for lines)
        // =========================================================================

        public static Shader FindSafeLitShader()
        {
            Shader s = null;
            // Try URP/Lit first when SRP is active, or try it and verify it's supported
            if (GraphicsSettings.currentRenderPipeline != null)
            {
                s = Shader.Find("Universal Render Pipeline/Lit");
                if (s == null) s = Shader.Find("Universal Render Pipeline/Simple Lit");
            }
            if (s == null) s = Shader.Find("Standard");
            if (s == null) s = Shader.Find("Universal Render Pipeline/Lit");
            if (s == null) s = Shader.Find("Sprites/Default");
            return s;
        }

        public static Material CreateLitMaterial(string name, Color color, float metallic = 0f, float smoothness = 0.35f)
        {
            Shader shader = FindSafeLitShader();
            if (shader == null) return null;
            var mat = new Material(shader) { name = name };
            SetMaterialColor(mat, color);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", smoothness);
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", smoothness);
            return mat;
        }

        public static Material CreateLineMaterial(string name, Color color)
        {
            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null) shader = FindSafeLitShader();
            if (shader == null) return null;
            var mat = new Material(shader) { name = name };
            SetMaterialColor(mat, color);
            return mat;
        }

        public static void SetMaterialColor(Material mat, Color color)
        {
            if (mat == null) return;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            if (mat.HasProperty("_Color") || mat.HasProperty("_BaseColor")) mat.color = color;
        }

        public static void SetMaterialEmission(Material mat, Color emissionColor)
        {
            if (mat == null || !mat.HasProperty("_EmissionColor")) return;
            mat.EnableKeyword("_EMISSION");
            mat.SetColor("_EmissionColor", emissionColor);
            mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        }

        public static void ApplyTint(Renderer r, MaterialPropertyBlock block, Color color, bool enabled)
        {
            if (r == null || block == null) return;
            if (!enabled)
            {
                r.SetPropertyBlock(null);
                return;
            }
            block.Clear();
            block.SetColor("_BaseColor", color);
            block.SetColor("_Color", color);
            r.SetPropertyBlock(block);
        }

        // =========================================================================
        // Safe Builtin Font (LegacyRuntime.ttf -> Arial.ttf)
        // =========================================================================

        private static Font _cachedFont;

        public static Font GetSafeFont()
        {
            if (_cachedFont != null) return _cachedFont;
            try { _cachedFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); }
            catch (Exception) { _cachedFont = null; }

            if (_cachedFont == null)
            {
                try { _cachedFont = Resources.GetBuiltinResource<Font>("Arial.ttf"); }
                catch (Exception) { _cachedFont = null; }
            }

            if (_cachedFont == null)
            {
                try { _cachedFont = Font.CreateDynamicFontFromOSFont("Arial", 28); }
                catch (Exception) { _cachedFont = null; }
            }
            return _cachedFont;
        }

        // =========================================================================
        // Math & Ballistics
        // =========================================================================

        public static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);

        public static float FlatDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        public static float NextGaussian()
        {
            float u1 = Mathf.Max(1e-6f, UnityEngine.Random.value);
            float u2 = UnityEngine.Random.value;
            float g = Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(2f * Mathf.PI * u2);
            return Mathf.Clamp(g, -3f, 3f);
        }

        /// <summary>
        /// Solves projectile launch velocity from <paramref name="origin"/> to <paramref name="target"/>
        /// for a given elevation angle in degrees.
        /// </summary>
        public static bool SolveBallisticVelocity(Vector3 origin, Vector3 target, float elevationDeg, float gravity, out Vector3 velocity)
        {
            velocity = Vector3.zero;
            Vector3 delta = target - origin;
            Vector3 flat = new Vector3(delta.x, 0f, delta.z);
            float dist = flat.magnitude;
            float height = delta.y;

            if (dist < 0.05f || gravity <= 0.01f) return false;

            float rad = Mathf.Clamp(elevationDeg, 2f, 82f) * Mathf.Deg2Rad;
            float cos = Mathf.Cos(rad);
            float denom = 2f * cos * cos * (dist * Mathf.Tan(rad) - height);
            if (denom <= 0.0005f) return false;

            float speedSq = (gravity * dist * dist) / denom;
            if (speedSq <= 0f || float.IsNaN(speedSq) || float.IsInfinity(speedSq)) return false;

            float speed = Mathf.Sqrt(speedSq);
            velocity = flat.normalized * (speed * cos) + Vector3.up * (speed * Mathf.Sin(rad));
            return true;
        }

        /// <summary>
        /// Samples a ballistic arc into <paramref name="buffer"/> until hitting <paramref name="groundY"/>.
        /// Returns number of valid points written.
        /// </summary>
        public static int SampleTrajectory(Vector3 origin, Vector3 velocity, float gravity, float groundY, Vector3[] buffer, float step = 0.035f)
        {
            if (buffer == null || buffer.Length < 2) return 0;
            int count = 0;
            Vector3 p = origin;
            Vector3 v = velocity;
            buffer[count++] = p;

            while (count < buffer.Length)
            {
                v += Vector3.down * (gravity * step);
                Vector3 next = p + v * step;
                if (next.y <= groundY)
                {
                    float t = Mathf.InverseLerp(p.y, next.y, groundY);
                    buffer[count++] = Vector3.Lerp(p, next, t);
                    break;
                }
                buffer[count++] = next;
                p = next;
            }
            return count;
        }
    }
}
