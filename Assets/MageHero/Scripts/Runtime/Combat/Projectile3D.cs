using UnityEngine;

namespace MageHero
{
    /// Proyectil mágico: viaja en línea recta con su Rigidbody y daña al primer HealthSystem
    /// de otro equipo que toque (OnTriggerEnter). Se destruye al chocar con terreno/obstáculos.
    [RequireComponent(typeof(Rigidbody))]
    public class Projectile3D : MonoBehaviour
    {
        [Min(0.1f)] public float speed = 16f;
        [Min(0f)] public float damage = 25f;
        [Min(0.1f)] public float lifetime = 2.5f;
        public Team ownerTeam = Team.Player;
        [Tooltip("Opcional: efecto de partículas que se instancia al impactar.")]
        public GameObject hitEffect;

        Rigidbody rb;
        bool spent, launched;
        float radius = 0.2f;
        int hitMask = Physics.DefaultRaycastLayers;
        Collider[] ownColliders;
        static readonly RaycastHit[] sweepHits = new RaycastHit[16];
        static readonly Collider[] overlapHits = new Collider[16];

        void Awake()
        {
            rb = GetComponent<Rigidbody>();
            rb.useGravity = false;
            rb.isKinematic = false;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            // Los triggers no usan CCD: con detección discreta un hechizo rápido podía saltarse al enemigo entre dos
            // pasos de física (avanza ~0.3 m por paso y mide ~0.35 m). Por eso FixedUpdate barre el tramo con un SphereCast.
            rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
            ownColliders = GetComponentsInChildren<Collider>();
            foreach (var c in ownColliders)
            {
                c.isTrigger = true;
                if (c is SphereCollider s) radius = Mathf.Max(0.05f, s.radius * MaxAbs(s.transform.lossyScale));
            }
            if (GameLayers.Exists(GameLayers.Projectiles)) GameLayers.Set(gameObject, GameLayers.Projectiles, true);
        }

        /// Capas con las que choca 'layer' según la matriz de colisiones (Project Settings ▸ Physics).
        static int CollisionMaskFor(int layer)
        {
            int mask = 0;
            for (int i = 0; i < 32; i++) if (!Physics.GetIgnoreLayerCollision(layer, i)) mask |= 1 << i;
            return mask;
        }

        static float MaxAbs(Vector3 v) => Mathf.Max(Mathf.Abs(v.x), Mathf.Max(Mathf.Abs(v.y), Mathf.Abs(v.z)));

        public void Launch(Vector3 direction, Team owner)
        {
            ownerTeam = owner;
            if (owner == Team.Player) damage *= PlayerLevel.DamageMultiplier;   // los hechizos escalan con el nivel del mago
            // La capa Projectiles ignora al jugador: los proyectiles enemigos van en Default para poder golpearle.
            if (owner == Team.Enemy) foreach (var t in GetComponentsInChildren<Transform>(true)) t.gameObject.layer = 0;
            direction = direction.sqrMagnitude > 0.0001f ? direction.normalized : transform.forward;
            transform.rotation = Quaternion.LookRotation(direction);
            rb.linearVelocity = direction * speed;
            Destroy(gameObject, lifetime);

            // Choca con lo mismo que su capa según la matriz de física (los hechizos del mago ignoran al mago).
            hitMask = CollisionMaskFor(gameObject.layer);
            launched = true;
            // Si nace ya dentro de un enemigo (enemigo pegado al mago), el impacto cuenta en el acto.
            int n = Physics.OverlapSphereNonAlloc(transform.position, radius, overlapHits, hitMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n && !spent; i++) TryHit(overlapHits[i], transform.position);
        }

        /// Barrido continuo: antes de cada paso de física comprueba todo el tramo que va a recorrer.
        void FixedUpdate()
        {
            if (!launched || spent) return;
            Vector3 v = rb.linearVelocity;
            float dist = v.magnitude * Time.fixedDeltaTime;
            if (dist < 0.0001f) return;
            Vector3 from = rb.position, dir = v / v.magnitude;
            int n = Physics.SphereCastNonAlloc(from, radius, dir, sweepHits, dist, hitMask, QueryTriggerInteraction.Ignore);
            if (n == 0) return;
            System.Array.Sort(sweepHits, 0, n, HitDistanceComparer.Instance);   // el más cercano primero
            for (int i = 0; i < n && !spent; i++)
            {
                var h = sweepHits[i];
                // distance 0 = ya se solapaba al empezar el barrido (el punto no es válido): usa la posición actual.
                Vector3 at = h.distance > 0f ? from + dir * h.distance : from;
                TryHit(h.collider, at);
            }
        }

        void OnTriggerEnter(Collider other)
        {
            TryHit(other, transform.position);             // respaldo por si el barrido no lo vio
        }

        /// Aplica el impacto contra 'other' si corresponde. Devuelve true si el proyectil se consumió.
        bool TryHit(Collider other, Vector3 at)
        {
            if (spent || other == null || other.isTrigger) return false;   // ignora agua, zonas y otros triggers
            foreach (var c in ownColliders) if (c == other) return false;

            var target = other.GetComponentInParent<HealthSystem>();
            if (target != null)
            {
                if (target.team == ownerTeam || target.IsDead) return false;   // no dañar al lanzador, aliados ni muertos
                transform.position = at;
                target.TakeDamage(damage);
                Impact(target);
                return true;
            }
            transform.position = at;
            Impact(null);
            return true;
        }

        sealed class HitDistanceComparer : System.Collections.Generic.IComparer<RaycastHit>
        {
            public static readonly HitDistanceComparer Instance = new HitDistanceComparer();
            public int Compare(RaycastHit a, RaycastHit b) => a.distance.CompareTo(b.distance);
        }

        void Impact(HealthSystem target)
        {
            spent = true;
            // Partículas de choque: chispas del color del hechizo; si el orbe enemigo alcanza al mago, explosión.
            if (ownerTeam == Team.Enemy && target != null) { HitFX.Explosion(transform.position, 0.9f, new Color(0.8f, 0.25f, 1f)); CameraShake3D.Shake(0.15f, 0.25f); }
            else HitFX.Spark(transform.position, ownerTeam == Team.Player ? new Color(0.45f, 0.95f, 1f) : new Color(0.8f, 0.3f, 1f), target != null ? 1.3f : 0.9f);
            if (hitEffect != null) Destroy(Instantiate(hitEffect, transform.position, Quaternion.identity), 2f);
            Destroy(gameObject);
        }
    }
}
