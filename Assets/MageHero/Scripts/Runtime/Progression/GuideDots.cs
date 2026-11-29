using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace MageHero
{
    /// Puntos guía morados y semitransparentes en el suelo, del mago hasta la arena del jefe
    /// (siguen el camino iluminado de BossPath). Aparecen al terminar el tutorial ("Sigue el camino iluminado").
    ///  - Un pulso de luz recorre los puntos hacia el jefe para que se entienda hacia dónde ir.
    ///  - Los puntos que el mago ya pasó se encogen y desaparecen.
    ///  - Se quitan todos al llegar a la arena, al despertar el jefe o al derrotarlo.
    public class GuideDots : MonoBehaviour
    {
        public static Color DotColor = new Color(0.68f, 0.32f, 1f, 0.45f);
        const float Size = 0.42f, Height = 0.35f, Spacing = 2.5f;
        const float AppearDelay = 0.03f;          // aparecen uno tras otro, como un rastro que se dibuja

        class Dot { public Transform t; public Vector3 basePos; public float scale, target = 1f; }

        readonly List<Dot> dots = new List<Dot>();
        Transform player;
        Material mat;
        int passed;                               // índice del primer punto que todavía no se ha pasado
        bool ending;

        /// Al empezar un nivel: muestra los puntos tras un momento. Si hay cinemática o tutorial (Nivel 1),
        /// no hace nada: ahí los muestra el final del tutorial (GolemRetreat).
        public static IEnumerator AutoShowAtLevelStart()
        {
            for (float t = 0f; t < 1.5f; t += Time.deltaTime)
            {
                if (IntroCinematic.IsPlaying || GolemTutorial.IsRunning) yield break;
                yield return null;
            }
            if (IntroCinematic.IsPlaying || GolemTutorial.IsRunning) yield break;
            Show();
        }

        public static void Show()
        {
            if (FindAnyObjectByType<GuideDots>() != null) return;
            new GameObject("PuntosGuia").AddComponent<GuideDots>();
        }

        IEnumerator Start()
        {
            // El camino del jefe se construye al cargar el nivel; espera un momento si aún no está.
            for (float t = 0f; (BossPath.GuideRoute == null || BossPath.GuideRoute.Count == 0) && t < 5f; t += Time.deltaTime) yield return null;
            var p = GameObject.FindWithTag("Player");
            if (BossPath.GuideRoute == null || BossPath.GuideRoute.Count == 0 || p == null) { Destroy(gameObject); yield break; }
            player = p.transform;
            mat = RuntimeMaterials.GlowTransparent(DotColor);

            var route = BossPath.GuideRoute;
            int start = Closest(route, player.position);
            var points = new List<Vector3>();
            // Si el mago está lejos del camino, primero una línea recta de puntos hasta él.
            Vector3 from = player.position, to = route[start];
            float gap = Flat(to - from);
            for (float d = Spacing * 1.2f; d < gap - Spacing * 0.5f; d += Spacing)
                if (RuntimeMaterials.Ground(Vector3.Lerp(from, to, d / gap), out Vector3 g)) points.Add(g);
            for (int i = start; i < route.Count; i++) points.Add(route[i]);

            foreach (var pt in points)
            {
                var go = RuntimeMaterials.Prim(PrimitiveType.Sphere, "Punto", transform, Vector3.zero, Vector3.zero, mat, false);
                go.transform.position = pt + Vector3.up * Height;
                dots.Add(new Dot { t = go.transform, basePos = go.transform.position });
            }
            // Aparición escalonada
            for (int i = 0; i < dots.Count; i++) { dots[i].target = 1f; dots[i].scale = 0f; }
            for (int i = 0; i < dots.Count; i++)
            {
                StartCoroutine(Grow(dots[i], i * AppearDelay));
            }
        }

        IEnumerator Grow(Dot d, float delay)
        {
            yield return new WaitForSeconds(delay);
            d.scale = 0.01f;
        }

        void Update()
        {
            if (player == null || dots.Count == 0) return;

            if (!ending && ShouldEnd()) { ending = true; foreach (var d in dots) d.target = 0f; Destroy(gameObject, 1f); }

            // Avanza el índice de "pasados": el mago está más cerca del siguiente punto que de este.
            while (!ending && passed < dots.Count - 1 &&
                   Flat(dots[passed + 1].basePos - player.position) <= Flat(dots[passed].basePos - player.position) + 0.3f)
            {
                dots[passed].target = 0f;
                passed++;
            }
            if (!ending && Flat(dots[passed].basePos - player.position) < 1.2f) dots[passed].target = 0f;

            float t = Time.time;
            for (int i = 0; i < dots.Count; i++)
            {
                var d = dots[i];
                if (d.t == null || d.scale <= 0f) continue;
                d.scale = Mathf.MoveTowards(d.scale, d.target, Time.deltaTime * (d.target > 0f ? 3f : 4f));
                // Pulso que viaja hacia el jefe (índices crecientes): los puntos "laten" en orden.
                float wave = Mathf.Max(0f, Mathf.Sin(i * 0.55f - t * 4f));
                float s = d.scale * (1f + 0.35f * wave * wave);
                d.t.localScale = Vector3.one * Size * s;
                d.t.position = d.basePos + Vector3.up * (0.08f * wave + Mathf.Sin(t * 1.5f + i) * 0.03f);
                if (d.target <= 0f && d.scale <= 0.001f) { Destroy(d.t.gameObject); d.t = null; }
            }
        }

        bool ShouldEnd()
        {
            if (Flat(BossPath.BossPosition - player.position) < BossPath.ArenaRadius + 3f) return true;
            var boss = FindAnyObjectByType<FinalBoss>();
            if (boss != null && boss.IsAwake) return true;
            return passed >= dots.Count - 1;
        }

        void OnDestroy() { if (mat != null) Destroy(mat); }

        static int Closest(List<Vector3> pts, Vector3 p)
        {
            int best = 0; float bd = float.MaxValue;
            for (int i = 0; i < pts.Count; i++) { float d = Flat(pts[i] - p); if (d < bd) { bd = d; best = i; } }
            return best;
        }

        static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }
    }
}
