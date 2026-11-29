using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace MageHero
{
    /// IA del enemigo numérico: patrulla su zona, detecta al mago (distancia + cono de visión + línea de visión),
    /// lo persigue y le hace daño a corta distancia con un temporizador (cooldown).
    /// Usa NavMeshAgent si existe y está sobre un NavMesh horneado; si no, movimiento directo pegado al suelo.
    [RequireComponent(typeof(HealthSystem))]
    public class EnemyAI3D : MonoBehaviour
    {
        public enum State { Idle, Chase, Attack, Return }

        [Header("Detección")]
        public float detectionRange = 22f;
        [Tooltip("A esta distancia siempre detecta al jugador, aunque esté de espaldas.")]
        public float closeSenseRange = 7f;
        [Range(10f, 360f)] public float viewAngle = 240f;
        [Tooltip("Deja de perseguir si el jugador se aleja más de esto.")]
        public float loseRange = 34f;
        public bool requireLineOfSight = true;
        [Tooltip("Distancia máxima a la que se aleja de su punto de origen.")]
        public float leashRange = 50f;

        [Header("Movimiento")]
        public float moveSpeed = 2.3f;
        public float turnSpeed = 6f;
        [Tooltip("Radio del cuerpo para esquivar obstáculos (0.5 = enemigo pequeño; los dragones usan ~1 m).")]
        public float bodyRadius = 0.5f;
        [Tooltip("Altura del 'radar' de obstáculos sobre los pies.")]
        public float probeHeight = 0.9f;

        [Header("Ataque")]
        public float attackRange = 1.7f;
        [Tooltip("Golpe cuerpo a cuerpo. Lo desactiva EnemyCaster3D en los enemigos que atacan a distancia.")]
        public bool meleeEnabled = true;
        public float attackDamage = 10f;
        public float attackCooldown = 1.2f;

        [Header("Territorio")]
        [Tooltip("Pasea por su territorio cuando no persigue al jugador (en vez de quedarse quieto en su sitio).")]
        public bool roamTerritory = false;
        [Tooltip("Radio de los paseos alrededor del punto de origen.")]
        public float roamRadius = 18f;
        [Tooltip("Velocidad del paseo respecto a moveSpeed.")]
        [Range(0.2f, 1f)] public float roamSpeedFactor = 0.55f;
        public Vector2 roamPause = new Vector2(1.5f, 4f);
        [Tooltip("Solo pasea: no detecta ni ataca (jefes dormidos).")]
        public bool passive = false;

        [Header("Visual")]
        [Tooltip("Hijo que rebota/se aplasta (el 'Body' del enemigo numérico).")]
        public Transform body;

        public State CurrentState { get; private set; }
        /// Centro del territorio (donde apareció).
        public Vector3 Home => home;

        Vector3 roamTarget;
        bool hasRoamTarget;
        float roamWaitUntil, speedFactor = 1f;

        static readonly List<EnemyAI3D> all = new List<EnemyAI3D>();

        Transform player;
        HealthSystem playerHealth, self;
        NavMeshAgent agent;
        Vector3 home;
        float nextAttack, calmUntil, phase, lunge, nextAlert;
        int groundMask, obstacleMask;
        Vector3 bodyBasePos;
        // Anti-atasco: si quiere moverse pero apenas avanza, retrocede y gira un momento para soltarse.
        Vector3 stuckCheckPos, unstickDir;
        float stuckCheckTime, unstickUntil;
        int stuckStrikes;
        static readonly float[] detours = { 30f, -30f, 60f, -60f, 90f, -90f, 125f, -125f };

        void Awake()
        {
            self = GetComponent<HealthSystem>();
            self.team = Team.Enemy;
            if (GetComponent<WorldHealthBar3D>() == null) gameObject.AddComponent<WorldHealthBar3D>();
            if (body == null) body = transform.Find("Body");
            if (body != null) bodyBasePos = body.localPosition;
            // El NumberEnemy decorativo fija la altura y la rotación: la IA toma el control.
            var deco = GetComponent<NumberEnemy>();
            if (deco != null) deco.enabled = false;
            phase = Random.value * 6f;
            self.Died += _ => MageAudio.PlayEnemyDeath(transform.position);
        }

        void OnEnable() => all.Add(this);
        void OnDisable() => all.Remove(this);

        void Start()
        {
            home = transform.position;
            groundMask = GameLayers.Exists(GameLayers.Environment) ? GameLayers.Mask(GameLayers.Environment) : Physics.DefaultRaycastLayers;
            obstacleMask = GameLayers.Exists(GameLayers.Obstacles) ? GameLayers.Mask(GameLayers.Obstacles) : 0;

            agent = GetComponent<NavMeshAgent>();
            if (agent != null)
            {
                if (!agent.isOnNavMesh) { agent.enabled = false; agent = null; }
                else { agent.speed = moveSpeed; agent.stoppingDistance = attackRange * 0.9f; agent.angularSpeed = 0f; agent.updateRotation = false; }
            }

            var p = GameObject.FindWithTag("Player");
            if (p != null) { player = p.transform; playerHealth = p.GetComponentInParent<HealthSystem>(); }
        }

        void Update()
        {
            if (self.IsDead) return;
            Think();
            Animate();
        }

        void Think()
        {
            speedFactor = 1f;
            if (passive || player == null || playerHealth == null || playerHealth.IsDead || Time.time < calmUntil)
            {
                GoHome();
                return;
            }

            Vector3 to = player.position - transform.position; to.y = 0f;
            float dist = to.magnitude;
            bool tooFarFromHome = Vector3.Distance(transform.position, home) > leashRange;

            if (dist <= attackRange)
            {
                CurrentState = State.Attack;
                Stop();
                Face(to);
                if (meleeEnabled && Time.time >= nextAttack)
                {
                    nextAttack = Time.time + attackCooldown;
                    if (playerHealth.TakeDamage(attackDamage))
                    {
                        lunge = 1f;
                        // Explosión de impacto entre el enemigo y el mago + pequeño temblor de cámara.
                        Vector3 hit = Vector3.Lerp(transform.position, player.position, 0.6f) + Vector3.up * 1f;
                        HitFX.Explosion(hit, 0.8f);
                        CameraShake3D.Shake(0.15f, 0.25f);
                    }
                }
                return;
            }

            bool engaged = CurrentState == State.Chase || CurrentState == State.Attack;
            if (!tooFarFromHome && ((engaged && dist < loseRange) || CanSee(to, dist)))
            {
                // Rugido al detectar al jugador (no al seguir persiguiéndolo), con pausa por enemigo.
                if (!engaged && Time.time >= nextAlert)
                {
                    MageAudio.PlayEnemyAlert(transform.position);
                    nextAlert = Time.time + 8f;
                }
                CurrentState = State.Chase;
                MoveTowards(player.position);
                return;
            }
            GoHome();
        }

        bool CanSee(Vector3 flatTo, float dist)
        {
            if (dist > detectionRange) return false;
            if (dist > closeSenseRange && Vector3.Angle(transform.forward, flatTo) > viewAngle * 0.5f) return false;
            if (!requireLineOfSight || obstacleMask == 0) return true;
            Vector3 eye = transform.position + Vector3.up * 1.2f, target = player.position + Vector3.up * 0.8f;
            return !Physics.Linecast(eye, target, obstacleMask, QueryTriggerInteraction.Ignore);
        }

        void GoHome()
        {
            Vector3 d = home - transform.position; d.y = 0f;
            if (roamTerritory && d.magnitude <= roamRadius + 2f) { Roam(); return; }
            hasRoamTarget = false;
            if (d.sqrMagnitude > 0.5f) { CurrentState = State.Return; MoveTowards(home); }
            else { CurrentState = State.Idle; Stop(); }
        }

        /// Paseo libre por el territorio: va a un punto al azar (con suelo y sin obstáculos), se para un rato y elige otro.
        void Roam()
        {
            CurrentState = State.Idle;
            if (Time.time < roamWaitUntil) { Stop(); return; }
            if (!hasRoamTarget && !PickRoamTarget()) { roamWaitUntil = Time.time + 1f; Stop(); return; }

            Vector3 to = roamTarget - transform.position; to.y = 0f;
            if (to.magnitude < Mathf.Max(1f, bodyRadius * 1.5f) || stuckStrikes >= 2)
            {
                hasRoamTarget = false;
                roamWaitUntil = Time.time + Random.Range(roamPause.x, roamPause.y);
                Stop();
                return;
            }
            speedFactor = roamSpeedFactor;
            MoveTowards(roamTarget);
        }

        bool PickRoamTarget()
        {
            for (int i = 0; i < 10; i++)
            {
                Vector2 r = Random.insideUnitCircle * roamRadius;
                Vector3 c = home + new Vector3(r.x, 0f, r.y);
                if (Vector3.Distance(c, transform.position) < roamRadius * 0.3f) continue;     // paseos con sentido, no pasitos
                if (!RuntimeMaterials.Ground(c, out Vector3 g)) continue;
                if (obstacleMask != 0 && Physics.CheckSphere(g + Vector3.up * (bodyRadius + 0.3f), bodyRadius, obstacleMask, QueryTriggerInteraction.Ignore)) continue;
                roamTarget = g; hasRoamTarget = true;
                return true;
            }
            return false;
        }

        void MoveTowards(Vector3 target)
        {
            Vector3 to = target - transform.position; to.y = 0f;
            if (to.sqrMagnitude < 0.0001f) return;
            Face(to);

            if (agent != null) { agent.speed = moveSpeed * speedFactor; agent.isStopped = false; agent.SetDestination(target); return; }

            Vector3 dir = to.normalized;
            dir += Separation() * 0.8f; dir.y = 0f; dir.Normalize();
            float step = moveSpeed * speedFactor * Time.deltaTime;

            // Soltándose de un atasco: sigue la dirección de escape un momento.
            if (Time.time < unstickUntil) dir = unstickDir;
            else if (!TryDirection(ref dir))
            {
                StuckTick(true, dir);
                return;
            }

            Vector3 next = transform.position + dir * step;
            if (!GroundAt(next, out float y)) { StuckTick(true, dir); return; }
            next.y = y;
            transform.position = next;
            StuckTick(false, dir);
        }

        /// Busca una dirección libre: primero la deseada y luego desvíos crecientes a cada lado.
        bool TryDirection(ref Vector3 dir)
        {
            if (Free(dir)) return true;
            foreach (float a in detours)
            {
                Vector3 d = Quaternion.Euler(0f, a, 0f) * dir;
                if (Free(d)) { dir = d; return true; }
            }
            return false;
        }

        bool Free(Vector3 dir)
        {
            if (obstacleMask != 0)
            {
                Vector3 chest = transform.position + Vector3.up * Mathf.Max(probeHeight, bodyRadius + 0.1f);
                float r = bodyRadius * 0.85f;
                if (Physics.SphereCast(chest, r, dir, out _, bodyRadius + 0.6f, obstacleMask, QueryTriggerInteraction.Ignore)) return false;
            }
            return GroundAt(transform.position + dir * (bodyRadius + 0.4f), out _);
        }

        bool GroundAt(Vector3 p, out float y)
        {
            y = p.y;
            if (!Physics.Raycast(p + Vector3.up * 3f, Vector3.down, out RaycastHit hit, 8f, groundMask, QueryTriggerInteraction.Ignore)) return true;   // sin suelo detectado: no bloquea (como antes)
            if (hit.normal.y < 0.6f) return false;   // pendiente demasiado fuerte
            y = hit.point.y;
            return true;
        }

        /// Cada 1.2 s mira cuánto ha avanzado. Si quería moverse y no avanzó, elige una dirección de escape
        /// (hacia atrás y de lado) durante 0.9 s; tras varios intentos seguidos lo recoloca en un punto libre cercano.
        void StuckTick(bool blocked, Vector3 wanted)
        {
            if (Time.time < stuckCheckTime) return;
            float moved = Vector3.Distance(new Vector3(transform.position.x, 0f, transform.position.z), new Vector3(stuckCheckPos.x, 0f, stuckCheckPos.z));
            bool stuck = moved < 0.25f * Mathf.Max(1f, moveSpeed * 0.5f);
            stuckCheckPos = transform.position;
            stuckCheckTime = Time.time + 1.2f;
            if (!stuck) { stuckStrikes = 0; return; }
            stuckStrikes++;
            float side = Random.value < 0.5f ? -1f : 1f;
            unstickDir = (Quaternion.Euler(0f, side * Random.Range(100f, 150f), 0f) * wanted).normalized;
            unstickUntil = Time.time + 0.9f;
            if (stuckStrikes >= 3)
            {
                stuckStrikes = 0;
                for (int i = 0; i < 12; i++)
                {
                    Vector3 c = transform.position + Quaternion.Euler(0f, i * 30f, 0f) * Vector3.forward * (bodyRadius * 2f + 1f);
                    if (RuntimeMaterials.Ground(c, out Vector3 g) && (obstacleMask == 0 || !Physics.CheckSphere(g + Vector3.up * (bodyRadius + 0.2f), bodyRadius, obstacleMask, QueryTriggerInteraction.Ignore)))
                    { transform.position = g; break; }
                }
            }
        }

        Vector3 Separation()
        {
            Vector3 push = Vector3.zero;
            foreach (var o in all)
            {
                if (o == this) continue;
                Vector3 d = transform.position - o.transform.position; d.y = 0f;
                float m = d.magnitude;
                if (m > 0.01f && m < 1.8f) push += d / m * (1.8f - m);
            }
            return push;
        }

        void Stop() { if (agent != null && agent.isOnNavMesh) agent.isStopped = true; }

        void Face(Vector3 flatDir)
        {
            if (flatDir.sqrMagnitude < 0.0001f) return;
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(flatDir), turnSpeed * Time.deltaTime);
        }

        void Animate()
        {
            if (body == null) return;
            float t = Time.time, speedFactor = CurrentState == State.Chase ? 2.2f : 1f;
            float w = Mathf.Sin(t * 3.2f * speedFactor + phase) * 0.03f;
            lunge = Mathf.MoveTowards(lunge, 0f, Time.deltaTime * 4f);
            body.localPosition = bodyBasePos + new Vector3(0f, Mathf.Abs(Mathf.Sin(t * 1.6f * speedFactor + phase)) * 0.12f, lunge * 0.45f);
            body.localScale = new Vector3(1f + w, 1f - w, 1f + w);
        }

        /// true si algún enemigo está persiguiendo o atacando al jugador (lo usa la música de persecución).
        public static bool AnyChasing
        {
            get
            {
                foreach (var e in all)
                    if (e.CurrentState == State.Chase || e.CurrentState == State.Attack) return true;
                return false;
            }
        }

        /// Hace que los enemigos cercanos se retiren unos segundos (lo usa el respawn del jugador).
        public static void CalmAround(Vector3 position, float radius, float seconds)
        {
            foreach (var e in all)
                if (Vector3.Distance(e.transform.position, position) < radius)
                {
                    e.calmUntil = Time.time + seconds;
                    e.CurrentState = State.Return;
                }
        }

        /// Añade todo lo necesario para que un objeto (p. ej. un enemigo del LevelBuilder) pueda combatir.
        public static EnemyAI3D MakeCombatant(GameObject go, float maxHealth = 60f)
        {
            var hs = go.GetComponent<HealthSystem>();
            if (hs == null) { hs = go.AddComponent<HealthSystem>(); hs.SetMaxHealth(maxHealth); }
            hs.team = Team.Enemy; hs.destroyOnDeath = true;
            if (go.GetComponent<Collider>() == null)
            {
                var c = go.AddComponent<CapsuleCollider>(); c.radius = 0.7f; c.height = 1.8f; c.center = new Vector3(0f, 0.9f, 0f);
            }
            if (GameLayers.Exists(GameLayers.Enemies)) GameLayers.Set(go, GameLayers.Enemies);
            var ai = go.GetComponent<EnemyAI3D>();
            return ai != null ? ai : go.AddComponent<EnemyAI3D>();
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = Color.yellow; Gizmos.DrawWireSphere(transform.position, detectionRange);
            Gizmos.color = Color.red; Gizmos.DrawWireSphere(transform.position, attackRange);
            Gizmos.color = new Color(1f, 0.5f, 0f); Gizmos.DrawWireSphere(transform.position, closeSenseRange);
        }
    }
}
